using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace DaveTools.App.Commands;

[Transaction(TransactionMode.Manual)]
public class Bonjour : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var doc = commandData.Application.ActiveUIDocument.Document;
        int nbMurs = new FilteredElementCollector(doc)
            .OfClass(typeof(Wall)).GetElementCount();

        TaskDialog.Show("DaveTools", $"Il y a {nbMurs} murs dans ce projet.");
        return Result.Succeeded;
    }
}