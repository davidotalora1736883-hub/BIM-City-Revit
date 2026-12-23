// ═══════════════════════════════════════════════════════════════
//  TITRE       : Visite 3D
//  DESCRIPTION : Exporte la vue 3D active vers une fenêtre WebView2
//                (Three.js) pour se promener dans la maquette à pied.
//  AUTEUR      : David Otalora
// ═══════════════════════════════════════════════════════════════

// ┌─────────────────────────────────────────────────────────────┐
// │ IMPORTS                                                     │
// └─────────────────────────────────────────────────────────────┘
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace DaveTools.App.Commands;

// ┌─────────────────────────────────────────────────────────────┐
// │ 1. LA COMMANDE (le bouton dans le ruban)                    │
// └─────────────────────────────────────────────────────────────┘
[Transaction(TransactionMode.ReadOnly)]
[Commande("BIM\nCity", "Walk through your Revit model like a video game", "Jeux")]
public class BIMCity : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        Document doc = commandData.Application.ActiveUIDocument.Document;

        // Les vues 3D du projet (le menu les propose ; la vue active est celle par défaut)
        var vues = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
            .Where(v => !v.IsTemplate).OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (vues.Count == 0)
        {
            TaskDialog.Show("Visite 3D", "Ce projet n'a aucune vue 3D. Crée-en une puis relance la commande.");
            return Result.Cancelled;
        }
        long? actif = doc.ActiveView is View3D va && !va.IsTemplate ? va.Id.Value : null;

        try
        {
            // Déjà ouverte ? On la ramène devant au lieu d'en ouvrir une deuxième
            if (FenetreVisite3D.Ouverte != null)
            {
                FenetreVisite3D.Ouverte.WindowState = WindowState.Normal;
                FenetreVisite3D.Ouverte.Activate();
                return Result.Succeeded;
            }

            // Fenêtre NON bloquante : Revit reste utilisable pendant que le jeu est ouvert.
            // Comme la commande se termine tout de suite, on lit Revit plus tard par un ExternalEvent.
            var gestionnaire = new LecteurExport();
            var evenement = ExternalEvent.Create(gestionnaire);
            var fenetre = new FenetreVisite3D(doc, vues, actif, gestionnaire, evenement);
            new WindowInteropHelper(fenetre) { Owner = Process.GetCurrentProcess().MainWindowHandle };
            fenetre.Show();
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return Result.Failed;
        }
    }
}

// ┌─────────────────────────────────────────────────────────────┐
// │ 1b. LE LECTEUR : lit la vue choisie quand Revit est disponible │
// └─────────────────────────────────────────────────────────────┘
public class LecteurExport : IExternalEventHandler
{
    public Document? Doc;
    public long IdVue;
    public HashSet<long> Liens = new();      // liens Revit cochés dans le menu
    public Action<ResultatExport?, string?>? Fini;

    public void Execute(UIApplication app)
    {
        var fini = Fini;
        try
        {
            if (Doc == null || !Doc.IsValidObject) { fini?.Invoke(null, "The Revit project was closed. Close this window and reopen the command."); return; }
            if (Doc.GetElement(new ElementId(IdVue)) is not View3D vue)
            {
                fini?.Invoke(null, "This view could not be found in the project.");
                return;
            }
            ResultatExport res = new ExporteurScene(Doc) { LiensChoisis = Liens }.Exporter(vue);
            fini?.Invoke(res, null);
        }
        catch (Exception ex)
        {
            fini?.Invoke(null, "Something went wrong: " + ex.Message);
        }
    }

    public string GetName() => "DaveTools - lecture de la vue 3D";
}

// ┌─────────────────────────────────────────────────────────────┐
// │ 2. LE RÉSULTAT DE L'EXPORT                                  │
// └─────────────────────────────────────────────────────────────┘
public record ResultatExport(string Json, int NbElements, int NbTriangles, bool Tronque);

// ┌─────────────────────────────────────────────────────────────┐
// │ 3. L'EXPORTEUR : Revit -> triangles -> JSON                 │
// └─────────────────────────────────────────────────────────────┘
public class ExporteurScene
{
    // ── VARIABLES ──
    private const int MaxTriangles = 1_500_000;      // plafond de sécurité
    private const double PiedsEnMetres = 0.3048;

    // Une porte = un panneau mobile + sa charnière
    private class PorteExport
    {
        public readonly List<float> P = new(), C = new();
        public double TMin = double.MaxValue, TMax = double.MinValue;
        public XYZ Origine = XYZ.Zero, Main = XYZ.BasisX, Face = XYZ.BasisY;
    }

    // Un siège (chaise, sofa, banc...) : on garde ses points pour trouver sa taille et son devant
    private class SiegeExport
    {
        public XYZ Origine = XYZ.Zero, Av = XYZ.BasisY;      // Av = axe « avant » de la famille (le vrai devant est trouvé par la forme)
        public string Nom = "";
        public readonly List<(double f, double l, double z)> Pts = new();
        public void Ajouter(XYZ v)
        {
            double dx = v.X - Origine.X, dy = v.Y - Origine.Y;
            Pts.Add((dx * Av.X + dy * Av.Y, dx * -Av.Y + dy * Av.X, v.Z));
        }
    }

    private Document _doc;                        // document lu en ce moment : la maquette, puis chaque lien visible
    private Transform _tr = Transform.Identity;   // position du lien dans la maquette (identité pour la maquette elle-même)
    private View3D? _vue;
    private bool _boiteActive;                    // la vue a une boîte de coupe active : tout ce qui est dehors est ignoré, ce qui la traverse est coupé
    private Transform _boiteInv = Transform.Identity;
    private XYZ _boiteMin = XYZ.Zero, _boiteMax = XYZ.Zero;
    private readonly Dictionary<long, bool> _catCachee = new();
    private readonly List<float> _pOpaque = new(), _cOpaque = new();
    private readonly List<float> _pVerre = new(), _cVerre = new();
    private readonly List<PorteExport> _portes = new();
    private readonly List<string> _log = new();
    private readonly SortedSet<string> _logPanneaux = new();   // panneaux de murs-rideaux rencontrés (pour comprendre les portes)
    private readonly SortedSet<string> _logLuminaires = new(); // sous-catégories des luminaires (pour retirer les cônes de lumière)
    private PorteExport? _porte;
    private SiegeExport? _siege;
    private readonly List<string> _jsonSieges = new();
    private readonly SortedSet<string> _logMobilier = new();
    private readonly List<string> _jsonPieces = new();        // pièces (Rooms) : nom + contour + hauteurs, pour afficher le nom de la pièce dans le jeu
    private int _total;
    private int _nbElements;
    private bool _tronque;                       // la source en cours (maquette ou un lien) a atteint sa limite
    private bool _coupe;                         // au moins une source a été coupée (affiché dans le jeu)
    private int _limite = MaxTriangles;          // limite de triangles de la source en cours
    private bool _elementAContribue;
    private bool _elementEstLuminaire;

    public HashSet<long> LiensChoisis { get; set; } = new();   // ids des liens à inclure (cochés dans le menu)

    public ExporteurScene(Document doc) => _doc = doc;

    public ResultatExport Exporter(View3D vue)
    {
        // Pas de DetailLevel avec View : Revit refuse les deux ensemble
        _vue = vue;
        _boiteActive = false;
        if (vue.IsSectionBoxActive)
        {
            try
            {
                BoundingBoxXYZ boite = vue.GetSectionBox();
                _boiteInv = boite.Transform.Inverse;
                _boiteMin = boite.Min; _boiteMax = boite.Max;
                _boiteActive = true;
            }
            catch { _boiteActive = false; }
        }
        var options = new Options { View = vue, ComputeReferences = false };
        // Avec des liens cochés, la maquette n'a droit qu'à la moitié du budget : le reste est partagé entre les liens
        _limite = LiensChoisis.Count > 0 ? MaxTriangles / 2 : MaxTriangles;
        TraiterElements(new FilteredElementCollector(_doc, vue.Id).WhereElementIsNotElementType(), options, false);
        if (_tronque) _coupe = true;

        // Les liens Revit cochés dans le menu (leur contenu est replacé avec la position du lien)
        ExporterLiens(vue);

#if DEBUG
        // Journaux de mise au point : seulement dans la version Debug (jamais chez les utilisateurs)
        string dossierLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaveTools");
        Directory.CreateDirectory(dossierLog);
        File.WriteAllLines(Path.Combine(dossierLog, "portes_log.txt"), _log);
        File.WriteAllLines(Path.Combine(dossierLog, "panneaux_murs_rideaux_log.txt"), _logPanneaux);
        File.WriteAllLines(Path.Combine(dossierLog, "luminaires_log.txt"), _logLuminaires);
        File.WriteAllLines(Path.Combine(dossierLog, "mobilier_log.txt"), _logMobilier);
#endif
        CollecterPieces();

        return new ResultatExport(ConstruireJson(), _nbElements, _total, _coupe);
    }

    // Parcourt des éléments (de la maquette ou d'un lien) et les ajoute à la scène
    private void TraiterElements(FilteredElementCollector collecteur, Options options, bool dansLien)
    {
        foreach (Element el in collecteur)
        {
            if (_tronque) break;
            if (el.Category == null || el.Category.CategoryType != CategoryType.Model) continue;
            if (dansLien && !ElementDuLienVisible(el)) continue;
            if (!dansLien && !DansBoiteDeCoupe(el)) continue;

            GeometryElement? geo = el.get_Geometry(options);
            if (geo == null) continue;

            // Les portes : on prépare leur charnière
            // (portes classiques + panneaux de porte dans les murs-rideaux)
            _porte = null;
            BuiltInCategory cat = el.Category.BuiltInCategory;
            if (el is FamilyInstance panneau && cat == BuiltInCategory.OST_CurtainWallPanels)
                _logPanneaux.Add($"{panneau.Symbol?.Family?.Name} | {panneau.Symbol?.Name}");

            bool porteMurRideau = el is FamilyInstance pm && cat == BuiltInCategory.OST_CurtainWallPanels && NomIndiquePorte(pm);
            if ((cat == BuiltInCategory.OST_Doors || porteMurRideau) && el is FamilyInstance fi)
            {
                Transform? tr = fi.GetTransform();
                XYZ? origine = (fi.Location as LocationPoint)?.Point ?? tr?.Origin;
                XYZ? main = fi.HandOrientation;
                XYZ? face = fi.FacingOrientation;
                if ((main == null || main.GetLength() < 0.5) && tr != null) main = tr.BasisX;      // panneaux : on prend l'axe de la famille
                if ((face == null || face.GetLength() < 0.5) && tr != null) face = tr.BasisY;
                if (origine != null && main != null && face != null && main.GetLength() > 0.5)
                    _porte = new PorteExport { Origine = _tr.OfPoint(origine), Main = _tr.OfVector(main), Face = _tr.OfVector(face) };
            }

            if (_porte != null) _log.Add($"--- {(porteMurRideau ? "Porte de mur-rideau" : "Porte")} {el.Name} (id {el.Id}) ---");

            // Les sièges : chaises, sofas, bancs... (mobilier dont le nom l'indique)
            _siege = null;
            if ((cat == BuiltInCategory.OST_Furniture || cat == BuiltInCategory.OST_FurnitureSystems) && el is FamilyInstance fs)
            {
                string nomMeuble = (fs.Symbol?.Family?.Name ?? "") + " | " + (fs.Symbol?.Name ?? "");
                bool estSiege = NomIndiqueSiege(nomMeuble);
                _logMobilier.Add((estSiege ? "[SIEGE] " : "        ") + nomMeuble);
                if (estSiege)
                {
                    Transform? ts = fs.GetTransform();
                    XYZ? o = (fs.Location as LocationPoint)?.Point ?? ts?.Origin;
                    XYZ? av = fs.FacingOrientation;
                    if ((av == null || av.GetLength() < 0.5) && ts != null) av = ts.BasisY;
                    if (o != null && av != null)
                    {
                        o = _tr.OfPoint(o);
                        av = _tr.OfVector(av);
                        av = new XYZ(av.X, av.Y, 0);
                        if (av.GetLength() > 0.1) _siege = new SiegeExport { Origine = o, Av = av.Normalize(), Nom = nomMeuble };
                    }
                }
            }

            _elementAContribue = false;
            _elementEstLuminaire = cat == BuiltInCategory.OST_LightingFixtures;
            Parcourir(geo);
            if (_elementAContribue) _nbElements++;
            if (_siege != null) { FinaliserSiege(_siege); _siege = null; }

            if (_porte != null && _porte.P.Count > 0 && _porte.TMin < _porte.TMax)
                _portes.Add(_porte);
            _porte = null;
        }
    }

    // ── Liens Revit ──
    // Les liens cochés dans le menu sont lus eux aussi : même exportation, mais avec la position du lien
    private void ExporterLiens(View3D vue)
    {
        Document hote = _doc;
        var journal = new List<string>();
        List<RevitLinkInstance> liens;
        try
        {
            liens = new FilteredElementCollector(hote).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                        .Where(l => LiensChoisis.Contains(l.Id.Value)).ToList();
        }
        catch { liens = new List<RevitLinkInstance>(); }
        if (liens.Count == 0) journal.Add("Aucun lien coché dans le menu");
        journal.Add($"Maquette : {_total} triangles{(_coupe ? " (COUPÉE : limite atteinte)" : "")}");

        ViewDetailLevel niveau = vue.DetailLevel == ViewDetailLevel.Undefined ? ViewDetailLevel.Medium : vue.DetailLevel;

        for (int n = 0; n < liens.Count; n++)
        {
            RevitLinkInstance lien = liens[n];
            // chaque lien reçoit une part égale de ce qui reste du budget
            _tronque = false;
            _limite = _total + Math.Max(0, MaxTriangles - _total) / (liens.Count - n);
            Document? docLien = null;
            try { docLien = lien.GetLinkDocument(); } catch { }
            if (docLien == null) { journal.Add($"{lien.Name} : lien non chargé, ignoré"); continue; }

            int avant = _total, elementsAvant = _nbElements;
            try
            {
                _doc = docLien;
                _tr = lien.GetTotalTransform();
                var options = new Options { ComputeReferences = false, DetailLevel = niveau };
                TraiterElements(new FilteredElementCollector(docLien).WhereElementIsNotElementType(), options, true);
                CollecterPieces();
                if (_tronque) _coupe = true;
                journal.Add($"{lien.Name} : {_nbElements - elementsAvant} éléments, {_total - avant} triangles{(_tronque ? " (COUPÉ : limite atteinte)" : "")}");
            }
            catch (Exception e) { journal.Add($"{lien.Name} : erreur {e.Message}"); }
            finally { _doc = hote; _tr = Transform.Identity; _porte = null; _siege = null; }
        }

#if DEBUG
        string dossierLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaveTools");
        Directory.CreateDirectory(dossierLog);
        File.WriteAllLines(Path.Combine(dossierLog, "liens_log.txt"), journal);
#endif
    }

    // Un élément d'un lien est gardé si sa catégorie est visible dans la vue et s'il est dans la boîte de coupe
    private bool ElementDuLienVisible(Element el)
    {
        Category? cat = el.Category;
        if (cat == null || cat.BuiltInCategory == BuiltInCategory.OST_RvtLinks) return false;
        if (CategorieCachee(cat)) return false;
        return DansBoiteDeCoupe(el);
    }

    private bool CategorieCachee(Category cat)
    {
        long id = cat.Id.Value;
        if (_catCachee.TryGetValue(id, out bool cachee)) return cachee;
        try { cachee = _vue != null && _vue.GetCategoryHidden(cat.Id); }
        catch { cachee = false; }
        _catCachee[id] = cachee;
        return cachee;
    }

    private bool DansBoiteDeCoupe(Element el)
    {
        if (_vue == null || !_vue.IsSectionBoxActive) return true;
        try
        {
            BoundingBoxXYZ boite = _vue.GetSectionBox();
            BoundingBoxXYZ? bb = el.get_BoundingBox(null);
            if (bb == null) return true;
            Transform inverse = boite.Transform.Inverse;
            double xMin = double.MaxValue, yMin = double.MaxValue, zMin = double.MaxValue;
            double xMax = double.MinValue, yMax = double.MinValue, zMax = double.MinValue;
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    for (int k = 0; k < 2; k++)
                    {
                        XYZ coin = new XYZ(i == 0 ? bb.Min.X : bb.Max.X, j == 0 ? bb.Min.Y : bb.Max.Y, k == 0 ? bb.Min.Z : bb.Max.Z);
                        XYZ q = inverse.OfPoint(_tr.OfPoint(bb.Transform.OfPoint(coin)));
                        xMin = Math.Min(xMin, q.X); xMax = Math.Max(xMax, q.X);
                        yMin = Math.Min(yMin, q.Y); yMax = Math.Max(yMax, q.Y);
                        zMin = Math.Min(zMin, q.Z); zMax = Math.Max(zMax, q.Z);
                    }
            return !(xMax < boite.Min.X || xMin > boite.Max.X || yMax < boite.Min.Y || yMin > boite.Max.Y || zMax < boite.Min.Z || zMin > boite.Max.Z);
        }
        catch { return true; }
    }

    // Descend dans les instances (familles) : GetInstanceGeometry() est déjà transformée
    private void Parcourir(GeometryElement? geo)
    {
        if (geo == null) return;
        foreach (GeometryObject obj in geo)
        {
            if (_tronque) return;
            if (obj is GeometryInstance instance)
                Parcourir(instance.GetInstanceGeometry());
            else if (obj is Solid solide && solide.Faces.Size > 0)
                AjouterSolide(solide);
            else if (obj is Mesh maillage && maillage.NumTriangles > 0)
                AjouterMaillageSeul(maillage);          // ex. la topographie arrive en maillage, pas en solide
        }
    }

    // Feuille de porte = pièces dont la sous-catégorie Revit est Panneau / Vitrage / Poignée...
    // (le cadre reste fixe). Si la famille n'a pas de sous-catégories, on retombe sur la forme.
    private bool EstFeuille(Solid solide, PorteExport porte)
    {
        string nom = (_doc.GetElement(solide.GraphicsStyleId) as GraphicsStyle)?.GraphicsStyleCategory?.Name ?? "";
        string n = nom.ToLowerInvariant();

        string[] motsCadre = { "frame", "cadre", "mullion", "meneau", "casing", "trim", "chambranle", "dormant" };
        string[] motsFeuille = { "panel", "panneau", "glass", "verre", "vitr", "handle", "poign", "hardware", "quincaillerie", "leaf", "vantail" };
        bool cadre = motsCadre.Any(k => n.Contains(k));
        bool feuille = motsFeuille.Any(k => n.Contains(k));

        BoundingBoxXYZ? bb = solide.GetBoundingBox();
        double hMin = double.MaxValue, hMax = double.MinValue;
        double fMin = double.MaxValue, fMax = double.MinValue;
        double zMin = double.MaxValue, zMax = double.MinValue;
        if (bb != null)
        {
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    for (int k = 0; k < 2; k++)
                    {
                        XYZ coin = new XYZ(i == 0 ? bb.Min.X : bb.Max.X,
                                           j == 0 ? bb.Min.Y : bb.Max.Y,
                                           k == 0 ? bb.Min.Z : bb.Max.Z);
                        XYZ w = _tr.OfPoint(bb.Transform.OfPoint(coin));
                        XYZ d = w - porte.Origine;
                        double h = d.DotProduct(porte.Main);
                        double f = d.DotProduct(porte.Face);
                        hMin = Math.Min(hMin, h); hMax = Math.Max(hMax, h);
                        fMin = Math.Min(fMin, f); fMax = Math.Max(fMax, f);
                        zMin = Math.Min(zMin, w.Z); zMax = Math.Max(zMax, w.Z);
                    }
        }

        // plan B (pieds) : mince, large et haut
        bool mince = bb != null && (fMax - fMin) <= 0.30 && (hMax - hMin) >= 1.5 && (zMax - zMin) >= 5.0;
        bool sansNom = n.Length == 0;                       // pièce sans sous-catégorie (moulures de vitres)
        bool fin = bb != null && (fMax - fMin) <= 0.30;     // moins de ~9 cm d'épaisseur
        // Poignée / charnière rangée dans « Frame/Mullion » : une petite pièce (≤ ~0,6 m de haut, ≤ ~0,5 m de large) bouge avec la porte
        bool petiteQuincaillerie = bb != null && (zMax - zMin) <= 2.0 && (hMax - hMin) <= 1.7;
        bool decision = cadre ? petiteQuincaillerie : (feuille ? true : (sansNom ? fin : mince));

        _log.Add($"  [{nom}] larg={(hMax - hMin) * 0.3048:0.00}m ép={(fMax - fMin) * 0.3048:0.00}m haut={(zMax - zMin) * 0.3048:0.00}m -> {(decision ? "FEUILLE" : "fixe")}");
        return decision;
    }

    // Les luminaires contiennent un cône jaune (« Source lumineuse ») : ce n'est pas un objet réel, on l'ignore
    private bool EstSourceLumineuse(Solid solide)
    {
        string nom = (_doc.GetElement(solide.GraphicsStyleId) as GraphicsStyle)?.GraphicsStyleCategory?.Name ?? "";
        string n = nom.ToLowerInvariant();
        if (_elementEstLuminaire) _logLuminaires.Add(nom.Length == 0 ? "(sans sous-catégorie)" : nom);
        string[] motsLumiere = { "light source", "source lumineuse", "source de lumi", "photometric", "photométr", "photometr" };
        return motsLumiere.Any(k => n.Contains(k));
    }

    private void AjouterSolide(Solid solide)
    {
        if (EstSourceLumineuse(solide)) return;
        PorteExport? porte = (_porte != null && EstFeuille(solide, _porte)) ? _porte : null;

        foreach (Face face in solide.Faces)
        {
            if (_total >= _limite) { _tronque = true; return; }

            Mesh? maillage = face.Triangulate(0.35);
            if (maillage == null) continue;

            (float r, float g, float b, bool verre) = CouleurMateriau(face.MaterialElementId);
            AjouterTriangles(maillage, r, g, b, verre, porte);
        }
    }

    // Maillage sans solide (topographie...)
    private void AjouterMaillageSeul(Mesh maillage)
    {
        if (_total >= _limite) { _tronque = true; return; }
        (float r, float g, float b, bool verre) = CouleurMateriau(maillage.MaterialElementId);
        AjouterTriangles(maillage, r, g, b, verre, null);
    }

    private void AjouterTriangles(Mesh maillage, float r, float g, float b, bool verre, PorteExport? porte)
    {
        List<float> p = porte != null ? porte.P : (verre ? _pVerre : _pOpaque);
        List<float> c = porte != null ? porte.C : (verre ? _cVerre : _cOpaque);

        for (int i = 0; i < maillage.NumTriangles; i++)
        {
            if (_total >= _limite) { _tronque = true; return; }
            MeshTriangle tri = maillage.get_Triangle(i);
            XYZ v0 = _tr.OfPoint(tri.get_Vertex(0));
            XYZ v1 = _tr.OfPoint(tri.get_Vertex(1));
            XYZ v2 = _tr.OfPoint(tri.get_Vertex(2));

            if (!_boiteActive)
            {
                EmettreTriangle(p, c, r, g, b, porte, v0, v1, v2);
                continue;
            }

            // Boîte de coupe : le triangle est gardé, coupé ou jeté selon sa position (comme dans Revit)
            XYZ q0 = _boiteInv.OfPoint(v0), q1 = _boiteInv.OfPoint(v1), q2 = _boiteInv.OfPoint(v2);
            if (DehorsMemeCote(q0, q1, q2)) continue;
            if (Dedans(q0) && Dedans(q1) && Dedans(q2))
            {
                EmettreTriangle(p, c, r, g, b, porte, v0, v1, v2);
                continue;
            }

            var poly = new List<(XYZ w, XYZ q)> { (v0, q0), (v1, q1), (v2, q2) };
            for (int axe = 0; axe < 3 && poly.Count >= 3; axe++)
            {
                poly = CouperPlan(poly, axe, Coord(_boiteMin, axe), true);
                if (poly.Count >= 3) poly = CouperPlan(poly, axe, Coord(_boiteMax, axe), false);
            }
            // le polygone coupé est redécoupé en triangles (éventail)
            for (int k = 1; k + 1 < poly.Count; k++)
            {
                if (_total >= _limite) { _tronque = true; return; }
                EmettreTriangle(p, c, r, g, b, porte, poly[0].w, poly[k].w, poly[k + 1].w);
            }
        }
    }

    // Écrit un triangle (3 points déjà dans le repère de la maquette)
    private void EmettreTriangle(List<float> p, List<float> c, float r, float g, float b, PorteExport? porte, XYZ v0, XYZ v1, XYZ v2)
    {
        for (int k = 0; k < 3; k++)
        {
            XYZ v = k == 0 ? v0 : (k == 1 ? v1 : v2);
            // Revit (x, y, z) Z vers le haut -> Three.js (x, z, -y) Y vers le haut, en mètres
            p.Add((float)(v.X * PiedsEnMetres));
            p.Add((float)(v.Z * PiedsEnMetres));
            p.Add((float)(-v.Y * PiedsEnMetres));

            _siege?.Ajouter(v);

            if (porte != null)
            {
                double t = (v.X - porte.Origine.X) * porte.Main.X + (v.Y - porte.Origine.Y) * porte.Main.Y;
                if (t < porte.TMin) porte.TMin = t;
                if (t > porte.TMax) porte.TMax = t;
            }
        }
        c.Add(r); c.Add(g); c.Add(b);
        _total++;
        _elementAContribue = true;
    }

    // ── Découpe par la boîte de coupe (calculs dans le repère de la boîte) ──
    private static double Coord(XYZ q, int axe) => axe == 0 ? q.X : (axe == 1 ? q.Y : q.Z);

    private bool Dedans(XYZ q) =>
        q.X >= _boiteMin.X && q.X <= _boiteMax.X && q.Y >= _boiteMin.Y && q.Y <= _boiteMax.Y && q.Z >= _boiteMin.Z && q.Z <= _boiteMax.Z;

    // Les 3 points sont du même côté « dehors » d'une des 6 faces : le triangle est entièrement hors de la boîte
    private bool DehorsMemeCote(XYZ a, XYZ b, XYZ c)
    {
        for (int axe = 0; axe < 3; axe++)
        {
            double mn = Coord(_boiteMin, axe), mx = Coord(_boiteMax, axe);
            double x0 = Coord(a, axe), x1 = Coord(b, axe), x2 = Coord(c, axe);
            if (x0 < mn && x1 < mn && x2 < mn) return true;
            if (x0 > mx && x1 > mx && x2 > mx) return true;
        }
        return false;
    }

    // Garde la partie du polygone du bon côté du plan (Sutherland-Hodgman) ; les nouveaux points sont calculés sur le plan
    private static List<(XYZ w, XYZ q)> CouperPlan(List<(XYZ w, XYZ q)> poly, int axe, double limite, bool garderPlusGrand)
    {
        var res = new List<(XYZ w, XYZ q)>(poly.Count + 2);
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            double da = Coord(a.q, axe) - limite, db = Coord(b.q, axe) - limite;
            if (!garderPlusGrand) { da = -da; db = -db; }
            bool ia = da >= 0, ib = db >= 0;
            if (ia) res.Add(a);
            if (ia != ib)
            {
                double t = da / (da - db);
                res.Add((a.w + (b.w - a.w) * t, a.q + (b.q - a.q) * t));
            }
        }
        return res;
    }

    // Les pièces (Rooms) : nom, contour (x, z en mètres, repère du jeu) et hauteurs min/max
    private void CollecterPieces()
    {
        var ic = CultureInfo.InvariantCulture;
        var pieces = new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType();
        foreach (Element el in pieces)
        {
            try
            {
                if (el is not Autodesk.Revit.DB.Architecture.Room room || room.Area <= 0) continue;
                if (!DansBoiteDeCoupe(room)) continue;
                BoundingBoxXYZ? bb = room.get_BoundingBox(null);
                var boucles = room.GetBoundarySegments(new SpatialElementBoundaryOptions());
                if (bb == null || boucles == null || boucles.Count == 0) continue;

                // la plus grande boucle = le contour extérieur de la pièce
                List<XYZ>? meilleure = null; double meilleureAire = -1;
                foreach (var boucle in boucles)
                {
                    var pts = new List<XYZ>();
                    foreach (BoundarySegment seg in boucle)
                    {
                        Curve c = seg.GetCurve();
                        IList<XYZ> t = c.Tessellate();
                        for (int i = 0; i < t.Count - 1; i++) pts.Add(_tr.OfPoint(t[i]));   // le dernier point = début du segment suivant
                    }
                    if (pts.Count < 3) continue;
                    double aire = 0;
                    for (int i = 0; i < pts.Count; i++)
                    {
                        XYZ a = pts[i], b = pts[(i + 1) % pts.Count];
                        aire += a.X * b.Y - b.X * a.Y;
                    }
                    aire = Math.Abs(aire);
                    if (aire > meilleureAire) { meilleureAire = aire; meilleure = pts; }
                }
                if (meilleure == null) continue;

                string nom = room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? room.Name;
                nom = nom.Replace("\\", "/").Replace("\"", "'").Replace("\r", " ").Replace("\n", " ").Trim();
                if (nom.Length == 0) continue;

                var sb = new StringBuilder();
                sb.Append("{\"n\":\"").Append(nom).Append("\",\"z0\":").Append((_tr.OfPoint(bb.Min).Z * PiedsEnMetres).ToString("0.###", ic))
                  .Append(",\"z1\":").Append((_tr.OfPoint(bb.Max).Z * PiedsEnMetres).ToString("0.###", ic)).Append(",\"p\":[");
                for (int i = 0; i < meilleure.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append((meilleure[i].X * PiedsEnMetres).ToString("0.##", ic)).Append(',')
                      .Append((-meilleure[i].Y * PiedsEnMetres).ToString("0.##", ic));
                }
                sb.Append("]}");
                _jsonPieces.Add(sb.ToString());
            }
            catch { /* une pièce illisible ne doit pas bloquer l'export */ }
        }
    }

    // Un siège se reconnaît à son nom de famille ou de type (chaise, sofa, banc, tabouret...)
    private static bool NomIndiqueSiege(string nomComplet)
    {
        string n = nomComplet.ToLowerInvariant();
        if (n.Contains("table") || n.Contains("mesa")) return false;      // « table avec chaises » : pas un siège unique
        string[] mots = { "chair", "chaise", "sofa", "couch", "canap", "banc", "bench", "stool", "tabouret",
                          "seat", "siège", "siege", "fauteuil", "armchair", "loveseat", "lounge",
                          "silla", "sillón", "sillon", "banca", "taburete" };
        return mots.Any(k => n.Contains(k));
    }

    // Taille du siège, vrai « devant » (le dossier est à l'arrière), puis ajout au JSON
    private void FinaliserSiege(SiegeExport s)
    {
        if (s.Pts.Count < 8) return;
        double fMin = double.MaxValue, fMax = double.MinValue, lMin = double.MaxValue, lMax = double.MinValue;
        double zMin = double.MaxValue, zMax = double.MinValue;
        foreach (var (f, l, z) in s.Pts)
        {
            if (f < fMin) fMin = f; if (f > fMax) fMax = f;
            if (l < lMin) lMin = l; if (l > lMax) lMax = l;
            if (z < zMin) zMin = z; if (z > zMax) zMax = z;
        }
        double cF = (fMin + fMax) / 2, cL = (lMin + lMax) / 2;
        double d = (fMax - fMin) * PiedsEnMetres, w = (lMax - lMin) * PiedsEnMetres, h = (zMax - zMin) * PiedsEnMetres;
        if (h < 0.2 || w < 0.2 || d < 0.2 || h > 2.2) return;             // trop petit ou trop haut pour être un siège

        // Dossier : la masse au-dessus de ~0,6 m est surtout à l'arrière -> le devant est à l'opposé
        double somme = 0; int n = 0;
        foreach (var (f, l, z) in s.Pts)
            if ((z - zMin) * PiedsEnMetres > 0.6) { somme += f - cF; n++; }
        double moyenne = n > 0 ? somme / n * PiedsEnMetres : 0;
        int signe = moyenne > 0.03 ? -1 : (moyenne < -0.03 ? 1 : -1);     // sans dossier : on suppose que « facing » regarde vers l'arrière

        XYZ lat = new XYZ(-s.Av.Y, s.Av.X, 0);
        XYZ centre = s.Origine + s.Av * cF + lat * cL;
        XYZ devant = s.Av * signe;

        var ic = CultureInfo.InvariantCulture;
        _jsonSieges.Add("{\"c\":[" + (centre.X * PiedsEnMetres).ToString("0.###", ic) + ","
            + (zMin * PiedsEnMetres).ToString("0.###", ic) + ","
            + (-centre.Y * PiedsEnMetres).ToString("0.###", ic) + "],\"f\":["
            + devant.X.ToString("0.###", ic) + "," + (-devant.Y).ToString("0.###", ic) + "],\"w\":"
            + w.ToString("0.###", ic) + ",\"d\":" + d.ToString("0.###", ic) + ",\"h\":" + h.ToString("0.###", ic) + "}");
    }

    // Une porte se reconnaît à son nom de famille ou de type (porte de mur-rideau)
    private static bool NomIndiquePorte(FamilyInstance fi)
    {
        string nom = ((fi.Symbol?.Family?.Name ?? "") + " " + (fi.Symbol?.Name ?? "")).ToLowerInvariant();
        string[] mots = { "door", "porte", "puerta", "entrance", "entrée", "entree" };
        return mots.Any(k => nom.Contains(k));
    }

    private (float r, float g, float b, bool verre) CouleurMateriau(ElementId materielId)
    {
        float r = 0.75f, g = 0.75f, b = 0.75f;
        bool verre = false;

        if (_doc.GetElement(materielId) is Material mat)
        {
            Color? col = mat.Color;
            if (col != null && col.IsValid)
            {
                r = col.Red / 255f;
                g = col.Green / 255f;
                b = col.Blue / 255f;
            }
            verre = mat.Transparency >= 30;
        }
        return (r, g, b, verre);
    }

    // ── JSON : { opaque:{p,c}, verre:{p,c}, portes:[...], stats:{...} } ──
    private string ConstruireJson()
    {
        var sb = new StringBuilder(_pOpaque.Count * 8);
        sb.Append("{\"opaque\":{");
        EcrireListe(sb, "p", _pOpaque, "0.###"); sb.Append(',');
        EcrireListe(sb, "c", _cOpaque, "0.##");
        sb.Append("},\"verre\":{");
        EcrireListe(sb, "p", _pVerre, "0.###"); sb.Append(',');
        EcrireListe(sb, "c", _cVerre, "0.##");
        sb.Append("},\"portes\":[");
        for (int i = 0; i < _portes.Count; i++)
        {
            PorteExport d = _portes[i];
            XYZ charniere = d.Origine + d.Main * d.TMin;
            XYZ bout = d.Origine + d.Main * d.TMax;
            if (i > 0) sb.Append(',');
            sb.Append("{\"h\":"); EcrirePoint(sb, charniere, d.Origine.Z);
            sb.Append(",\"e\":"); EcrirePoint(sb, bout, d.Origine.Z);
            sb.Append(',');
            EcrireListe(sb, "p", d.P, "0.###"); sb.Append(',');
            EcrireListe(sb, "c", d.C, "0.##");
            sb.Append('}');
        }
        sb.Append("],\"sieges\":[").Append(string.Join(",", _jsonSieges));
        sb.Append("],\"pieces\":[").Append(string.Join(",", _jsonPieces));
        sb.Append("],\"stats\":{");
        sb.Append("\"elements\":").Append(_nbElements).Append(',');
        sb.Append("\"triangles\":").Append(_total).Append(',');
        sb.Append("\"tronque\":").Append(_coupe ? "true" : "false");
        sb.Append("}}");
        return sb.ToString();
    }

    private static void EcrirePoint(StringBuilder sb, XYZ pt, double z)
    {
        sb.Append('[')
          .Append((pt.X * PiedsEnMetres).ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
          .Append((z * PiedsEnMetres).ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
          .Append((-pt.Y * PiedsEnMetres).ToString("0.###", CultureInfo.InvariantCulture))
          .Append(']');
    }

    private static void EcrireListe(StringBuilder sb, string nom, List<float> valeurs, string format)
    {
        sb.Append('"').Append(nom).Append("\":[");
        for (int i = 0; i < valeurs.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(valeurs[i].ToString(format, CultureInfo.InvariantCulture));
        }
        sb.Append(']');
    }
}

// ┌─────────────────────────────────────────────────────────────┐
// │ 4. LA FENÊTRE : WebView2 qui affiche index.html + jeu.js    │
// └─────────────────────────────────────────────────────────────┘
public class FenetreVisite3D : Window
{
    private readonly WebView2 _web = new();        // le menu (reste chargé : M le réaffiche tout de suite)
    private readonly WebView2 _jeu = new();        // le jeu (créé au premier lancement, gardé en vie quand on retourne au menu)
    private bool _jeuExiste;
    private readonly string _dossierDonnees;
    private readonly string _dossier;

    public static FenetreVisite3D? Ouverte;                 // la fenêtre actuellement ouverte (une seule à la fois)
    private readonly Document _doc;
    private readonly LecteurExport _lecteur;
    private readonly ExternalEvent _evenement;
    private string _perso = "dave";

    public FenetreVisite3D(Document doc, List<View3D> vues, long? vueActive, LecteurExport lecteur, ExternalEvent evenement)
    {
        _doc = doc;
        _lecteur = lecteur;
        _evenement = evenement;
        Ouverte = this;
        Closed += (s, e) =>
        {
            Ouverte = null;
            _evenement.Dispose();
            try { _web.Dispose(); _jeu.Dispose(); } catch { }        // libère les fichiers avant de les effacer
            EffacerCopiesDuModele();
        };
        Title = "DaveTools - BIM City";
        try
        {
            string logo = Path.Combine(Path.GetDirectoryName(typeof(FenetreVisite3D).Assembly.Location)!, "Gta", "Icone", "bimcity_256.png");
            if (File.Exists(logo))
            {
                var img = new System.Windows.Media.Imaging.BitmapImage();
                img.BeginInit(); img.UriSource = new Uri(logo); img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; img.EndInit();
                Icon = img;
            }
        }
        catch { }
        Width = 1200;
        Height = 750;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Dossier servi à WebView2 : AppData\Local\DaveTools\Visite3D
        string racine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaveTools");
        _dossier = Path.Combine(racine, "Visite3D");
        Directory.CreateDirectory(_dossier);
        EffacerCopiesDuModele();      // au cas où la dernière fermeture n'aurait pas pu tout effacer
        CopierPageWeb(_dossier);
        // La liste des vues 3D pour le menu (menu.html)
        var liensRevit = new List<object>();
        try
        {
            foreach (RevitLinkInstance l in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().OrderBy(x => x.Name))
            {
                bool charge = false;
                try { charge = l.GetLinkDocument() != null; } catch { }
                liensRevit.Add(new { id = l.Id.Value, nom = l.Name, charge });
            }
        }
        catch { }
        string jsonVues = System.Text.Json.JsonSerializer.Serialize(new
        {
            vues = vues.Select(v => new { id = v.Id.Value, nom = v.Name }),
            actif = vueActive,
            liens = liensRevit
        });
        File.WriteAllText(Path.Combine(_dossier, "menu_data.json"), jsonVues);

        _dossierDonnees = Path.Combine(racine, "WebView2");
        _web.CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = _dossierDonnees };
        _jeu.CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = _dossierDonnees };
        _jeu.Visibility = System.Windows.Visibility.Collapsed;
        var grille = new System.Windows.Controls.Grid();
        grille.Children.Add(_web);
        grille.Children.Add(_jeu);
        Content = grille;

        Loaded += async (s, e) =>
        {
            try
            {
                await _web.EnsureCoreWebView2Async();
                Preparer(_web);
                _web.CoreWebView2.Navigate($"https://davetools.local/menu.html?v={DateTime.Now.Ticks}");
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Visite 3D", "WebView2 n'a pas démarré :\n" + ex.Message);
                Close();
            }
        };
    }

    // La maquette ne reste pas sur le disque : on efface la scène exportée et la liste des vues/liens
    private void EffacerCopiesDuModele()
    {
        foreach (string nom in new[] { "scene.json", "menu_data.json" })
        {
            try { File.Delete(Path.Combine(_dossier, nom)); } catch { }
        }
    }

    // Réglages communs aux deux pages web (menu et jeu)
    private void Preparer(WebView2 w)
    {
        w.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "davetools.local", _dossier, CoreWebView2HostResourceAccessKind.Allow);
        w.CoreWebView2.WebMessageReceived += (s2, e2) =>
        {
            string texte = e2.TryGetWebMessageAsString();
            if (texte == null) return;
            if (texte == "fermer") { Close(); return; }
            if (texte == "menu") { AfficherMenu(); return; }      // touche M dans le jeu
            if (texte == "retour") { AfficherJeu(); return; }     // bouton « Go back to the game »
            if (texte.StartsWith("{")) Lancer(texte);
        };
        // Le lien LinkedIn du menu s'ouvre dans le navigateur par défaut (et seulement lui)
        w.CoreWebView2.NewWindowRequested += (s3, e3) =>
        {
            e3.Handled = true;
            if (e3.Uri.StartsWith("https://www.linkedin.com/in/davidota", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo(e3.Uri) { UseShellExecute = true });
        };
    }

    private void AfficherMenu()
    {
        _web.Visibility = System.Windows.Visibility.Visible;
        _jeu.Visibility = System.Windows.Visibility.Collapsed;      // le jeu est mis en pause (caché), pas fermé
        _web.Focus();
        if (_jeuExiste) _web.CoreWebView2.PostWebMessageAsString("jeu:oui");
    }

    private void AfficherJeu()
    {
        _jeu.Visibility = System.Windows.Visibility.Visible;
        _web.Visibility = System.Windows.Visibility.Collapsed;
        _jeu.Focus();
    }

    // Le menu demande de lancer : on demande à Revit de lire la vue choisie (ExternalEvent), puis on ouvre le jeu
    private void Lancer(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            long idVue = doc.RootElement.GetProperty("vue").GetInt64();
            string perso = doc.RootElement.TryGetProperty("perso", out var p) ? p.GetString() ?? "dave" : "dave";
            _perso = new string(perso.Where(char.IsLetterOrDigit).ToArray());   // sécurité : lettres et chiffres seulement

            var liensCoches = new HashSet<long>();
            if (doc.RootElement.TryGetProperty("liens", out var tab) && tab.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var x in tab.EnumerateArray())
                    if (x.ValueKind == System.Text.Json.JsonValueKind.Number) liensCoches.Add(x.GetInt64());

            _lecteur.Doc = _doc;
            _lecteur.IdVue = idVue;
            _lecteur.Liens = liensCoches;
            _lecteur.Fini = async (res, erreur) =>
            {
                try
                {
                    if (res == null) { _web.CoreWebView2.PostWebMessageAsString(erreur ?? "Something went wrong."); return; }
                    if (res.NbTriangles == 0)
                    {
                        _web.CoreWebView2.PostWebMessageAsString("No geometry was found in this view. Pick another 3D view.");
                        return;
                    }
                    File.WriteAllText(Path.Combine(_dossier, "scene.json"), res.Json);
                    // Le jeu s'affiche dans sa propre page (créée au premier lancement), le menu reste chargé derrière
                    _jeu.Visibility = System.Windows.Visibility.Visible;
                    _web.Visibility = System.Windows.Visibility.Collapsed;
                    if (_jeu.CoreWebView2 == null)
                    {
                        await _jeu.EnsureCoreWebView2Async();
                        Preparer(_jeu);
                    }
                    _jeu.CoreWebView2.Navigate($"https://davetools.local/index.html?v={DateTime.Now.Ticks}&perso={_perso}");
                    _jeuExiste = true;
                    _jeu.Focus();
                }
                catch (Exception ex)
                {
                    _web.CoreWebView2.PostWebMessageAsString("Something went wrong: " + ex.Message);
                }
            };
            _evenement.Raise();
        }
        catch (Exception ex)
        {
            _web.CoreWebView2.PostWebMessageAsString("Something went wrong: " + ex.Message);
        }
    }

    /// <summary>
    /// Copie la page web (Gta\Web) et les modèles 3D (Gta\Modeles) vers le dossier servi à WebView2.
    /// En Debug, on copie depuis les SOURCES du projet : on modifie jeu.js,
    /// on relance la commande dans Revit, et c'est pris en compte sans recompiler.
    /// </summary>
#if DEBUG
    // En Debug seulement : on copie depuis les sources du projet ([CallerFilePath] mettrait sinon un chemin perso dans le .dll)
    private static void CopierPageWeb(string destination, [CallerFilePath] string fichierSource = "")
#else
    private static void CopierPageWeb(string destination)
#endif
    {
        string? gta = null;
#if DEBUG
        string? dossierSource = Path.GetDirectoryName(fichierSource);   // ...\Commands
        if (dossierSource != null)
        {
            string dev = Path.GetFullPath(Path.Combine(dossierSource, "..", "Gta"));
            if (Directory.Exists(Path.Combine(dev, "Web"))) gta = dev;
        }
#endif
        gta ??= Path.Combine(Path.GetDirectoryName(typeof(FenetreVisite3D).Assembly.Location)!, "Gta");

        string web = Path.Combine(gta, "Web");
        if (!Directory.Exists(web))
            throw new DirectoryNotFoundException("Dossier web introuvable : " + web);
        CopierDossier(web, destination);

        // Les modèles 3D (personnage...) sont servis sous https://davetools.local/modeles/
        string modeles = Path.Combine(gta, "Modeles");
        if (Directory.Exists(modeles))
            CopierDossier(modeles, Path.Combine(destination, "modeles"));
    }

    /// <summary>Copie un dossier et ses sous-dossiers (saute les fichiers déjà à jour).</summary>
    private static void CopierDossier(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string fichier in Directory.GetFiles(source))
        {
            string cible = Path.Combine(destination, Path.GetFileName(fichier));
            var src = new FileInfo(fichier);
            if (File.Exists(cible))
            {
                var dst = new FileInfo(cible);
                if (dst.Length == src.Length && dst.LastWriteTimeUtc >= src.LastWriteTimeUtc) continue;
            }
            File.Copy(fichier, cible, overwrite: true);
        }
        foreach (string sousDossier in Directory.GetDirectories(source))
            CopierDossier(sousDossier, Path.Combine(destination, Path.GetFileName(sousDossier)));
    }
}