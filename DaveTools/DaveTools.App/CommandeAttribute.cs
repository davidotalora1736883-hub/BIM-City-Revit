namespace DaveTools.App;

/// <summary>
/// Décrit une commande : son titre, sa description (info-bulle) et son panneau.
/// RibbonApp s'en sert pour créer les boutons automatiquement.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class CommandeAttribute : Attribute
{
    public string Titre { get; }
    public string Description { get; }
    public string Panneau { get; }

    public CommandeAttribute(string titre, string description = "", string panneau = "Outils")
    {
        Titre = titre;
        Description = description;
        Panneau = panneau;
    }
}