using System.Reflection;
using Autodesk.Revit.UI;

namespace DaveTools.App;

public class RibbonApp : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application)
    {
        const string tab = "DaveTools";
        application.CreateRibbonTab(tab);
        var panel = application.CreateRibbonPanel(tab, "Outils");

        string dll = Assembly.GetExecutingAssembly().Location;
        panel.AddItem(new PushButtonData(
            "Bonjour", "Bonjour", dll, "DaveTools.App.Commands.Bonjour"));

        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
}