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

    public Action<int, string>? Progres;     // avancement (0-100) et texte de l'étape, envoyés au menu

    public const int MaxLiens = 4;     // au-delà, on perd le contrôle de ce qui est exporté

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
            Progres?.Invoke(2, "Checking the view…");
            // Règle 1 : la vue doit avoir une boîte de coupe active (on explore un secteur, pas tout le projet)
            if (!vue.IsSectionBoxActive)
            {
                fini?.Invoke(null, "This 3D view has no Section Box. Turn on the Section Box in the view's properties " +
                    "(Extents > Section Box), resize it around the sector you want to explore, then launch again.");
                return;
            }
            // Règle 3 : 4 liens au maximum (en plus de la maquette ouverte)
            if (Liens.Count > MaxLiens)
            {
                fini?.Invoke(null, $"Too many linked models selected ({Liens.Count}). Pick {MaxLiens} at most, plus the open model: beyond that the view gets too heavy to control.");
                return;
            }
            ResultatExport res = new ExporteurScene(Doc) { LiensChoisis = Liens, Progres = Progres }.Exporter(vue);
            fini?.Invoke(res, null);
        }
        catch (ExportRefuseException ex)
        {
            fini?.Invoke(null, ex.Message);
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
public record ResultatExport(byte[] Donnees, int NbElements, int NbTriangles, bool Tronque);

// Une vue refusée avec un message clair pour l'utilisateur (pas de boîte de coupe, trop de triangles...)
public class ExportRefuseException : Exception
{
    public ExportRefuseException(string message) : base(message) { }
}

// ┌─────────────────────────────────────────────────────────────┐
// │ 3. L'EXPORTEUR : Revit -> triangles -> JSON                 │
// └─────────────────────────────────────────────────────────────┘
public class ExporteurScene
{
    // ── VARIABLES ──
    private const int MaxTriangles = 10_000_000;      // plafond de sécurité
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
    // Planchers, escaliers, toits, terrain : le jeu s'en sert pour le mode fantôme et pour départager les planchers superposés.
    // Une liste par source (0 = maquette ouverte, 1..4 = liens) : la source la plus basse gagne quand deux planchers sont au même endroit.
    private readonly List<float>[] _pSolR = { new(), new(), new(), new(), new() };
    private readonly List<float>[] _cSolR = { new(), new(), new(), new(), new() };
    private int NbTrianglesSol => _pSolR.Sum(l => l.Count) / 9;
    private bool _ecritSol;                                      // l'élément en cours (reçu de Revit) est un sol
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
    // Phase et filtre de phase de la vue : les liens les suivent comme dans Revit
    private PhaseFilter? _filtrePhase;
    private string _phaseVueNom = "";
    private ElementId _phaseHoteId = ElementId.InvalidElementId;   // phase de la vue dans la maquette
    private ElementId _phaseDocId = ElementId.InvalidElementId;    // phase équivalente dans le document lu (maquette ou lien)
    private readonly List<(string src, int tri, double vol, string ligne)> _gros = new();   // éléments exportés, pour trouver un bloc inconnu (mise au point)
    private readonly Dictionary<string, (int n, int tri)> _parCategorie = new();
    private bool _enLien;                            // on lit un lien Revit (et non la maquette ouverte)
    public Action<int, string>? Progres;             // avancement envoyé au menu (0 à 100 + texte de l'étape)
    private int _elementsAttendus, _elementsVus, _dernierPct = -1;
    private bool _modePortesSeules;                  // méthode « exporteur de Revit » : les portes animées sont lues ici (à l'ancienne), tout le reste vient de Revit
    // Finesse des courbes dans l'exporteur de Revit : 0 à 15 (Revit affiche à 8 = « normal ». Par défaut ici : 6).
    // Réglable sans recompiler : un fichier « finesse.txt » dans %LocalAppData%\DaveTools avec juste un nombre (ex. 10).
    private static int LodRevit
    {
        get
        {
            try
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaveTools", "finesse.txt");
                if (File.Exists(f) && int.TryParse(File.ReadAllText(f).Trim(), out int v)) return Math.Clamp(v, 0, 15);
            }
            catch { }
            return 6;
        }
    }
    private const int ReservePortes = 150_000;       // triangles gardés pour les portes
    private readonly List<string> _logMoteur = new();
    private readonly SortedSet<string> _logIgnores = new();   // sous-catégories ignorées (clearance, cachées...) pour mise au point

    public HashSet<long> LiensChoisis { get; set; } = new();   // ids des liens à inclure (cochés dans le menu)

    public ExporteurScene(Document doc) => _doc = doc;

    public ResultatExport Exporter(View3D vue)
    {
        // Pas de DetailLevel avec View : Revit refuse les deux ensemble
        _vue = vue;
        _filtrePhase = null; _phaseVueNom = ""; _phaseHoteId = ElementId.InvalidElementId;
        try
        {
            ElementId idPhase = vue.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId() ?? ElementId.InvalidElementId;
            if (idPhase.Value > 0) { _phaseHoteId = idPhase; _phaseVueNom = (_doc.GetElement(idPhase) as Phase)?.Name ?? ""; }
            ElementId idFiltre = vue.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER)?.AsElementId() ?? ElementId.InvalidElementId;
            if (idFiltre.Value > 0) _filtrePhase = _doc.GetElement(idFiltre) as PhaseFilter;
        }
        catch { _filtrePhase = null; }
        _phaseDocId = _phaseHoteId;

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
        _logMoteur.Clear();

        // L'exporteur de Revit « dessine » la vue et nous envoie ce qu'elle montre (liens compris)
        ExporterParRevit(vue, options);
        _logMoteur.Add($"Total : {_total} triangles, {_nbElements} éléments{(_coupe ? " (COUPÉ : limite atteinte)" : "")}");
        if (_total == 0)
            throw new InvalidOperationException("Revit n'a envoyé aucun triangle pour cette vue 3D (vue vide, ou style d'affichage en fil de fer / lignes cachées : essaie « Couleurs uniformes » ou « Réaliste »).");

#if DEBUG
        // Journaux de mise au point : seulement dans la version Debug (jamais chez les utilisateurs)
        string dossierLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaveTools");
        Directory.CreateDirectory(dossierLog);
        File.WriteAllLines(Path.Combine(dossierLog, "portes_log.txt"), _log);
        File.WriteAllLines(Path.Combine(dossierLog, "panneaux_murs_rideaux_log.txt"), _logPanneaux);
        File.WriteAllLines(Path.Combine(dossierLog, "luminaires_log.txt"), _logLuminaires);
        File.WriteAllLines(Path.Combine(dossierLog, "mobilier_log.txt"), _logMobilier);
        File.WriteAllLines(Path.Combine(dossierLog, "sous_categories_ignorees_log.txt"), _logIgnores);
        var lignesGros = new List<string>();
        foreach (var groupe in _gros.GroupBy(g => g.src))
        {
            lignesGros.Add("=== " + groupe.Key + " : les 40 éléments au plus grand volume (boîte englobante) ===");
            lignesGros.AddRange(groupe.OrderByDescending(g => g.vol).Take(40).Select(g => g.ligne));
            lignesGros.Add("--- catégories (nombre d'éléments, triangles) ---");
            lignesGros.AddRange(_parCategorie.Where(k => k.Key.StartsWith(groupe.Key + " | ")).OrderByDescending(k => k.Value.tri)
                                .Select(k => $"{k.Value.n,6} él. | {k.Value.tri,8} tri | {k.Key.Substring(groupe.Key.Length + 3)}"));
            lignesGros.Add("");
        }
        File.WriteAllLines(Path.Combine(dossierLog, "gros_elements_log.txt"), lignesGros);
        File.WriteAllLines(Path.Combine(dossierLog, "moteur_export_log.txt"), _logMoteur);
#endif
        CollecterPieces();

        // Règle 2 : au-delà de la limite, on n'ouvre pas la vue (mieux vaut refuser que montrer un projet incomplet sans le dire)
        if (_coupe)
            throw new ExportRefuseException("This view has too many triangles (over " + (MaxTriangles / 1_000_000) + " million), so it was not opened. " +
                "Shrink your Section Box to show just one sector, tick fewer linked models, or lower the view's Detail Level " +
                "(Coarse or Medium) to lighten the families. The model may also be too big or its families too detailed.");
        Annoncer(60, "Packing the data for the game…");
        return new ResultatExport(ConstruireBinaire(), _nbElements, _total, _coupe);
    }

    // Un arbre simple (tronc à 6 faces + feuillage en boule à faible nombre de triangles), en pieds, position = pied du tronc
    private int DessinerArbre(XYZ pied, double haut, double large)
    {
        int n = 0;
        double rTronc = Math.Max(0.35, large * 0.04);
        double hTronc = haut * 0.45;
        double rFeuille = Math.Max(1.5, Math.Min(large * 0.28, haut * 0.17));   // feuillage plus petit qu'avant
        XYZ cF = pied + new XYZ(0, 0, hTronc + rFeuille * 0.55);

        // tronc
        const int cotes = 6;
        for (int i = 0; i < cotes; i++)
        {
            double a0 = 2 * Math.PI * i / cotes, a1 = 2 * Math.PI * (i + 1) / cotes;
            XYZ b0 = pied + new XYZ(Math.Cos(a0) * rTronc, Math.Sin(a0) * rTronc, 0);
            XYZ b1 = pied + new XYZ(Math.Cos(a1) * rTronc, Math.Sin(a1) * rTronc, 0);
            XYZ h0 = b0 + new XYZ(0, 0, hTronc + rFeuille * 0.5), h1 = b1 + new XYZ(0, 0, hTronc + rFeuille * 0.5);
            n += EmettreCoupe(_pOpaque, _cOpaque, 0.36f, 0.26f, 0.16f, null, b0, b1, h1);
            n += EmettreCoupe(_pOpaque, _cOpaque, 0.36f, 0.26f, 0.16f, null, b0, h1, h0);
        }

        // feuillage : sphère à 8 méridiens et 5 parallèles
        const int lon = 8, lat = 5;
        XYZ Pt(int i, int j)
        {
            double phi = Math.PI * j / lat - Math.PI / 2;      // -90° à +90°
            double th = 2 * Math.PI * i / lon;
            return cF + new XYZ(Math.Cos(phi) * Math.Cos(th) * rFeuille, Math.Cos(phi) * Math.Sin(th) * rFeuille, Math.Sin(phi) * rFeuille * 0.9);
        }
        for (int j = 0; j < lat; j++)
            for (int i = 0; i < lon; i++)
            {
                XYZ p00 = Pt(i, j), p10 = Pt(i + 1, j), p01 = Pt(i, j + 1), p11 = Pt(i + 1, j + 1);
                n += EmettreCoupe(_pOpaque, _cOpaque, 0.27f, 0.46f, 0.20f, null, p00, p10, p11);
                n += EmettreCoupe(_pOpaque, _cOpaque, 0.27f, 0.46f, 0.20f, null, p00, p11, p01);
            }
        return n;
    }

    // Les catégories Revit qui comptent comme « sol » (on marche dessus en mode fantôme)
    private static bool EstSol(BuiltInCategory c) =>
        c == BuiltInCategory.OST_Floors || c == BuiltInCategory.OST_Stairs || c == BuiltInCategory.OST_StairsRuns ||
        c == BuiltInCategory.OST_StairsLandings || c == BuiltInCategory.OST_StairsSupports || c == BuiltInCategory.OST_Ramps ||
        c == BuiltInCategory.OST_Roofs || c == BuiltInCategory.OST_StructuralFoundation || c == BuiltInCategory.OST_Topography ||
        c == BuiltInCategory.OST_Toposolid || c == BuiltInCategory.OST_BuildingPad;

    private void Annoncer(int pct, string texte)
    {
        pct = Math.Clamp(pct, 0, 100);
        if (pct == _dernierPct && Progres != null && texte.Length == 0) return;
        _dernierPct = pct;
        try { Progres?.Invoke(pct, texte); } catch { }
    }

    // Estimation du nombre d'éléments à lire : ceux des maquettes qui touchent la boîte de coupe (sert au pourcentage)
    private int EstimerElements(View3D vue, List<(Document doc, Transform tr, int index)> liens)
    {
        int total = 0;
        try
        {
            BoundingBoxXYZ b = vue.GetSectionBox();
            var coins = new List<XYZ>();
            foreach (double x in new[] { b.Min.X, b.Max.X })
                foreach (double y in new[] { b.Min.Y, b.Max.Y })
                    foreach (double z in new[] { b.Min.Z, b.Max.Z })
                        coins.Add(b.Transform.OfPoint(new XYZ(x, y, z)));
            total += CompterDansBoite(_doc, coins, Transform.Identity);
            foreach (var l in liens) total += CompterDansBoite(l.doc, coins, l.tr.Inverse);
        }
        catch { }
        return total;
    }

    private static int CompterDansBoite(Document d, List<XYZ> coinsHote, Transform versDoc)
    {
        try
        {
            var pts = coinsHote.Select(c => versDoc.OfPoint(c)).ToList();
            var contour = new Outline(
                new XYZ(pts.Min(p => p.X), pts.Min(p => p.Y), pts.Min(p => p.Z)),
                new XYZ(pts.Max(p => p.X), pts.Max(p => p.Y), pts.Max(p => p.Z)));
            return new FilteredElementCollector(d).WhereElementIsNotElementType().WhereElementIsViewIndependent()
                .WherePasses(new BoundingBoxIntersectsFilter(contour)).GetElementCount();
        }
        catch { return 0; }
    }

    // ── Méthode « exporteur de Revit » ──
    // Revit « dessine » la vue 3D lui-même et nous envoie ce qu'il montre : visibilité, sous-catégories cachées, phases,
    // filtres, réglages d'affichage des liens. Les portes animées sont lues à part (il faut leur charnière).
    private void ExporterParRevit(View3D vue, Options options)
    {
        Document hote = _doc;

        // Les liens cochés dans le menu (document + position) : les autres liens sont ignorés
        var liens = new List<(Document doc, Transform tr, int index)>();
        try
        {
            int n = 0;
            var instances = new FilteredElementCollector(hote).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                                .Where(x => LiensChoisis.Contains(x.Id.Value)).ToList();
            foreach (RevitLinkInstance inst in instances)
            {
                Document? d = null;
                try { d = inst.GetLinkDocument(); } catch { }
                if (d != null) liens.Add((d, inst.GetTotalTransform(), ++n));
            }
        }
        catch { }

        // Budget de triangles : un seul bloc partagé entre la maquette et les liens (premier arrivé, premier servi)
        int budget = MaxTriangles - ReservePortes;

        Annoncer(5, "Counting the elements to read…");
        _elementsAttendus = EstimerElements(vue, liens);
        _elementsVus = 0;
        Annoncer(6, "Reading the Revit model… (the biggest step)");

        var contexte = new ContexteRevit(this, liens, budget);
        _modePortesSeules = false;
        _limite = int.MaxValue;               // le budget est géré par le contexte
        try
        {
            using var exporteur = new CustomExporter(hote, contexte) { ShouldStopOnError = false };
            exporteur.Export(vue);
        }
        finally
        {
            _doc = hote; _tr = Transform.Identity; _enLien = false; _phaseDocId = _phaseHoteId; _siege = null; _porte = null;
        }
        if (_tronque) _coupe = true;
        _tronque = false;
        _logMoteur.Add($"Budget partagé : {budget} triangles. Finesse des courbes : {LodRevit}");
        for (int k = 0; k < contexte.Utilises.Length; k++)
            _logMoteur.Add($"{(k == 0 ? "Maquette" : "Lien " + k)} : {contexte.Utilises[k]} triangles");
        _logMoteur.Add($"Arbres dessinés à la place des images RPC : {contexte.NbArbres}");
        _logMoteur.Add($"Triangles de sol (planchers, escaliers, rampes, toits, dalles, terrain) : {NbTrianglesSol}");
        _logMoteur.Add($"Éléments ignorés par le filtre (portes, pièces, espaces, plafond atteint) : {contexte.Ignores}");

        // Les portes animées : lues à l'ancienne (maquette puis liens cochés)
        Annoncer(58, "Reading the doors…");
        try
        {
            _limite = MaxTriangles;
            _modePortesSeules = true;
            TraiterElements(new FilteredElementCollector(hote, vue.Id).WhereElementIsNotElementType(), options, false);
            if (_tronque) _coupe = true;
            ExporterLiens(vue);
        }
        catch (Exception ex) { _logMoteur.Add("Portes : erreur " + ex.Message); }
        finally { _modePortesSeules = false; _doc = hote; _tr = Transform.Identity; _enLien = false; _porte = null; _siege = null; }
    }

    // Le « contexte » reçoit de Revit, dans l'ordre, les éléments, les instances (familles), les liens, les matériaux et les triangles
    private sealed class ContexteRevit : IExportContext
    {
        private readonly ExporteurScene _e;
        private readonly List<(Document doc, Transform tr, int index)> _liens;
        private readonly int _budget;
        public readonly int[] Utilises;
        public int Ignores;
        public int NbArbres;

        private readonly Stack<Transform> _pile = new();        // position cumulée (liens + familles imbriquées)
        private readonly Stack<Transform> _pileLien = new();    // position du lien seulement (pour retrouver un siège)
        private readonly Stack<Document> _pileDoc = new();
        private readonly Stack<int> _pileSource = new();        // 0 = maquette, 1..n = lien coché n
        private readonly Stack<bool> _pileIgnore = new();
        private readonly Stack<bool> _pileSol = new();          // l'élément en cours est un plancher / escalier / toit / terrain
        private readonly Stack<(Element? el, int debut)> _pileElement = new();
        private float _r = 0.75f, _g = 0.75f, _b = 0.75f;
        private bool _verre;
        private bool _annule;

        public ContexteRevit(ExporteurScene e, List<(Document doc, Transform tr, int index)> liens, int budget)
        {
            _e = e; _liens = liens; _budget = budget;
            Utilises = new int[liens.Count + 1];
        }

        public bool Start()
        {
            _pile.Push(Transform.Identity);
            _pileLien.Push(Transform.Identity);
            _pileDoc.Push(_e._doc);
            _pileSource.Push(0);
            return true;
        }

        public void Finish() { }

        public bool IsCanceled() => _annule;

        public RenderNodeAction OnViewBegin(ViewNode node)
        {
            try { node.LevelOfDetail = LodRevit; } catch { }
            return RenderNodeAction.Proceed;
        }

        public void OnViewEnd(ElementId elementId) { }

        public RenderNodeAction OnElementBegin(ElementId elementId)
        {
            Document doc = _pileDoc.Peek();
            int src = _pileSource.Peek();
            Element? el = null;
            try { el = doc.GetElement(elementId); } catch { }

            bool ignore = false;
            if (_e._total >= _budget)
            {
                ignore = true; _e._tronque = true;       // budget atteint
            }
            else if (el?.Category != null)
            {
                BuiltInCategory bic = el.Category.BuiltInCategory;
                if (bic == BuiltInCategory.OST_RvtLinks) ignore = false;          // l'instance de lien : son contenu arrive par OnLinkBegin
                else if (el.Category.CategoryType != CategoryType.Model) ignore = true;
                else if (bic == BuiltInCategory.OST_Rooms || bic == BuiltInCategory.OST_MEPSpaces ||
                         bic == BuiltInCategory.OST_Areas || bic == BuiltInCategory.OST_HVAC_Zones) ignore = true;     // volumes de calcul, pas de vrais objets
                else if (bic == BuiltInCategory.OST_Doors) ignore = true;        // les portes sont lues à part (charnière)
                else if (bic == BuiltInCategory.OST_CurtainWallPanels && el is FamilyInstance pm && NomIndiquePorte(pm)) ignore = true;
            }

            if (ignore) Ignores++;
            else if (el != null)
            {
                BuiltInCategory bic = el.Category?.BuiltInCategory ?? BuiltInCategory.INVALID;
                _e._porte = null;
                _e._siege = _e.CreerSiege(el, bic);
                _e._elementAContribue = false;
                _e._elementEstLuminaire = bic == BuiltInCategory.OST_LightingFixtures;
            }

            bool sol = !ignore && el?.Category != null && EstSol(el.Category.BuiltInCategory);
            _pileSol.Push(sol);
            _e._ecritSol = sol;
            _pileIgnore.Push(ignore);
            _pileElement.Push((el, _e._total));
            return ignore ? RenderNodeAction.Skip : RenderNodeAction.Proceed;
        }

        public void OnElementEnd(ElementId elementId)
        {
            bool ignore = _pileIgnore.Count > 0 && _pileIgnore.Pop();
            if (_pileSol.Count > 0) _pileSol.Pop();
            _e._ecritSol = _pileSol.Count > 0 && _pileSol.Peek();
            Element? el = null;
            int debut = _e._total;
            if (_pileElement.Count > 0) (el, debut) = _pileElement.Pop();
            if (ignore) return;

            _e._elementsVus++;
            if (_e._elementsVus % 150 == 0)
            {
                // pourcentage de l'étape « lecture de Revit » : de 6 % à 57 % de la barre (jamais 100 % tant que ce n'est pas fini)
                double ratio = _e._elementsAttendus > 0 ? Math.Min(0.98, (double)_e._elementsVus / _e._elementsAttendus) : 0;
                _e.Annoncer(6 + (int)(51 * ratio), "Reading the Revit model… " + _e._elementsVus + " elements" +
                    (_e._elementsAttendus > 0 ? " of about " + _e._elementsAttendus : ""));
            }
            if (_e._elementAContribue) _e._nbElements++;
            if (_e._siege != null) { _e.FinaliserSiege(_e._siege); _e._siege = null; }
#if DEBUG
            if (el != null && _e._total - debut > 0) _e.NoterGrosElement(el, _e._total - debut);
#endif
            // le budget est épuisé : on arrête
            if (_e._total >= _budget) { _annule = true; _e._tronque = true; }
        }

        public RenderNodeAction OnInstanceBegin(InstanceNode node)
        {
            _pile.Push(_pile.Peek().Multiply(node.GetTransform()));
            return RenderNodeAction.Proceed;
        }

        public void OnInstanceEnd(InstanceNode node) => _pile.Pop();

        public RenderNodeAction OnLinkBegin(LinkNode node)
        {
            Transform tl = _pile.Peek().Multiply(node.GetTransform());
            Document docLien = node.GetDocument();
            int idx = TrouverLien(docLien, tl);

            _pile.Push(tl);
            _pileLien.Push(tl);
            _pileDoc.Push(docLien);
            _pileSource.Push(idx < 0 ? 0 : idx);
            _e._doc = docLien; _e._tr = tl; _e._enLien = true;
            _e._phaseDocId = _e.TrouverPhaseParNom(docLien);
            return idx < 0 ? RenderNodeAction.Skip : RenderNodeAction.Proceed;      // lien non coché dans le menu : ignoré
        }

        public void OnLinkEnd(LinkNode node)
        {
            _pile.Pop(); _pileLien.Pop(); _pileDoc.Pop(); _pileSource.Pop();
            _e._doc = _pileDoc.Peek(); _e._tr = _pileLien.Peek(); _e._enLien = _pileDoc.Count > 1;
            _e._phaseDocId = _pileDoc.Count > 1 ? _e.TrouverPhaseParNom(_e._doc) : _e._phaseHoteId;
        }

        // Quel lien coché correspond à ce lien ? (même document, position la plus proche)
        private int TrouverLien(Document docNode, Transform tl)
        {
            int meilleur = -1; double distMin = double.MaxValue;
            foreach (var (doc, tr, index) in _liens)
            {
                if (doc.Title != docNode.Title) continue;
                double d = (tr.Origin - tl.Origin).GetLength();
                if (d < distMin) { distMin = d; meilleur = index; }
            }
            return meilleur;
        }

        public RenderNodeAction OnFaceBegin(FaceNode node) => RenderNodeAction.Proceed;
        public void OnFaceEnd(FaceNode node) { }
        // Les arbres de Revit sont des images (RPC) : pas de triangles. On dessine à la place un arbre simple
        // (tronc + feuillage) à leur position et à leur taille.
        public void OnRPC(RPCNode node)
        {
            if (_pileIgnore.Count == 0 || _pileIgnore.Peek() || _pileElement.Count == 0) return;
            Element? el = _pileElement.Peek().el;
            if (el?.Category == null || el.Category.BuiltInCategory != BuiltInCategory.OST_Planting) return;
            if (_e._total >= _budget) { _e._tronque = true; return; }

            XYZ pied; double haut = 0, large = 0;
            BoundingBoxXYZ? bb = null;
            try { bb = el.get_BoundingBox(null); } catch { }
            if (bb != null)
            {
                Transform tl = _pileLien.Peek();
                XYZ centre = bb.Transform.OfPoint((bb.Min + bb.Max) * 0.5);
                XYZ bas = bb.Transform.OfPoint(new XYZ(bb.Min.X, bb.Min.Y, bb.Min.Z));
                pied = tl.OfPoint(new XYZ(centre.X, centre.Y, Math.Min(bas.Z, centre.Z)));
                haut = Math.Abs(bb.Max.Z - bb.Min.Z);
                large = Math.Max(Math.Abs(bb.Max.X - bb.Min.X), Math.Abs(bb.Max.Y - bb.Min.Y));
            }
            else pied = _pile.Peek().Origin;
            if (haut < 3) haut = 25;                       // pieds : environ 7,5 m si Revit ne donne pas de taille
            if (large < 2) large = haut * 0.6;

            int src = _pileSource.Peek();
            Utilises[src] += _e.DessinerArbre(pied, haut, large);
            NbArbres++;
        }
        public void OnLight(LightNode node) { }

        public void OnMaterial(MaterialNode node)
        {
            Color? col = node.Color;
            if (col != null && col.IsValid) { _r = col.Red / 255f; _g = col.Green / 255f; _b = col.Blue / 255f; }
            else { _r = 0.75f; _g = 0.75f; _b = 0.75f; }
            _verre = node.Transparency >= 0.3;       // même seuil que l'ancienne méthode (30 %)
        }

        public void OnPolymesh(PolymeshTopology node)
        {
            if (_pileIgnore.Count > 0 && _pileIgnore.Peek()) return;
            int src = _pileSource.Peek();
            if (_e._total >= _budget) { _e._tronque = true; return; }

            IList<XYZ> pts = node.GetPoints();
            Transform t = _pile.Peek();
            bool miroir = t.Determinant < 0;                   // une famille inversée retourne l'ordre des triangles
            var w = new XYZ[pts.Count];
            for (int i = 0; i < w.Length; i++) w[i] = t.OfPoint(pts[i]);

            bool versSol = !_verre && _e._ecritSol;      // un sol opaque va dans sa liste à part
            List<float> p = _verre ? _e._pVerre : (versSol ? _e._pSolR[Math.Min(src, 4)] : _e._pOpaque);
            List<float> c = _verre ? _e._cVerre : (versSol ? _e._cSolR[Math.Min(src, 4)] : _e._cOpaque);
            foreach (PolymeshFacet f in node.GetFacets())
            {
                if (_e._total >= _budget) { _e._tronque = true; break; }
                XYZ a = w[f.V1];
                XYZ b2 = w[miroir ? f.V3 : f.V2];
                XYZ c2 = w[miroir ? f.V2 : f.V3];
                Utilises[src] += _e.EmettreCoupe(p, c, _r, _g, _b, null, a, b2, c2);
            }
        }
    }

    // Parcourt des éléments (de la maquette ou d'un lien) et les ajoute à la scène
    private void TraiterElements(FilteredElementCollector collecteur, Options options, bool dansLien)
    {
        _enLien = dansLien;
        foreach (Element el in collecteur)
        {
            if (_tronque) break;
            if (el.Category == null || el.Category.CategoryType != CategoryType.Model) continue;
            // Pièces, espaces, aires et zones : des volumes de calcul, pas de vrais objets (ils formeraient des blocs pleins dans le jeu).
            // Les noms des pièces sont lus à part (CollecterPieces).
            BuiltInCategory catVolume = el.Category.BuiltInCategory;
            if (catVolume == BuiltInCategory.OST_Rooms || catVolume == BuiltInCategory.OST_MEPSpaces ||
                catVolume == BuiltInCategory.OST_Areas || catVolume == BuiltInCategory.OST_HVAC_Zones) continue;
            if (_modePortesSeules)
            {
                // Avec l'exporteur de Revit, on ne lit ici que les portes (leur charnière et leur feuille mobile)
                bool candidate = catVolume == BuiltInCategory.OST_Doors ||
                                 (catVolume == BuiltInCategory.OST_CurtainWallPanels && el is FamilyInstance pf && NomIndiquePorte(pf));
                if (!candidate) continue;
            }
            if (dansLien && !ElementDuLienVisible(el)) continue;
            if (!PhaseVisible(el)) continue;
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
            _siege = CreerSiege(el, cat);

            _elementAContribue = false;
            _elementEstLuminaire = cat == BuiltInCategory.OST_LightingFixtures;
            int triAvant = _total;
            Parcourir(geo);
#if DEBUG
            if (_total - triAvant > 0) NoterGrosElement(el, _total - triAvant);
#endif
            if (_elementAContribue) _nbElements++;
            if (_siege != null) { FinaliserSiege(_siege); _siege = null; }

            if (_porte != null && _porte.P.Count > 0 && _porte.TMin < _porte.TMax)
                _portes.Add(_porte);
            _porte = null;
        }
    }

    // Un siège (chaise, sofa, banc...) se reconnaît à son nom de famille ou de type : on prépare son suivi (taille, devant)
    private SiegeExport? CreerSiege(Element el, BuiltInCategory cat)
    {
        if (cat != BuiltInCategory.OST_Furniture && cat != BuiltInCategory.OST_FurnitureSystems) return null;
        if (el is not FamilyInstance fs) return null;

        string nomMeuble = (fs.Symbol?.Family?.Name ?? "") + " | " + (fs.Symbol?.Name ?? "");
        bool estSiege = NomIndiqueSiege(nomMeuble);
        _logMobilier.Add((estSiege ? "[SIEGE] " : "        ") + nomMeuble);
        if (!estSiege) return null;

        Transform? ts = fs.GetTransform();
        XYZ? o = (fs.Location as LocationPoint)?.Point ?? ts?.Origin;
        XYZ? av = fs.FacingOrientation;
        if ((av == null || av.GetLength() < 0.5) && ts != null) av = ts.BasisY;
        if (o == null || av == null) return null;

        o = _tr.OfPoint(o);
        av = _tr.OfVector(av);
        av = new XYZ(av.X, av.Y, 0);
        if (av.GetLength() <= 0.1) return null;
        return new SiegeExport { Origine = o, Av = av.Normalize(), Nom = nomMeuble };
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
                _phaseDocId = TrouverPhaseParNom(docLien);
                journal.Add($"{lien.Name} : phase de la vue « {_phaseVueNom} », {(_filtrePhase == null ? "aucun filtre de phase" : "filtre « " + _filtrePhase.Name + " »")}, {(_phaseDocId.Value > 0 ? "phase trouvée dans le lien" : "phase absente du lien : tout est gardé")}");
                var options = new Options { ComputeReferences = false, DetailLevel = niveau };
                TraiterElements(new FilteredElementCollector(docLien).WhereElementIsNotElementType(), options, true);
                CollecterPieces();
                if (_tronque) _coupe = true;
                journal.Add($"{lien.Name} : {_nbElements - elementsAvant} éléments, {_total - avant} triangles{(_tronque ? " (COUPÉ : limite atteinte)" : "")}");
            }
            catch (Exception e) { journal.Add($"{lien.Name} : erreur {e.Message}"); }
            finally { _doc = hote; _tr = Transform.Identity; _porte = null; _siege = null; _phaseDocId = _phaseHoteId; }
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

    // Phase du document (maquette ou lien) qui porte le même nom que la phase de la vue
    private ElementId TrouverPhaseParNom(Document doc)
    {
        if (_phaseVueNom.Length == 0) return ElementId.InvalidElementId;
        try
        {
            foreach (Element e in new FilteredElementCollector(doc).OfClass(typeof(Phase)))
                if (e is Phase ph && ph.Name == _phaseVueNom) return ph.Id;
        }
        catch { }
        return ElementId.InvalidElementId;
    }

    // Comme dans Revit : l'état de l'élément dans la phase de la vue, puis ce que le filtre de phase en fait (caché, tel quel, remplacé)
    private bool PhaseVisible(Element el)
    {
        if (_filtrePhase == null || _phaseDocId.Value <= 0) return true;
        try
        {
            ElementOnPhaseStatus etat = el.GetPhaseStatus(_phaseDocId);
            if (etat == ElementOnPhaseStatus.None) return true;
            return _filtrePhase.GetPhaseStatusPresentation(etat) != PhaseStatusPresentation.DontShow;
        }
        catch { return true; }
    }

#if DEBUG
    // Mise au point : décrit un gros élément (id, catégorie, phase, option de conception, sous-projet, position) pour le retrouver dans Revit
    private void NoterGrosElement(Element el, int triangles)
    {
        string nom = "", phaseCree = "", etat = "?", option = "", sousProjet = "", pos = "";
        double vol = 0, dx = 0, dy = 0, dz = 0;
        try { nom = el.Name; } catch { }
        try { phaseCree = (_doc.GetElement(el.CreatedPhaseId) as Phase)?.Name ?? ""; } catch { }
        try { if (_phaseDocId.Value > 0) etat = el.GetPhaseStatus(_phaseDocId).ToString(); } catch { }
        try { option = el.DesignOption?.Name ?? ""; } catch { }
        try { if (_doc.IsWorkshared) sousProjet = _doc.GetWorksetTable().GetWorkset(el.WorksetId)?.Name ?? ""; } catch { }
        try
        {
            BoundingBoxXYZ? bb = el.get_BoundingBox(null);
            if (bb != null)
            {
                XYZ a = _tr.OfPoint(bb.Min), b = _tr.OfPoint(bb.Max);
                dx = Math.Abs(b.X - a.X) * PiedsEnMetres; dy = Math.Abs(b.Y - a.Y) * PiedsEnMetres; dz = Math.Abs(b.Z - a.Z) * PiedsEnMetres;
                vol = dx * dy * dz;
                pos = $"({a.X * PiedsEnMetres:0},{a.Y * PiedsEnMetres:0},{a.Z * PiedsEnMetres:0}) -> ({b.X * PiedsEnMetres:0},{b.Y * PiedsEnMetres:0},{b.Z * PiedsEnMetres:0}) m, taille {dx:0.#} x {dy:0.#} x {dz:0.#} m";
            }
        }
        catch { }
        string cat = el.Category?.Name ?? "";
        string source = _doc.Title + (_enLien ? " [lien]" : " [maquette]");
        string cle = source + " | " + cat;
        _parCategorie[cle] = _parCategorie.TryGetValue(cle, out var anc) ? (anc.n + 1, anc.tri + triangles) : (1, triangles);
        _gros.Add((source, triangles, vol,
            $"{vol,9:0.#} m3 | {triangles,6} tri | id {el.Id.Value} | {cat} | {nom} | créé: {phaseCree} | état dans la vue: {etat} | option: {option} | sous-projet: {sousProjet} | {pos}"));
    }
#endif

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

    // Volumes qui ne sont pas de vrais objets : dégagements (clearance), zones de battement de porte, ou sous-catégorie cachée dans la vue
    private bool SousCategorieIgnoree(Solid solide)
    {
        Category? cat = (_doc.GetElement(solide.GraphicsStyleId) as GraphicsStyle)?.GraphicsStyleCategory;
        if (cat == null) return false;
        string nom = cat.Name ?? "";
        string n = nom.ToLowerInvariant();

        string[] motsIgnores = { "clearance", "dégagement", "degagement", "swing", "battement", "open position", "position ouverte", "door opening", "ouverture de porte" };
        bool ignore = motsIgnores.Any(k => n.Contains(k));

        // Sous-catégorie cachée dans la vue (seulement pour la maquette : les identifiants d'un lien ne sont pas ceux de la maquette)
        if (!ignore && !_enLien && cat.Parent != null) ignore = CategorieCachee(cat);

        if (ignore) _logIgnores.Add((_enLien ? "[lien] " : "") + nom);
        return ignore;
    }

    private void AjouterSolide(Solid solide)
    {
        if (EstSourceLumineuse(solide)) return;
        if (SousCategorieIgnoree(solide)) return;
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
            EmettreCoupe(p, c, r, g, b, porte, v0, v1, v2);
        }
    }

    // Écrit un triangle dans la scène, en le découpant par la boîte de coupe si la vue en a une (comme dans Revit).
    // Retourne le nombre de triangles écrits (0 si le triangle est entièrement dehors).
    private int EmettreCoupe(List<float> p, List<float> c, float r, float g, float b, PorteExport? porte, XYZ v0, XYZ v1, XYZ v2)
    {
        if (!_boiteActive)
        {
            EmettreTriangle(p, c, r, g, b, porte, v0, v1, v2);
            return 1;
        }

        XYZ q0 = _boiteInv.OfPoint(v0), q1 = _boiteInv.OfPoint(v1), q2 = _boiteInv.OfPoint(v2);
        if (DehorsMemeCote(q0, q1, q2)) return 0;
        if (Dedans(q0) && Dedans(q1) && Dedans(q2))
        {
            EmettreTriangle(p, c, r, g, b, porte, v0, v1, v2);
            return 1;
        }

        var poly = new List<(XYZ w, XYZ q)> { (v0, q0), (v1, q1), (v2, q2) };
        for (int axe = 0; axe < 3 && poly.Count >= 3; axe++)
        {
            poly = CouperPlan(poly, axe, Coord(_boiteMin, axe), true);
            if (poly.Count >= 3) poly = CouperPlan(poly, axe, Coord(_boiteMax, axe), false);
        }
        // le polygone coupé est redécoupé en triangles (éventail)
        int n = 0;
        for (int k = 1; k + 1 < poly.Count; k++)
        {
            if (_total >= _limite) { _tronque = true; break; }
            EmettreTriangle(p, c, r, g, b, porte, poly[0].w, poly[k].w, poly[k + 1].w);
            n++;
        }
        return n;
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
                if (!PhaseVisible(room)) continue;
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
    // Fichier de la scène : [taille du texte (4 octets)] [petit JSON : portes, sièges, pièces, stats]
    // [remplissage à 4 octets] puis les nombres décimaux bruts (float32) : positions et couleurs, opaque puis verre.
    // Beaucoup plus léger et rapide à lire qu'un gros JSON de plusieurs millions de triangles.
    private byte[] ConstruireBinaire()
    {
        byte[] meta = Encoding.UTF8.GetBytes(ConstruireJson());
        using var ms = new MemoryStream(meta.Length + (_pOpaque.Count + _cOpaque.Count + _pVerre.Count + _cVerre.Count + _pSolR.Sum(l => l.Count) + _cSolR.Sum(l => l.Count)) * 4 + 16);
        var bw = new BinaryWriter(ms);
        bw.Write((uint)meta.Length);
        bw.Write(meta);
        while (ms.Length % 4 != 0) bw.Write((byte)0);
        foreach (List<float> liste in new[] { _pOpaque, _cOpaque, _pVerre, _cVerre }.Concat(_pSolR).Concat(_cSolR))
            bw.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(liste)));
        bw.Flush();
        return ms.ToArray();
    }

    private string ConstruireJson()
    {
        var sb = new StringBuilder(4096);
        sb.Append("{\"nOpaque\":").Append(_pOpaque.Count / 9).Append(",\"nVerre\":").Append(_pVerre.Count / 9).Append(",\"nSol\":").Append(NbTrianglesSol)
          .Append(",\"solRangs\":[").Append(string.Join(",", _pSolR.Select(l => l.Count / 9))).Append(']');
        sb.Append(",\"portes\":[");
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
        foreach (string nom in new[] { "scene.bin", "scene.json", "menu_data.json" })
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

            // L'avancement va au menu ; on force ensuite la fenêtre à se redessiner (Revit est occupé à exporter dans ce même fil)
            _lecteur.Progres = (pct, texte) =>
            {
                try
                {
                    _web.CoreWebView2.PostWebMessageAsString("progress:" + pct + "|" + texte);
                    Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                }
                catch { }
            };
            _lecteur.Progres?.Invoke(1, "Starting…");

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
                    File.WriteAllBytes(Path.Combine(_dossier, "scene.bin"), res.Donnees);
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