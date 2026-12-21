// ═══════════════════════════════════════════════════════════════
//  TITRE       : BIM NFSpeed
//  VERSION     : 0.2
//  DATE        : 2026-12-20
// ───────────────────────────────────────────────────────────────
//  DESCRIPTION :
//  Mini-jeu de conduite vu de haut. La "ville" est la vue en plan
//  active : les murs et poteaux deviennent des obstacles.
//
//  HOW-TO :
//  1. Ouvrir une vue en plan (le niveau qui servira de ville)
//  2. Lancer la commande depuis l'onglet DaveTools
//  3. Flèches ou WASD pour conduire, Échap pour quitter
// ───────────────────────────────────────────────────────────────
//  AUTEUR : David Otalora
// ═══════════════════════════════════════════════════════════════

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Ligne = System.Windows.Shapes.Line;
using Point = System.Windows.Point;
using Rect = System.Windows.Shapes.Rectangle;

namespace DaveTools.App.Commands;

// Un obstacle = un segment avec une épaisseur (murs et poteaux)
public record Obstacle(double X1, double Y1, double X2, double Y2, double Epaisseur);

[Commande("BIM\nNFSpeed", "Mini-jeu de conduite dans la vue en plan active.", "Jeux")]
[Transaction(TransactionMode.ReadOnly)]
public class JeuGta : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        UIDocument uidoc = commandData.Application.ActiveUIDocument;
        Document doc = uidoc.Document;

        try
        {
            if (doc.ActiveView is not ViewPlan vue)
            {
                TaskDialog.Show("BIM NFSpeed", "Ouvre une vue en plan (ce sera ta ville), puis relance.");
                return Result.Cancelled;
            }

            var obstacles = new List<Obstacle>();

            // 1. Les murs de la vue (courbes incluses)
            var murs = new FilteredElementCollector(doc, vue.Id).OfClass(typeof(Wall)).Cast<Wall>();
            foreach (Wall mur in murs)
            {
                if (mur.Location is not LocationCurve lc) continue;
                var pts = lc.Curve.Tessellate();
                for (int i = 0; i < pts.Count - 1; i++)
                    obstacles.Add(new Obstacle(pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y, mur.Width));
            }

            // 2. Les poteaux (architecture + structure)
            var categories = new[] { BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns };
            foreach (var cat in categories)
            {
                var poteaux = new FilteredElementCollector(doc, vue.Id).OfCategory(cat).WhereElementIsNotElementType();
                foreach (Element el in poteaux)
                {
                    BoundingBoxXYZ? bb = el.get_BoundingBox(vue);
                    if (bb == null) continue;
                    double lx = bb.Max.X - bb.Min.X, ly = bb.Max.Y - bb.Min.Y;
                    double cx = (bb.Min.X + bb.Max.X) / 2, cy = (bb.Min.Y + bb.Max.Y) / 2;
                    if (lx >= ly)
                        obstacles.Add(new Obstacle(bb.Min.X + ly / 2, cy, bb.Max.X - ly / 2, cy, ly));
                    else
                        obstacles.Add(new Obstacle(cx, bb.Min.Y + lx / 2, cx, bb.Max.Y - lx / 2, lx));
                }
            }

            if (obstacles.Count == 0)
            {
                TaskDialog.Show("BIM NFSpeed", "Aucun mur trouvé dans cette vue.");
                return Result.Cancelled;
            }

            // 3. Point de départ : centre de la plus grande pièce de la vue
            (double, double)? depart = null;
            var piece = new FilteredElementCollector(doc, vue.Id)
                .OfCategory(BuiltInCategory.OST_Rooms)
                .WhereElementIsNotElementType()
                .Cast<SpatialElement>()
                .OrderByDescending(r => r.Area)
                .FirstOrDefault();
            if (piece?.Location is LocationPoint lp)
                depart = (lp.Point.X, lp.Point.Y);

            var fenetre = new FenetreGta(obstacles, depart, vue.Name);
            new WindowInteropHelper(fenetre).Owner = commandData.Application.MainWindowHandle;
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

public class FenetreGta : Window
{
    private const double Largeur = 1000;
    private const double Hauteur = 650;

    private readonly Canvas _scene = new() { Width = Largeur, Height = Hauteur, Background = Brushes.DarkSlateGray };
    private readonly Rect _voiture;
    private readonly RotateTransform _rotation = new();
    private readonly TextBlock _hud = new() { Foreground = Brushes.White, Margin = new Thickness(8) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly HashSet<Key> _touches = new();
    private readonly List<Obstacle> _obstacles;   // en pixels
    private readonly double _longueur;
    private readonly double _rayon;
    private readonly double _facteur;
    private readonly string _nomVue;

    private double _x;
    private double _y;
    private double _angle = 0;   // en degrés
    private double _vitesse = 0;

    public FenetreGta(List<Obstacle> obstaclesRevit, (double, double)? depart, string nomVue)
    {
        Title = "DaveTools - BIM NFSpeed";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _nomVue = nomVue;

        // --- Mise à l'échelle : pieds Revit -> pixels (Y inversé) ---
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var o in obstaclesRevit)
        {
            double m = o.Epaisseur / 2;
            minX = Math.Min(minX, Math.Min(o.X1, o.X2) - m);
            maxX = Math.Max(maxX, Math.Max(o.X1, o.X2) + m);
            minY = Math.Min(minY, Math.Min(o.Y1, o.Y2) - m);
            maxY = Math.Max(maxY, Math.Max(o.Y1, o.Y2) + m);
        }
        double w = Math.Max(maxX - minX, 1), h = Math.Max(maxY - minY, 1);
        double echelle = Math.Min((Largeur - 40) / w, (Hauteur - 40) / h);
        double offX = (Largeur - w * echelle) / 2, offY = (Hauteur - h * echelle) / 2;
        double PX(double x) => (x - minX) * echelle + offX;
        double PY(double y) => (maxY - y) * echelle + offY;

        _obstacles = obstaclesRevit
            .Select(o => new Obstacle(PX(o.X1), PY(o.Y1), PX(o.X2), PY(o.Y2), Math.Max(o.Epaisseur * echelle, 2)))
            .ToList();

        // Voiture : ~15 pieds de long, taille bornée pour rester jouable
        _longueur = Math.Clamp(15 * echelle, 10, 40);
        _facteur = _longueur / 40.0;
        _rayon = _longueur * 0.35;

        (_x, _y) = depart is { } d ? (PX(d.Item1), PY(d.Item2)) : (Largeur / 2, Hauteur / 2);

        // --- Dessin ---
        foreach (var o in _obstacles)
        {
            _scene.Children.Add(new Ligne
            {
                X1 = o.X1,
                Y1 = o.Y1,
                X2 = o.X2,
                Y2 = o.Y2,
                Stroke = Brushes.LightGray,
                StrokeThickness = o.Epaisseur,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
        }

        _voiture = new Rect
        {
            Width = _longueur,
            Height = _longueur * 0.45,
            Fill = Brushes.Red,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _rotation
        };
        _scene.Children.Add(_voiture);
        _scene.Children.Add(_hud);
        Content = _scene;

        for (int i = 0; i < 5; i++) Collisions();   // se dégager si on démarre sur un poteau

        KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); else _touches.Add(e.Key); };
        KeyUp += (s, e) => _touches.Remove(e.Key);
        Closed += (s, e) => _timer.Stop();

        _timer.Tick += (s, e) => Boucle();
        _timer.Start();
    }

    private void Boucle()
    {
        bool avant = _touches.Contains(Key.Up) || _touches.Contains(Key.W);
        bool arriere = _touches.Contains(Key.Down) || _touches.Contains(Key.S);
        bool gauche = _touches.Contains(Key.Left) || _touches.Contains(Key.A);
        bool droite = _touches.Contains(Key.Right) || _touches.Contains(Key.D);

        if (avant) _vitesse += 0.25;
        if (arriere) _vitesse -= 0.20;
        _vitesse *= 0.97;                       // frottement
        _vitesse = Math.Clamp(_vitesse, -4, 9);

        if (Math.Abs(_vitesse) > 0.1)
        {
            double sens = _vitesse > 0 ? 1 : -1;
            double braquage = 3 * sens * Math.Min(1, Math.Abs(_vitesse) / 3);
            if (gauche) _angle -= braquage;
            if (droite) _angle += braquage;
        }

        double rad = _angle * Math.PI / 180;
        _x = Math.Clamp(_x + Math.Cos(rad) * _vitesse * _facteur, 0, Largeur);
        _y = Math.Clamp(_y + Math.Sin(rad) * _vitesse * _facteur, 0, Hauteur);

        Collisions();

        Canvas.SetLeft(_voiture, _x - _longueur / 2);
        Canvas.SetTop(_voiture, _y - _voiture.Height / 2);
        _rotation.Angle = _angle;

        _hud.Text = $"{_nomVue}   |   {Math.Abs(_vitesse) * 20:0} km/h   |   Flèches ou WASD   |   Échap = quitter";
    }

    // La voiture est un cercle ; chaque mur est un segment épais.
    private void Collisions()
    {
        foreach (var o in _obstacles)
        {
            double dx = o.X2 - o.X1, dy = o.Y2 - o.Y1;
            double l2 = dx * dx + dy * dy;
            double t = l2 == 0 ? 0 : Math.Clamp(((_x - o.X1) * dx + (_y - o.Y1) * dy) / l2, 0, 1);
            double px = o.X1 + t * dx, py = o.Y1 + t * dy;   // point du mur le plus proche
            double ex = _x - px, ey = _y - py;
            double dist = Math.Sqrt(ex * ex + ey * ey);
            double min = _rayon + o.Epaisseur / 2;
            if (dist >= min) continue;

            if (dist < 0.0001) { ex = 1; ey = 0; dist = 1; }
            double pousse = min - dist;
            _x += ex / dist * pousse;
            _y += ey / dist * pousse;
            _vitesse *= 0.5;   // choc : on perd de la vitesse
        }
    }
}