using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace DaveTools.App;

public class RibbonApp : IExternalApplication
{
    private const string NomOnglet = "DaveTools";

    public Result OnStartup(UIControlledApplication application)
    {
        application.CreateRibbonTab(NomOnglet);

        Assembly assembly = Assembly.GetExecutingAssembly();
        string dll = assembly.Location;
        string dossierIcones = Path.Combine(Path.GetDirectoryName(dll) ?? "", "Gta", "Icone");
        var panneaux = new Dictionary<string, RibbonPanel>();

        // Cherche toutes les commandes qui portent l'attribut [Commande]
        var commandes = assembly.GetTypes()
            .Where(t => typeof(IExternalCommand).IsAssignableFrom(t) && !t.IsAbstract)
            .Select(t => new { Classe = t, Attr = t.GetCustomAttribute<CommandeAttribute>() })
            .Where(c => c.Attr != null)
            .OrderBy(c => c.Attr!.Panneau)
            .ThenBy(c => c.Attr!.Titre);

        foreach (var c in commandes)
        {
            CommandeAttribute attr = c.Attr!;

            if (!panneaux.TryGetValue(attr.Panneau, out RibbonPanel? panel))
            {
                panel = application.CreateRibbonPanel(NomOnglet, attr.Panneau);
                panneaux[attr.Panneau] = panel;
            }

            var bouton = new PushButtonData(c.Classe.Name, attr.Titre, dll, c.Classe.FullName!)
            {
                ToolTip = attr.Description
            };
            // Icône du bouton : Gta\Icone\<NomDeLaClasse>_32.png et _16.png (facultatives)
            bouton.LargeImage = ChargerIcone(Path.Combine(dossierIcones, c.Classe.Name + "_32.png"));
            bouton.Image = ChargerIcone(Path.Combine(dossierIcones, c.Classe.Name + "_16.png"));
            panel.AddItem(bouton);
        }

        return Result.Succeeded;
    }

    private static BitmapImage? ChargerIcone(string chemin)
    {
        try
        {
            if (!File.Exists(chemin)) return null;
            var img = new BitmapImage();
            img.BeginInit();
            img.UriSource = new Uri(chemin);
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
}