using System.Reflection;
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
            panel.AddItem(bouton);
        }

        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
}