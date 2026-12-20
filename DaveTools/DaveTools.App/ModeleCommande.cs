// ═══════════════════════════════════════════════════════════════
//  TITRE       : Nom de la commande
//  VERSION     : 1.0
//  DATE        : 2026-12-20
// ───────────────────────────────────────────────────────────────
//  DESCRIPTION :
//  Ce que fait la commande, en quelques lignes.
//
//  HOW-TO :
//  1. Ouvrir le projet Revit
//  2. Lancer la commande
//  3. Vérifier le résultat
// ───────────────────────────────────────────────────────────────
//  AUTEUR : David Otalora
// ═══════════════════════════════════════════════════════════════

// ╦╔╦╗╔═╗╔═╗╦═╗╔╦╗╔═╗
// ║║║║╠═╝║ ║╠╦╝ ║ ╚═╗
// ╩╩ ╩╩  ╚═╝╩╚═ ╩ ╚═╝
//░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace DaveTools.App.Commands;

[Commande("Nom du bouton", "Description affichée dans l'info-bulle.", "Outils")]
[Transaction(TransactionMode.Manual)]
public class ModeleCommande : IExternalCommand
{
    // ╦  ╦╔═╗╦═╗╦╔═╗╔╗ ╦  ╔═╗╔═╗
    // ╚╗╔╝╠═╣╠╦╝║╠═╣╠╩╗║  ║╣ ╚═╗
    //  ╚╝ ╩ ╩╩╚═╩╩ ╩╚═╝╩═╝╚═╝╚═╝
    //░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░
    private const string Titre = "Nom de la commande";

    // ╔╦╗╔═╗╦╔╗╔
    // ║║║╠═╣║║║║
    // ╩ ╩╩ ╩╩╝╚╝
    //░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        UIDocument uidoc = commandData.Application.ActiveUIDocument;
        Document doc = uidoc.Document;

        try
        {
            // 1. Récupérer les éléments
            // 2. Les analyser

            // 3. Modifier le modèle (dans une transaction) :
            // using var t = new Transaction(doc, "Nom de l'action");
            // t.Start();
            // ...
            // t.Commit();

            // 4. Informer l'utilisateur
            // TaskDialog.Show(Titre, "Résultat...");

            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return Result.Failed;
        }
    }
}