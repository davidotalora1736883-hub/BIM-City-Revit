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
[Commande("Visite\n3D", "Se promener à pied dans la vue 3D active", "Jeux")]
public class Visite3D : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        Document doc = commandData.Application.ActiveUIDocument.Document;

        if (doc.ActiveView is not View3D vue || vue.IsTemplate)
        {
            TaskDialog.Show("Visite 3D", "Ouvre d'abord une vue 3D (pas un gabarit) puis relance la commande.");
            return Result.Cancelled;
        }

        try
        {
            ResultatExport res = new ExporteurScene(doc).Exporter(vue);
            if (res.NbTriangles == 0)
            {
                TaskDialog.Show("Visite 3D", "Aucune géométrie trouvée dans cette vue.");
                return Result.Cancelled;
            }

            var fenetre = new FenetreVisite3D(res.Json);
            new WindowInteropHelper(fenetre) { Owner = Process.GetCurrentProcess().MainWindowHandle };
            fenetre.ShowDialog();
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
// │ 2. LE RÉSULTAT DE L'EXPORT                                  │
// └─────────────────────────────────────────────────────────────┘
public record ResultatExport(string Json, int NbElements, int NbTriangles, bool Tronque);

// ┌─────────────────────────────────────────────────────────────┐
// │ 3. L'EXPORTEUR : Revit -> triangles -> JSON                 │
// └─────────────────────────────────────────────────────────────┘
public class ExporteurScene
{
    // ── VARIABLES ──
    private const int MaxTriangles = 500_000;      // plafond de sécurité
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

    private readonly Document _doc;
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
    private bool _tronque;
    private bool _elementAContribue;
    private bool _elementEstLuminaire;

    public ExporteurScene(Document doc) => _doc = doc;

    public ResultatExport Exporter(View3D vue)
    {
        // Pas de DetailLevel avec View : Revit refuse les deux ensemble
        var options = new Options { View = vue, ComputeReferences = false };

        var collecteur = new FilteredElementCollector(_doc, vue.Id).WhereElementIsNotElementType();

        foreach (Element el in collecteur)
        {
            if (_tronque) break;
            if (el.Category == null || el.Category.CategoryType != CategoryType.Model) continue;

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
                    _porte = new PorteExport { Origine = origine, Main = main, Face = face };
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

        // Journal des portes : AppData\Local\DaveTools\portes_log.txt
        string dossierLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaveTools");
        Directory.CreateDirectory(dossierLog);
        File.WriteAllLines(Path.Combine(dossierLog, "portes_log.txt"), _log);
        File.WriteAllLines(Path.Combine(dossierLog, "panneaux_murs_rideaux_log.txt"), _logPanneaux);
        File.WriteAllLines(Path.Combine(dossierLog, "luminaires_log.txt"), _logLuminaires);
        File.WriteAllLines(Path.Combine(dossierLog, "mobilier_log.txt"), _logMobilier);
        CollecterPieces();

        return new ResultatExport(ConstruireJson(), _nbElements, _total, _tronque);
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
                        XYZ w = bb.Transform.OfPoint(coin);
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
            if (_total >= MaxTriangles) { _tronque = true; return; }

            Mesh? maillage = face.Triangulate();
            if (maillage == null) continue;

            (float r, float g, float b, bool verre) = CouleurMateriau(face.MaterialElementId);
            AjouterTriangles(maillage, r, g, b, verre, porte);
        }
    }

    // Maillage sans solide (topographie...)
    private void AjouterMaillageSeul(Mesh maillage)
    {
        if (_total >= MaxTriangles) { _tronque = true; return; }
        (float r, float g, float b, bool verre) = CouleurMateriau(maillage.MaterialElementId);
        AjouterTriangles(maillage, r, g, b, verre, null);
    }

    private void AjouterTriangles(Mesh maillage, float r, float g, float b, bool verre, PorteExport? porte)
    {
        List<float> p = porte != null ? porte.P : (verre ? _pVerre : _pOpaque);
        List<float> c = porte != null ? porte.C : (verre ? _cVerre : _cOpaque);

        for (int i = 0; i < maillage.NumTriangles; i++)
        {
            if (_total >= MaxTriangles) { _tronque = true; return; }
            MeshTriangle tri = maillage.get_Triangle(i);
            for (int k = 0; k < 3; k++)
            {
                XYZ v = tri.get_Vertex(k);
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
                        for (int i = 0; i < t.Count - 1; i++) pts.Add(t[i]);   // le dernier point = début du segment suivant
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
                sb.Append("{\"n\":\"").Append(nom).Append("\",\"z0\":").Append((bb.Min.Z * PiedsEnMetres).ToString("0.###", ic))
                  .Append(",\"z1\":").Append((bb.Max.Z * PiedsEnMetres).ToString("0.###", ic)).Append(",\"p\":[");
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
        sb.Append("\"tronque\":").Append(_tronque ? "true" : "false");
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
    private readonly WebView2 _web = new();
    private readonly string _dossier;

    public FenetreVisite3D(string jsonScene)
    {
        Title = "DaveTools - Visite 3D";
        Width = 1200;
        Height = 750;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Dossier servi à WebView2 : AppData\Local\DaveTools\Visite3D
        string racine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaveTools");
        _dossier = Path.Combine(racine, "Visite3D");
        Directory.CreateDirectory(_dossier);
        CopierPageWeb(_dossier);
        File.WriteAllText(Path.Combine(_dossier, "scene.json"), jsonScene);

        _web.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(racine, "WebView2")
        };
        Content = _web;

        Loaded += async (s, e) =>
        {
            try
            {
                await _web.EnsureCoreWebView2Async();
                _web.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "davetools.local", _dossier, CoreWebView2HostResourceAccessKind.Allow);
                _web.CoreWebView2.WebMessageReceived += (s2, e2) =>
                {
                    if (e2.TryGetWebMessageAsString() == "fermer") Close();
                };
                _web.CoreWebView2.Navigate($"https://davetools.local/index.html?v={DateTime.Now.Ticks}");
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Visite 3D", "WebView2 n'a pas démarré :\n" + ex.Message);
                Close();
            }
        };
    }

    /// <summary>
    /// Copie la page web (Gta\Web) et les modèles 3D (Gta\Modeles) vers le dossier servi à WebView2.
    /// En Debug, on copie depuis les SOURCES du projet : on modifie jeu.js,
    /// on relance la commande dans Revit, et c'est pris en compte sans recompiler.
    /// </summary>
    private static void CopierPageWeb(string destination, [CallerFilePath] string fichierSource = "")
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
