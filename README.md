# BIM City – Revit Edition

**Walk through your Revit model like a video game.** A third-person character, a GTA-inspired atmosphere, and your own BIM model as the city. Everything runs in a window next to Revit.

*(Add a screenshot or GIF here.)*

[Version française](README.fr.md)

## Features

- Exports the active **3D view** of Revit (with its section box) and lets you walk in it in third person.
- Works with **linked models**: tick the links you want to see (coordination, like Navisworks, but walkable).
- Real collisions, stairs, doors you can open, seats you can sit on, ledges you can climb.
- **Ghost mode (G)**: walk through everything except floors and stairs. Handy when a door bug blocks you.
- Overview of the whole model with one key (**O**), double-click to drop your character anywhere.
- Four playable characters. Everything runs offline, nothing is uploaded.

## Install

1. Download `BIMCity-Revit2025-2026.zip` from the [Releases](../../releases) page and extract the **whole** zip.
2. Close Revit and double-click `Installer.bat` (installs for Revit 2025 and/or 2026, no admin rights needed).
3. Open Revit: tab **DaveTools** → panel **Jeux** → button **BIM City**.

Requirements: Windows, Revit 2025 or 2026, Microsoft WebView2 (already included in Windows 11 and Edge).

## Use

1. Open a **3D view** and turn on its **Section Box** (mandatory). Shrink it around the area you want to explore.
2. Click **BIM City**, choose a character, tick the Revit links you want (4 max), press **Play**.
3. Double-click a surface to drop your character.

A good first test: Autodesk's free sample `rac_basic_sample_project` (not included here, get it from Revit's Samples folder or from Autodesk).

## Limits

- Section box required; the view must stay under **10 million triangles** (use a smaller box, fewer links or a lower view Detail Level).
- Maximum **4 links** plus the open model.
- The export is a snapshot: it does not update while you play.
- Floors are detected by Revit category (floors, stairs, ramps, roofs, foundations, topography). A "floor" modeled as a wall or generic model is not ground in ghost mode.

## Controls

| Action | Key |
|---|---|
| Walk / run / jump (again near a ledge = climb) | WASD / Shift / Space |
| Camera | Mouse |
| Punch / open a door | Hold left click / right click |
| Sit down / stand up (aim at a seat) | R |
| Dance | F |
| Ghost mode on/off | G |
| Overview of the whole model | O |
| Main menu | M |
| Release the mouse (to click in Revit) | Esc |

## Uninstall

Close Revit and double-click `Desinstaller.bat`.

## Privacy

Everything is processed locally on your computer. Do not share exported scenes or screenshots of models you are not allowed to share.

## Credits

- 3D characters generated with [Meshy](https://www.meshy.ai) (CC BY 4.0), concept images with ChatGPT, animations Meshy / Mixamo. The characters are the author and his friends Camilo, Carlitos and Gabriel.
- [Three.js](https://threejs.org) and [three-mesh-bvh](https://github.com/gkjohnson/three-mesh-bvh) (MIT).
- Inspired by the work of Nikolai Davydov on walking inside Revit models.

## License

[PolyForm Noncommercial 1.0.0](LICENSE): free for non-commercial use. Not affiliated with Autodesk or Rockstar Games; the atmosphere is inspired by classic open-world games, with no copied assets.
