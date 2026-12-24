# BIM City – Revit Edition

**Promène-toi dans ta maquette Revit comme dans un jeu vidéo.** Un personnage en 3e personne, une ambiance inspirée de GTA, et ta propre maquette BIM comme ville. Tout tourne dans une fenêtre à côté de Revit.

*(Ajoute une capture ou un GIF ici.)*

[English version](README.md)

## Fonctionnalités

- Exporte la **vue 3D** active de Revit (avec sa boîte de coupe) et te laisse y marcher en 3e personne.
- Gère les **maquettes liées** : coche les liens que tu veux voir (de la coordination à la Navisworks, mais où tu peux marcher).
- Vraies collisions, escaliers, portes qui s'ouvrent, sièges où s'asseoir, rebords à escalader.
- **Mode fantôme (G)** : traverse tout sauf les planchers et les escaliers. Pratique si une porte bloque.
- Vue d'ensemble de toute la maquette en une touche (**O**), double-clic pour poser ton personnage n'importe où.
- Quatre personnages jouables. Tout fonctionne hors ligne, rien n'est envoyé sur internet.

## Installation

1. Télécharge `BIMCity-Revit2025-2026.zip` sur la page [Releases](../../releases) et décompresse **tout** le zip.
2. Ferme Revit et double-clique sur `Installer.bat` (installe pour Revit 2025 et/ou 2026, sans droits d'administrateur).
3. Ouvre Revit : onglet **DaveTools** → panneau **Jeux** → bouton **BIM City**.

Prérequis : Windows, Revit 2025 ou 2026, Microsoft WebView2 (déjà inclus avec Windows 11 et Edge).

## Utilisation

1. Ouvre une **vue 3D** et active sa **boîte de coupe** (obligatoire). Réduis-la autour de la zone à explorer.
2. Clique sur **BIM City**, choisis un personnage, coche les liens voulus (4 max), puis **Play**.
3. Double-clique sur une surface pour poser ton personnage.

Un bon premier test : l'exemple gratuit d'Autodesk `rac_basic_sample_project` (non inclus ici, il se trouve dans le dossier Samples de Revit ou chez Autodesk).

## Limites

- Boîte de coupe obligatoire; la vue doit rester sous **10 millions de triangles** (boîte plus petite, moins de liens ou niveau de détail de la vue plus bas).
- Maximum **4 liens** en plus de la maquette ouverte.
- L'export est une photo de la maquette : il ne se met pas à jour pendant que tu joues.
- Les sols sont reconnus par catégorie Revit (planchers, escaliers, rampes, toits, fondations, topographie). Un « plancher » modélisé comme un mur ou un modèle générique n'est pas un sol en mode fantôme.

## Touches

| Action | Touche |
|---|---|
| Marcher / courir / sauter (encore près d'un rebord = grimper) | WASD / Maj / Espace |
| Caméra | Souris |
| Frapper / ouvrir une porte | Clic gauche maintenu / clic droit |
| S'asseoir / se lever (viser un siège) | R |
| Danser | F |
| Mode fantôme on/off | G |
| Vue d'ensemble de la maquette | O |
| Menu principal | M |
| Libérer la souris (pour cliquer dans Revit) | Échap |

## Désinstallation

Ferme Revit et double-clique sur `Desinstaller.bat`.

## Confidentialité

Tout est traité localement sur ton ordinateur. Ne partage pas de scènes exportées ni de captures de maquettes que tu n'as pas le droit de partager.

## Crédits

- Personnages 3D générés avec [Meshy](https://www.meshy.ai) (CC BY 4.0), images de départ avec ChatGPT, animations Meshy / Mixamo. Les personnages sont l'auteur et ses amis Camilo, Carlitos et Gabriel.
- [Three.js](https://threejs.org) et [three-mesh-bvh](https://github.com/gkjohnson/three-mesh-bvh) (MIT).
- Inspiré du travail de Nikolai Davydov sur la visite à pied de maquettes Revit.

## Licence

[PolyForm Noncommercial 1.0.0](LICENSE) : gratuit pour usage non commercial. Non affilié à Autodesk ni à Rockstar Games; l'ambiance est inspirée des jeux à monde ouvert classiques, sans aucun élément copié.
