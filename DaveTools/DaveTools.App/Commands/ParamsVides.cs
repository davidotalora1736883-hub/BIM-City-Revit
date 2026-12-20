// ═══════════════════════════════════════════════════════════════
//  TITRE       : Repères vides
//  VERSION     : 1.0
//  DATE        : 2026-12-20
// ───────────────────────────────────────────────────────────────
//  DESCRIPTION :
//  Vérifie le paramètre Repère (Mark) des éléments de modèle
//  de la vue active et sélectionne ceux où il est vide.
//
//  HOW-TO :
//  1. Ouvrir une vue (plan, coupe ou 3D)
//  2. Lancer la commande
//  3. Les éléments sans repère sont sélectionnés
// ───────────────────────────────────────────────────────────────
//  AUTEUR : David Otalora
// ═══════════════════════════════════════════════════════════════

using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace DaveTools.App.Commands;

[Commande("Repères\nvides", "Sélectionne les éléments sans repère (Mark) dans la vue active.", "Vérification")]
[Transaction(TransactionMode.ReadOnly)]
public class ParamsVides : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        UIDocument uidoc = commandData.Application.ActiveUIDocument;
        Document doc = uidoc.Document;

        try
        {
            var vides = new List<ElementId>();
            int verifies = 0;

            var collecteur = new FilteredElementCollector(doc, doc.ActiveView.Id)
                .WhereElementIsNotElementType();

            foreach (Element el in collecteur)
            {
                if (el.Category == null || el.Category.CategoryType != CategoryType.Model)
                    continue;

                Parameter? p = el.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                if (p == null)
                    continue;

                verifies++;
                if (string.IsNullOrWhiteSpace(p.AsString()))
                    vides.Add(el.Id);
            }

            uidoc.Selection.SetElementIds(vides);
            TaskDialog.Show("Repères vides",
                $"{verifies} éléments vérifiés.\n{vides.Count} sans repère (Mark).");

            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return Result.Failed;
        }
    }
}