// ═══════════════════════════════════════════════════════════════
//  TITRE       : Hello 3D
//  VERSION     : 0.1
//  DATE        : 2026-12-20
// ───────────────────────────────────────────────────────────────
//  DESCRIPTION :
//  Test de plomberie : une fenêtre WebView2 qui affiche un cube
//  3D animé avec Three.js. Étape 1 du projet de visite 3D.
//
//  HOW-TO :
//  1. Lancer la commande depuis l'onglet DaveTools
//  2. Un cube doit tourner dans la fenêtre (Échap ou X pour fermer)
// ───────────────────────────────────────────────────────────────
//  AUTEUR : David Otalora
// ═══════════════════════════════════════════════════════════════

using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Windows;
using System.Windows.Interop;
using System.IO;

namespace DaveTools.App.Commands;

[Commande("Hello\n3D", "Test WebView2 + Three.js dans Revit.", "Jeux")]
[Transaction(TransactionMode.ReadOnly)]
public class Hello3D : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try
        {
            var fenetre = new FenetreHello3D();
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

public class FenetreHello3D : Window
{
    private readonly WebView2 _web = new();

    public FenetreHello3D()
    {
        Title = "DaveTools - Hello 3D";
        Width = 1000;
        Height = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Le dossier de données doit être écrivable (pas le dossier de Revit)
        _web.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DaveTools", "WebView2")
        };
        Content = _web;

        Loaded += async (s, e) =>
        {
            try
            {
                await _web.EnsureCoreWebView2Async();
                _web.NavigateToString(Html);
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Hello 3D", "WebView2 n'a pas démarré :\n" + ex.Message);
                Close();
            }
        };

        KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    private const string Html = """
        <!DOCTYPE html>
        <html>
        <head>
        <meta charset="utf-8">
        <style>html,body{margin:0;height:100%;overflow:hidden;background:#2a0f4d}</style>
        <script type="importmap">
        { "imports": { "three": "https://cdn.jsdelivr.net/npm/three@0.160.0/build/three.module.js" } }
        </script>
        </head>
        <body>
        <script type="module">
        import * as THREE from 'three';

        const scene = new THREE.Scene();
        scene.background = new THREE.Color(0x2a0f4d);

        const camera = new THREE.PerspectiveCamera(60, innerWidth / innerHeight, 0.1, 100);
        camera.position.set(2, 2, 4);
        camera.lookAt(0, 0, 0);

        const renderer = new THREE.WebGLRenderer({ antialias: true });
        renderer.setSize(innerWidth, innerHeight);
        document.body.appendChild(renderer.domElement);

        scene.add(new THREE.AmbientLight(0xffffff, 0.6));
        const soleil = new THREE.DirectionalLight(0xff77cc, 1.4);
        soleil.position.set(3, 5, 2);
        scene.add(soleil);

        const cube = new THREE.Mesh(
            new THREE.BoxGeometry(1.5, 1.5, 1.5),
            new THREE.MeshStandardMaterial({ color: 0x00e5ff }));
        scene.add(cube);

        addEventListener('resize', () => {
            camera.aspect = innerWidth / innerHeight;
            camera.updateProjectionMatrix();
            renderer.setSize(innerWidth, innerHeight);
        });

        renderer.setAnimationLoop(() => {
            cube.rotation.x += 0.01;
            cube.rotation.y += 0.015;
            renderer.render(scene, camera);
        });
        </script>
        </body>
        </html>
        """;
}