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

    private readonly Document _doc;
    private readonly List<float> _pOpaque = new(), _cOpaque = new();
    private readonly List<float> _pVerre = new(), _cVerre = new();
    private readonly List<PorteExport> _portes = new();
    private readonly List<string> _log = new();
    private PorteExport? _porte;
    private int _total;
    private int _nbElements;
    private bool _tronque;
    private bool _elementAContribue;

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
            _porte = null;
            if (el.Category.BuiltInCategory == BuiltInCategory.OST_Doors
                && el is FamilyInstance fi && fi.Location is LocationPoint lp)
            {
                XYZ main = fi.HandOrientation;
                XYZ face = fi.FacingOrientation;
                if (main != null && face != null && main.GetLength() > 0.5)
                    _porte = new PorteExport { Origine = lp.Point, Main = main, Face = face };
            }

            if (_porte != null) _log.Add($"--- Porte {el.Name} (id {el.Id}) ---");

            _elementAContribue = false;
            Parcourir(geo);
            if (_elementAContribue) _nbElements++;

            if (_porte != null && _porte.P.Count > 0 && _porte.TMin < _porte.TMax)
                _portes.Add(_porte);
            _porte = null;
        }

        // Journal des portes : AppData\Local\DaveTools\portes_log.txt
        string dossierLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaveTools");
        Directory.CreateDirectory(dossierLog);
        File.WriteAllLines(Path.Combine(dossierLog, "portes_log.txt"), _log);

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
        bool decision = cadre ? false : (feuille ? true : (sansNom ? fin : mince));

        _log.Add($"  [{nom}] larg={(hMax - hMin) * 0.3048:0.00}m ép={(fMax - fMin) * 0.3048:0.00}m haut={(zMax - zMin) * 0.3048:0.00}m -> {(decision ? "FEUILLE" : "fixe")}");
        return decision;
    }

    private void AjouterSolide(Solid solide)
    {
        PorteExport? porte = (_porte != null && EstFeuille(solide, _porte)) ? _porte : null;

        foreach (Face face in solide.Faces)
        {
            if (_total >= MaxTriangles) { _tronque = true; return; }

            Mesh? maillage = face.Triangulate();
            if (maillage == null) continue;

            (float r, float g, float b, bool verre) = CouleurFace(face);
            List<float> p = porte != null ? porte.P : (verre ? _pVerre : _pOpaque);
            List<float> c = porte != null ? porte.C : (verre ? _cVerre : _cOpaque);

            for (int i = 0; i < maillage.NumTriangles; i++)
            {
                MeshTriangle tri = maillage.get_Triangle(i);
                for (int k = 0; k < 3; k++)
                {
                    XYZ v = tri.get_Vertex(k);
                    // Revit (x, y, z) Z vers le haut -> Three.js (x, z, -y) Y vers le haut, en mètres
                    p.Add((float)(v.X * PiedsEnMetres));
                    p.Add((float)(v.Z * PiedsEnMetres));
                    p.Add((float)(-v.Y * PiedsEnMetres));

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
    }

    private (float r, float g, float b, bool verre) CouleurFace(Face face)
    {
        float r = 0.75f, g = 0.75f, b = 0.75f;
        bool verre = false;

        if (_doc.GetElement(face.MaterialElementId) is Material mat)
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
