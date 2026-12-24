// ═══════════════════════════════════════════════════════════════
//  jeu.js : visite 3D à pied, ambiance « Vice Revit » (coucher de soleil façon San Andreas)
//  Modifie les RÉGLAGES ci-dessous, puis relance la commande dans
//  Revit (pas besoin de recompiler ni de fermer Revit).
// ═══════════════════════════════════════════════════════════════
import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';

const hud = document.getElementById('hud');
const aide = document.getElementById('aide');
const version = new URLSearchParams(location.search).get('v') ?? '0';

function erreur(e) {
    document.getElementById('chargement-jeu')?.remove();
    hud.textContent = 'Erreur : ' + (e?.message ?? e);
    hud.style.color = '#ff8080';
    console.error(e);
}
addEventListener('error', ev => erreur(ev.error ?? ev.message));
addEventListener('unhandledrejection', ev => erreur(ev.reason));

// ── Écran de chargement (la suite de la barre du menu : de 60 % à 100 %) ──
const chgStyle = document.createElement('style');
chgStyle.textContent = `
  #chargement-jeu { position:fixed; inset:0; z-index:9999; display:flex; align-items:center; justify-content:center; background:rgba(20,10,5,.92); transition:opacity .5s; }
  #chargement-jeu .boite { width:min(680px,86vw); text-align:center; }
  #chargement-jeu h3 { margin:0 0 18px; font:italic 900 30px 'Arial Black',Impact,sans-serif; letter-spacing:4px; text-transform:uppercase; color:#fff3cf; -webkit-text-stroke:4px #2a1408; paint-order:stroke fill; text-shadow:0 0 16px #ff9a3c; }
  #chargement-jeu .piste { height:26px; border:4px solid #1a0f08; border-radius:4px; background:#2d1a0d; overflow:hidden; box-shadow:0 0 20px #ff9a3c44; }
  #chargement-jeu .remplie { height:100%; width:60%; background:linear-gradient(#ffd28a,#ff9a3c); transition:width .25s; position:relative; overflow:hidden; }
  #chargement-jeu .remplie::after { content:''; position:absolute; top:0; bottom:0; width:60px; background:linear-gradient(90deg,transparent,#fff8,transparent); animation:reflet-jeu 1.3s linear infinite; }
  @keyframes reflet-jeu { from { transform:translateX(-80px); } to { transform:translateX(760px); } }
  #chargement-jeu .pct { margin-top:12px; font:900 22px 'Arial Black',sans-serif; color:#7ed957; }
  #chargement-jeu .txt { margin-top:6px; font:16px 'Segoe UI',sans-serif; color:#ffd28a; min-height:22px; }`;
document.head.appendChild(chgStyle);
const chargement = document.createElement('div');
chargement.id = 'chargement-jeu';
chargement.innerHTML = '<div class="boite"><h3>Building your city</h3><div class="piste"><div class="remplie"></div></div><div class="pct">60 %</div><div class="txt">Loading the scene…</div></div>';
document.body.appendChild(chargement);
const chgBarre = chargement.querySelector('.remplie'), chgPct = chargement.querySelector('.pct'), chgTxt = chargement.querySelector('.txt');
function etape(pct, texte) { chgBarre.style.width = pct + '%'; chgPct.textContent = pct + ' %'; chgTxt.textContent = texte; return new Promise(r => setTimeout(r, 30)); }
function finChargement() {
    chgBarre.style.width = '100%'; chgPct.textContent = '100 %'; chgTxt.textContent = 'Ready!';
    setTimeout(() => { chargement.style.opacity = '0'; setTimeout(() => chargement.remove(), 600); }, 250);
}

// ── RÉGLAGES ────────────────────────────────────────────────────
const HAUTEUR = 1.75;          // taille du personnage (m)
const RAYON = 0.3;             // rayon de la capsule de collision (m)
const GRAVITE = -22;           // m/s²
const SAUT = 7;                // vitesse de saut (m/s)
const MARCHE = 2.6;            // m/s
const COURSE = 5.8;            // m/s (touche Maj)
const DISTANCE_CAMERA = 3.6;   // caméra derrière le personnage (m)
const PAS_PHYSIQUE = 5;        // sous-étapes par image (évite de traverser les murs)
const HAUTEUR_MARCHE = 0.4;    // plus haute marche franchissable sans sauter (m)
const PORTEE = 2.8;            // distance max pour ouvrir une porte (m)
const OUVERTURE_PORTE = 1.75;  // angle d'ouverture (radians, 1.75 = environ 100°)
const VITESSE_PORTE = 6;       // vitesse d'ouverture
const DUREE_COUP = 0.35;       // durée du coup de bras (s)
const INVERSER_CHARNIERE = true;  // si la porte pivote du mauvais côté : mets true

// ── Personnage animé (fichier Gta/Modeles/Dave_Perso.glb) ──
// Personnages du menu : ajouter ici les amis quand leur fichier .glb existe dans Gta/Modeles
// (toutes les animations viennent du fichier de Dave : même squelette Mixamo, donc pas besoin d'animer les autres)
const PERSOS = { dave: 'modeles/Dave_Perso.glb', camilo: 'modeles/Camilo_Perso.glb', carlitos: 'modeles/Carlitos_Perso.glb', gabriel: 'modeles/Gabriel_Perso.glb' };
const FICHIER_PERSO = PERSOS[new URLSearchParams(location.search).get('perso') ?? 'dave'] ?? PERSOS.dave;
const HAUTEUR_MODELE = 1.9;     // taille du personnage dans le fichier GLB (m) : change si le fichier change
const ANIM_MARCHE_REF = 1.8;   // vitesse (m/s) à laquelle la marche joue à vitesse normale : baisse = pas plus lents
const ANIM_COURSE_REF = 4.2;   // idem pour la course
const COUP_VITESSE = 1.25;     // boxe (clic gauche maintenu) : vitesse de lecture (1 = normal)
const PORTE_DEBUT = 0.4;       // geste d'ouvrir une porte : début (s)
const PORTE_DUREE = 1.1;       // durée jouée (s)
const PORTE_VITESSE = 1.5;
const SAUT_DEBUT = 0.45;       // saut : on saute le début (le temps de plier les genoux)
const SAUT_VITESSE = 1.5;
const HAUTEUR_GRIMPE_MAX = 2.1;  // hauteur max (m) d'un rebord qu'on peut grimper, mesurée depuis le sol d'où on a sauté
const PORTEE_GRIMPE = 1.0;       // distance max (m) devant lui pour trouver le mur
const DUREE_GRIMPE = 1.0;        // durée du grimpé (s) quand il n'y a pas d'animation dédiée
const ANIM_GRIMPE = '';          // nom exact de l'animation de grimpé dans le GLB ('' = on cherche climb / hang / vault / mantle)
const ARGENT_PAR_COUP = 10;     // $ gagnés à chaque coup de poing
const COUP_PERIODE = 0.55;       // secondes entre deux coups (boxe maintenue)
const PORTEE_SIEGE = 2.4;        // distance max (m) pour s'asseoir sur le siège visé
const TEMPS_ASSIS_SOMMEIL = 15;
const HANCHES_AU_DESSUS_SIEGE = 0.10;  // hauteur (m) du bassin au-dessus de l’assise : monte-le si la chaise « traverse » le personnage
const SIEGE_HAUTEUR_MIN = 0.40;        // un pouf très bas est traité comme une assise à 40 cm  // secondes assis avant de s'endormir
const TEMPS_ENNUI = 12;        // secondes immobile avant les pompes
const NB_POMPES = 5;           // nombre de pompes
const POMPES_HAUT = 1.85;      // dans l'animation « idle_to_push_up » : bras tendus (s)
const POMPES_BAS = 2.5;        // idem : poitrine près du sol (s)
const POMPES_VITESSE = 1.4;   // vitesse d'une pompe (1 = normal)
const POMPES_VITESSE_DESCENTE = 1.0;   // vitesse pour se mettre au sol
const POMPES_VITESSE_MONTEE = 1.5;     // vitesse pour se relever
const TEMPS_COURSE_ESSOUFFLE = 4;  // course continue (s) avant de reprendre son souffle à l'arrêt
const DUREE_RELEVER = 1.8;     // durée de « Arise » (se relever)

// ── AMBIANCE (coucher de soleil façon San Andreas) : change les couleurs ici ──
const AMBIANCE = {
    directionSoleil: [0.8, 0.2, 0.55],    // d'où vient le soleil (x, hauteur, z) : hauteur petite = soleil bas
    couleurSoleil: 0xffb25e,              // lumière du soleil (orange doré)
    intensiteSoleil: 1.7,
    lumiereCiel: 0xffdcae,                // lumière venant du ciel (beige chaud)
    lumiereSol: 0x8a6240,                 // reflets venant du sol (brun chaud)
    intensiteAmbiante: 1.05,
    brume: 0xe2a468,                      // couleur de la brume au loin (poussière orangée)
    brumeDebut: 50,                       // distance où la brume commence (m)
    brumeFin: 520,                        // distance où tout est dans la brume (m)
    filtreImage: 'sepia(0.32) saturate(0.88) contrast(1.06) brightness(1.03)',   // « filtre » de couleur global ('' = aucun)
    coinsSombres: 0.5                     // 0 = pas de coins sombres
};

const AIDE_ORBITE = 'DOUBLE-CLICK on the ground to choose where your character appears  ·  left drag = rotate  ·  right drag = move  ·  wheel = zoom  ·  O = whole model  ·  M = main menu';
const AIDE_PERSO = 'WASD = walk · Shift = run · Space = jump (again near a ledge = climb) · mouse = camera · hold LEFT CLICK = punch · RIGHT CLICK = open a door · R = sit (aim at a seat) · F = dance · G = ghost mode (walk through everything except floors and stairs) · O = orbit view · M = main menu · Esc = release the mouse (to click in Revit)';

async function demarrer() {
    const { MeshBVH, acceleratedRaycast } = await import('three-mesh-bvh');
    THREE.Mesh.prototype.raycast = acceleratedRaycast;

    // ── Scène, caméra, rendu ──
    const scene = new THREE.Scene();
    scene.background = new THREE.Color(AMBIANCE.brume);
    scene.fog = new THREE.Fog(AMBIANCE.brume, AMBIANCE.brumeDebut, AMBIANCE.brumeFin);   // brume chaude au loin
    const camera = new THREE.PerspectiveCamera(70, innerWidth / innerHeight, 0.15, 5000);
    const renderer = new THREE.WebGLRenderer({ antialias: true });
    renderer.setSize(innerWidth, innerHeight);
    renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
    document.body.appendChild(renderer.domElement);

    // Petit viseur au centre de l'écran (visible seulement en mode personnage)
    const viseur = document.createElement('div');
    viseur.style.cssText = 'position:fixed;left:50%;top:50%;width:10px;height:10px;margin:-6px 0 0 -6px;border:1px solid rgba(255,255,255,.55);box-sizing:content-box;' +
        'border-radius:50%;background:transparent;box-shadow:0 0 2px rgba(0,0,0,.35);pointer-events:none;display:none';
    document.body.appendChild(viseur);

    // Message d'aide au centre de l'écran tant que le personnage n'est pas posé (mode orbite)
    const styleAide = document.createElement('style');
    styleAide.textContent = `
      #aide-poser { position:fixed; left:50%; top:50%; transform:translate(-50%,-50%); width:min(860px,86vw); text-align:center;
        font-family:'Arial Black',Impact,'Segoe UI',sans-serif; font-size:30px; line-height:1.25; letter-spacing:3px; text-transform:uppercase;
        color:#fff; -webkit-text-stroke:5px #2a1408; paint-order:stroke fill; pointer-events:none; user-select:none; display:none;
        text-shadow:0 0 8px #fff, 0 0 20px #fff, 0 0 38px #8fe8ff; animation:pulse-aide 1.8s ease-in-out infinite; }
      @keyframes pulse-aide { 0%,100% { opacity:1; } 50% { opacity:.6; } }`;
    document.head.appendChild(styleAide);
    const aidePoser = document.createElement('div');
    aidePoser.id = 'aide-poser';
    aidePoser.textContent = 'Double-click on a surface to drop your character into the model';
    document.body.appendChild(aidePoser);

    // Indicateur du mode fantôme
    const badgeFantome = document.createElement('div');
    badgeFantome.style.cssText = "position:fixed;left:50%;top:92px;transform:translateX(-50%);font:900 24px 'Arial Black',Impact,sans-serif;letter-spacing:4px;text-transform:uppercase;" +
        "color:#e8fbff;-webkit-text-stroke:4px #0b2a33;paint-order:stroke fill;text-shadow:0 0 10px #8fe8ff,0 0 24px #8fe8ff;pointer-events:none;user-select:none;display:none;white-space:nowrap";
    badgeFantome.textContent = 'GHOST MODE';
    document.body.appendChild(badgeFantome);

    // Lumière de fin de journée : ciel chaud en haut, reflets violets au sol, soleil bas orangé
    const dirSoleil = new THREE.Vector3(...AMBIANCE.directionSoleil).normalize();
    scene.add(new THREE.HemisphereLight(AMBIANCE.lumiereCiel, AMBIANCE.lumiereSol, AMBIANCE.intensiteAmbiante));
    const soleil = new THREE.DirectionalLight(AMBIANCE.couleurSoleil, AMBIANCE.intensiteSoleil);
    soleil.position.copy(dirSoleil).multiplyScalar(100);
    scene.add(soleil);

    // Look « vieille console » : image un peu délavée et chaude + coins sombres
    renderer.domElement.style.filter = AMBIANCE.filtreImage;
    const filtre = document.createElement('div');
    filtre.style.cssText = 'position:fixed;inset:0;pointer-events:none;z-index:0;' +
        'background:radial-gradient(ellipse at center, rgba(0,0,0,0) 50%, rgba(60,30,10,' + AMBIANCE.coinsSombres + ') 100%)';
    document.body.insertBefore(filtre, document.body.firstChild);

    // Ciel de coucher de soleil : orange doré à l'horizon, rose saumon, puis violet et bleu nuit en haut
    const ciel = new THREE.Mesh(
        new THREE.SphereGeometry(1000, 48, 24),
        new THREE.ShaderMaterial({
            side: THREE.BackSide, depthWrite: false, fog: false,
            uniforms: { sol: { value: dirSoleil } },
            vertexShader: `varying vec3 vPos;
                void main() { vPos = position; gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0); }`,
            fragmentShader: `varying vec3 vPos; uniform vec3 sol;
                void main() {
                    vec3 d = normalize(vPos);
                    float h = d.y;
                    vec3 horizon = vec3(1.00, 0.78, 0.42);   // or jaune, tout en bas
                    vec3 bas     = vec3(1.00, 0.58, 0.28);   // orange
                    vec3 milieu  = vec3(0.88, 0.66, 0.52);   // beige rosé poussiéreux
                    vec3 haut    = vec3(0.45, 0.62, 0.72);   // bleu-vert pâle
                    vec3 zenith  = vec3(0.28, 0.46, 0.64);   // bleu profond (tout en haut)
                    vec3 c;
                    if (h < 0.0) {
                        c = mix(horizon, vec3(0.55, 0.38, 0.25), min(-h * 4.0, 1.0));
                    } else {
                        c = mix(horizon, bas, smoothstep(0.0, 0.10, h));
                        c = mix(c, milieu, smoothstep(0.08, 0.30, h));
                        c = mix(c, haut, smoothstep(0.25, 0.60, h));
                        c = mix(c, zenith, smoothstep(0.55, 1.0, h));
                    }
                    float s = max(dot(d, normalize(sol)), 0.0);
                    c += vec3(1.0, 0.72, 0.32) * pow(s, 4.0) * 0.45;       // grand halo chaud autour du soleil
                    c += vec3(1.0, 0.85, 0.50) * pow(s, 40.0) * 0.55;      // éclat éblouissant
                    c += vec3(1.0, 0.95, 0.75) * pow(s, 900.0) * 2.5;      // le disque du soleil
                    c += vec3(1.0, 0.62, 0.28) * exp(-abs(h) * 12.0) * 0.20;   // brume lumineuse sur l'horizon
                    gl_FragColor = vec4(c, 1.0);
                }`
        }));
    scene.add(ciel);

    // ── Modèle exporté de Revit ──
    // Fichier binaire : [taille du texte] [JSON : portes, sièges, pièces, stats] [remplissage] [positions et couleurs en float32]
    await etape(62, 'Loading the scene file…');
    const tampon = await (await fetch('scene.bin?v=' + version)).arrayBuffer();
    await etape(70, 'Reading the model data…');
    const tailleMeta = new DataView(tampon).getUint32(0, true);
    const data = JSON.parse(new TextDecoder().decode(new Uint8Array(tampon, 4, tailleMeta)));
    {
        let pos = (4 + tailleMeta + 3) & ~3;
        const lire = n => { const a = new Float32Array(tampon, pos, n); pos += n * 4; return a; };
        const nOp = data.nOpaque, nVe = data.nVerre;
        data.opaque = { p: lire(nOp * 9), c: lire(nOp * 3) };
        data.verre  = { p: lire(nVe * 9), c: lire(nVe * 3) };
        const nSo = data.nSol ?? 0;
        data.sol    = { p: lire(nSo * 9), c: lire(nSo * 3) };        // planchers, escaliers, toits, terrain
    }

    function construire(d, materiau) {
        if (!d.p.length) return null;
        const nbTri = d.p.length / 9;
        const couleurs = new Float32Array(nbTri * 9);
        for (let i = 0; i < nbTri; i++) {
            for (let k = 0; k < 3; k++) {
                couleurs[i * 9 + k * 3]     = d.c[i * 3];
                couleurs[i * 9 + k * 3 + 1] = d.c[i * 3 + 1];
                couleurs[i * 9 + k * 3 + 2] = d.c[i * 3 + 2];
            }
        }
        const g = new THREE.BufferGeometry();
        g.setAttribute('position', new THREE.BufferAttribute(d.p instanceof Float32Array ? d.p : new Float32Array(d.p), 3));
        g.setAttribute('color', new THREE.BufferAttribute(couleurs, 3));
        g.computeVertexNormals();
        return new THREE.Mesh(g, materiau);
    }

    await etape(75, 'Building the 3D model…');
    const matOpaque = new THREE.MeshLambertMaterial({ vertexColors: true, side: THREE.DoubleSide });
    const groupe = new THREE.Group();
    const opaque = construire(data.opaque, matOpaque);
    const verre = construire(data.verre, new THREE.MeshLambertMaterial({
        vertexColors: true, side: THREE.DoubleSide, transparent: true, opacity: 0.35, depthWrite: false }));
    if (opaque) groupe.add(opaque);
    if (verre) groupe.add(verre);
    // Planchers : un morceau par source (0 = maquette ouverte, puis les liens). Quand deux planchers sont au même endroit,
    // la source la plus basse est dessinée un peu « devant » (décalage de profondeur invisible) : toujours le même gagnant, plus de clignotement.
    {
        const rangs = data.solRangs ?? [data.sol.p.length / 9];
        let debut = 0;
        rangs.forEach((n, r) => {
            if (n > 0) {
                const mat = matOpaque.clone();
                mat.polygonOffset = true;
                mat.polygonOffsetFactor = -(rangs.length - r);
                mat.polygonOffsetUnits = -(rangs.length - r) * 4;
                const m = construire({ p: data.sol.p.subarray(debut * 9, (debut + n) * 9), c: data.sol.c.subarray(debut * 3, (debut + n) * 3) }, mat);
                if (m) groupe.add(m);
            }
            debut += n;
        });
    }
    scene.add(groupe);

    // ── Collisions : tous les triangles dans une structure rapide (BVH) ──
    hud.textContent = 'Construction des collisions…';
    await etape(85, 'Building collisions… (the longest step, the bar may pause)');
    const nbOpaque = data.opaque.p.length;
    const nbVerre = data.verre.p.length;
    const positions = new Float32Array(nbOpaque + nbVerre + data.sol.p.length);
    positions.set(data.opaque.p, 0);
    positions.set(data.verre.p, nbOpaque);
    positions.set(data.sol.p, nbOpaque + nbVerre);
    const geoCollision = new THREE.BufferGeometry();
    geoCollision.setAttribute('position', new THREE.BufferAttribute(positions, 3));
    geoCollision.boundsTree = new MeshBVH(geoCollision);
    const collisionneur = new THREE.Mesh(geoCollision, new THREE.MeshBasicMaterial({ side: THREE.DoubleSide }));

    // ── Les portes : chaque panneau pivote autour de sa charnière ──
    // ── Sièges (chaises, sofas, bancs...) exportés depuis Revit ──
    const sieges = [];
    for (const d of (data.sieges ?? [])) {
        const f = new THREE.Vector3(d.f[0], 0, d.f[1]).normalize();
        const l = new THREE.Vector3(-f.z, 0, f.x);
        const c = new THREE.Vector3(d.c[0], d.c[1], d.c[2]);
        const mat = new THREE.Matrix4().makeBasis(l, new THREE.Vector3(0, 1, 0), f);
        mat.setPosition(c.x, c.y + d.h / 2, c.z);
        const inv = mat.clone().invert();
        const demi = new THREE.Vector3(d.w / 2 + 0.08, d.h / 2 + 0.05, d.d / 2 + 0.08);
        sieges.push({ c, f, l, w: d.w, d: d.d, h: d.h, mat, inv, boite: new THREE.Box3(demi.clone().negate(), demi) });
    }

    const portes = [];
    for (const d of (data.portes ?? [])) {
        if (!d.p.length) continue;
        let hinge = new THREE.Vector3(...d.h);
        let bout = new THREE.Vector3(...d.e);
        if (INVERSER_CHARNIERE) [hinge, bout] = [bout, hinge];

        const visible = construire(d, matOpaque);
        visible.position.set(-hinge.x, -hinge.y, -hinge.z);     // la géométrie est en coordonnées monde
        const pivot = new THREE.Group();
        pivot.position.copy(hinge);
        pivot.add(visible);
        scene.add(pivot);

        const geo = new THREE.BufferGeometry();
        geo.setAttribute('position', new THREE.BufferAttribute(new Float32Array(d.p), 3));
        geo.boundsTree = new MeshBVH(geo);
        const axe = new THREE.Vector3(bout.x - hinge.x, 0, bout.z - hinge.z).normalize();
        portes.push({
            pivot, visible, hinge, axe, geo,
            boite: new THREE.Box3().setFromBufferAttribute(geo.attributes.position),
            angle: 0, cible: 0
        });
    }
    const objetsCamera = [collisionneur, ...portes.map(p => p.visible)];

    // ── Caméra orbite de départ ──
    const boite = new THREE.Box3().setFromObject(groupe);
    const centre = boite.getCenter(new THREE.Vector3());
    const taille = boite.getSize(new THREE.Vector3()).length();
    camera.position.set(centre.x + taille * 0.6, centre.y + taille * 0.5, centre.z + taille * 0.6);
    const controles = new OrbitControls(camera, renderer.domElement);
    controles.target.copy(centre);
    controles.update();

    // ── Le personnage (en blocs, couleurs néon) ──
    function construirePerso() {
        const g = new THREE.Group();
        const cube = (w, h, d, c) => new THREE.Mesh(new THREE.BoxGeometry(w, h, d), new THREE.MeshLambertMaterial({ color: c }));
        const placer = (m, x, y, z) => { m.position.set(x, y, z); g.add(m); };
        placer(cube(0.46, 0.6, 0.25, 0xff4fa3), 0, 1.15, 0);      // torse
        placer(cube(0.24, 0.26, 0.24, 0xe0ac88), 0, 1.58, 0);     // tête
        placer(cube(0.26, 0.07, 0.1, 0x111111), 0, 1.6, 0.1);     // lunettes
        placer(cube(0.26, 0.08, 0.26, 0x222222), 0, 1.73, 0);     // cheveux
        const membre = (x, yHaut, longueur, largeur, couleur) => {
            const pivot = new THREE.Group();
            pivot.position.set(x, yHaut, 0);
            const m = cube(largeur, longueur, largeur, couleur);
            m.position.y = -longueur / 2;
            pivot.add(m);
            g.add(pivot);
            return pivot;
        };
        g.jambeG = membre(-0.12, 0.85, 0.85, 0.18, 0x00d9ff);
        g.jambeD = membre(0.12, 0.85, 0.85, 0.18, 0x00d9ff);
        g.brasG = membre(-0.3, 1.42, 0.6, 0.12, 0xff4fa3);
        g.brasD = membre(0.3, 1.42, 0.6, 0.12, 0xff4fa3);
        return g;
    }
    const perso = construirePerso();
    perso.visible = false;
    scene.add(perso);

    // ── Le vrai personnage (GLB + animations) : si le fichier manque, on garde les blocs ──
    const NOMS_FIGER_Y = ['Fall3'];      // animations dont on fige aussi la hauteur du bassin
    let mixer = null;
    const actions = {};
    try {
        hud.textContent = 'Chargement du personnage…';
        await etape(96, 'Loading your character…');
        const gltf = await new GLTFLoader().loadAsync(FICHIER_PERSO + '?v=' + version);
        const modele = gltf.scene;
        // Un autre personnage que Dave : on lui applique les animations de Dave
        const clips = FICHIER_PERSO === PERSOS.dave
            ? gltf.animations
            : (await new GLTFLoader().loadAsync(PERSOS.dave + '?v=' + version)).animations;
        modele.scale.setScalar(HAUTEUR / HAUTEUR_MODELE);
        modele.traverse(o => {
            if (o.isMesh || o.isSkinnedMesh) {
                o.frustumCulled = false;
                const ancien = o.material;
                o.material = new THREE.MeshLambertMaterial({ map: ancien.map ?? null, color: 0xffffff });
            }
        });
        // Pas de déplacement « dans l'animation » : c'est le jeu qui déplace le personnage
        for (const clip of clips) {
            for (const t of clip.tracks) {
                if (/Hips\.position$/.test(t.name)) {
                    const v = t.values;
                    const figer = NOMS_FIGER_Y.includes(clip.name);
                    const x0 = v[0], z0 = v[2];
                    for (let i = 0; i < v.length; i += 3) {
                        v[i] = x0; v[i + 2] = z0;
                        if (figer) v[i + 1] = 1.0;      // hauteur normale du bassin (debout)
                    }
                }
            }
        }
        for (const g of perso.children.slice()) perso.remove(g);   // enlève les blocs
        perso.add(modele);
        mixer = new THREE.AnimationMixer(modele);
        for (const clip of clips) actions[clip.name] = mixer.clipAction(clip);
        console.log('Animations du personnage :', Object.keys(actions).join(', '));
    } catch (e) {
        console.warn('Personnage GLB indisponible, on garde les blocs :', e);
    }

    // ── État du jeu ──
    const pos = new THREE.Vector3();            // position des pieds
    const vel = new THREE.Vector3();
    const dirMouv = new THREE.Vector3();
    const souhait = new THREE.Vector3();
    const depart = new THREE.Vector3();
    const sauvePos = new THREE.Vector3();
    const sauveVel = new THREE.Vector3();
    let yaw = 0, pitch = 0.35, cap = 0, phase = 0;
    let vitesseH = 0, vitesseCible = 0;
    let surLeSol = false;
    let coup = 0;                               // animation du coup de bras (1 -> 0)
    let court = false;                          // touche Maj enfoncée
    let mort = false, relever = 0;              // mort / en train de se relever
    let danse = false;
    let etatSaut = false, tempsAir = 0, tempsSol = 0;
    let tempsImmobile = 0, tempsCourse = 0;
    let courant = '', courantAction = null;     // animation en cours
    let uneFois = null;                         // geste ponctuel (coup, porte...) : { reste }
    let assis = null;                           // assis sur un siège : { s, S, phase, t, ... }
    let grimpe = null;                          // grimpé en cours : { t, dur, pts, ... }
    let ySol = 0;                               // hauteur du dernier sol touché
    let boxe = false;                           // clic gauche maintenu : boxe en boucle
    let coupRestant = 0;                        // combo de coups en cours : le personnage ne bouge pas
    let pompes = null;                          // pompes en cours : { phase, t, rep, sens }
    let mode = 'orbite';
    let fantome = false;       // mode fantôme (touche G) : on traverse tout sauf les sols
    let geoSol = null;         // collisions des seuls sols (construites à la première activation)
    let dernierPointSur = new THREE.Vector3();
    const touches = new Set();

    const rayonSouris = new THREE.Raycaster();
    rayonSouris.firstHitOnly = true;
    const rayonCamera = new THREE.Raycaster();
    rayonCamera.firstHitOnly = true;

    const s = data.stats;
    hud.textContent = `${s.elements} éléments · ${s.triangles} triangles · ${portes.length} portes` +
        (s.tronque ? ' · MODÈLE TRONQUÉ (trop lourd : décoche un lien ou coupe avec une boîte de section)' : '');
    finChargement();
    aide.textContent = AIDE_ORBITE; aide.classList.add('grande');
    aidePoser.style.display = 'block';

    // ── Passer d'un mode à l'autre ──
    function poser(point) {
        pos.copy(point);
        pos.y += 0.05;
        dernierPointSur.copy(pos);
        vel.set(0, 0, 0);
        vitesseH = 0;
        surLeSol = false;
        const d = camera.getWorldDirection(new THREE.Vector3());
        yaw = Math.atan2(d.x, d.z);
        pitch = 0.35;
        cap = yaw;
        perso.visible = true;
        viseur.style.display = 'block';
        aidePoser.style.display = 'none';
        mode = 'perso';
        controles.enabled = false;
        const p = renderer.domElement.requestPointerLock();
        if (p && p.catch) p.catch(() => {});
        aide.textContent = AIDE_PERSO; aide.classList.remove('grande');
    }

    // Vue d'ensemble de la maquette (comme « zoom étendu » dans Revit) : touche O
    function vueGenerale() {
        camera.position.set(centre.x + taille * 0.6, centre.y + taille * 0.5, centre.z + taille * 0.6);
        controles.target.copy(centre);
        controles.update();
    }

    function passerEnOrbite() {
        if (mode === 'orbite') { vueGenerale(); return; }       // déjà en orbite : O refait la vue d'ensemble
        mode = 'orbite';
        controles.enabled = true;
        viseur.style.display = 'none';
        desactiverFantome();
        aidePoser.style.display = 'block';
        vueGenerale();
        document.exitPointerLock();
        aide.textContent = AIDE_ORBITE; aide.classList.add('grande');
    }

    // ── S'asseoir : on vise un siège Revit, touche F ──
    const invite = document.createElement('div');
    invite.style.cssText = 'position:fixed;left:50%;top:57%;transform:translateX(-50%);color:#fff;font-size:15px;' +
        'font-weight:600;text-shadow:0 1px 4px #3a0f2a,0 0 8px #ff9a3c;pointer-events:none;display:none';
    document.body.appendChild(invite);
    const _rayLocal = new THREE.Ray(), _pt = new THREE.Vector3();

    // Le siège visé par le viseur (au centre de l'écran), à portée et pas caché par un mur
    function siegeVise() {
        if (!sieges.length) return null;
        rayonSouris.setFromCamera(new THREE.Vector2(0, 0), camera);
        const ray = rayonSouris.ray;
        let meilleur = null, dMin = DISTANCE_CAMERA + PORTEE + 2;
        for (const s of sieges) {
            _rayLocal.origin.copy(ray.origin).applyMatrix4(s.inv);
            _rayLocal.direction.copy(ray.direction).transformDirection(s.inv);
            if (!_rayLocal.intersectBox(s.boite, _pt)) continue;
            const mondial = _pt.clone().applyMatrix4(s.mat);
            const dist = mondial.distanceTo(ray.origin);
            if (dist < dMin && Math.hypot(mondial.x - pos.x, mondial.z - pos.z) <= PORTEE_SIEGE) {
                dMin = dist; meilleur = { s, point: mondial, dist };
            }
        }
        if (!meilleur) return null;
        const mur = lancer(ray.origin, ray.direction, meilleur.dist - 0.1);   // un mur cache le siège
        return mur.length ? null : meilleur;
    }

    function toucheSiege() {
        if (mode !== 'perso') return;
        if (assis) { if (assis.phase !== 'leve') leverSiege(); return; }
        if (mort || relever > 0 || pompes || grimpe || boxe) return;
        const v = siegeVise();
        if (v) sasseoir(v.s, v.point);
    }

    function positionAssise(a, b) {          // b = 0 (assis) .. 1 (endormi) : le bassin est un peu décalé entre les deux animations
        const esc = HAUTEUR / HAUTEUR_MODELE;
        const dec = (x0, x1) => (x0 + (x1 - x0) * b) * esc;
        return new THREE.Vector3(
            a.S.x + a.f.x * dec(0.45, 0.33),
            a.haut - (dec(0.58, 0.56) - HANCHES_AU_DESSUS_SIEGE),
            a.S.z + a.f.z * dec(0.45, 0.33));
    }

    function sasseoir(s, pointVise) {
        // Place sur le siège : au point visé le long d'un sofa/banc, au centre pour une chaise
        const demi = s.w / 2 - 0.3;
        let sl = 0;
        if (demi > 0.05) sl = THREE.MathUtils.clamp((pointVise.x - s.c.x) * s.l.x + (pointVise.z - s.c.z) * s.l.z, -demi, demi);
        const S = new THREE.Vector3(s.c.x + s.l.x * sl, 0, s.c.z + s.l.z * sl);

        // Hauteur de l'assise : un rayon vers le bas à travers le siège (sinon 45 cm)
        let haut = s.c.y + 0.45;
        const h = lancer(_v1.set(S.x + s.f.x * 0.05, s.c.y + s.h + 0.2, S.z + s.f.z * 0.05), BAS, s.h + 0.4);
        if (h.length && h[0].point.y > s.c.y + 0.25 && h[0].point.y < s.c.y + 0.95) haut = h[0].point.y;
        haut = Math.max(haut, s.c.y + SIEGE_HAUTEUR_MIN);

        const cap2 = Math.atan2(s.f.x, s.f.z);
        const a = { s, S, f: s.f.clone(), cap: cap2, haut, phase: 'monte', t: 0, assisDepuis: 0, dort: 0,
                    depart: pos.clone(), solY: pos.y };
        a.arrivee = positionAssise(a, 0);
        assis = a;
        cap = cap2;
        vel.set(0, 0, 0); vitesseH = 0;
        uneFois = null; coupRestant = 0; danse = false; tempsImmobile = 0; tempsCourse = 0;
        jouer('Chair_Sit_Idle_M', { fondu: 0.35 });
    }

    function leverSiege() {
        const a = assis;
        // Où se relever : devant, puis sur les côtés, puis derrière (premier endroit libre au sol)
        const s = a.s;
        const essais = [
            [a.f.x, a.f.z, 0.85], [s.l.x, s.l.z, s.w / 2 + 0.45], [-s.l.x, -s.l.z, s.w / 2 + 0.45], [-a.f.x, -a.f.z, 0.85]
        ];
        let choix = null;
        for (const [dx, dz, dist] of essais) {
            const x = a.S.x + dx * dist, z = a.S.z + dz * dist;
            const sol = lancer(_v1.set(x, a.haut + 0.3, z), BAS, 2.2);
            if (!sol.length) continue;
            const y = sol[0].point.y;
            if (Math.abs(y - s.c.y) > 0.35) continue;                              // pas le même niveau
            const mur = lancer(_v2.set(a.S.x, y + 0.5, a.S.z), new THREE.Vector3(dx, 0, dz), dist + RAYON);
            if (mur.length) continue;                                              // un meuble ou un mur bloque
            choix = new THREE.Vector3(x, y + 0.02, z);
            break;
        }
        if (!choix) choix = new THREE.Vector3(a.S.x + a.f.x * 0.85, a.solY, a.S.z + a.f.z * 0.85);
        a.depart = pos.clone();
        a.arrivee = choix;
        a.phase = 'leve';
        a.t = 0;
        jouer('Idle', { fondu: 0.35 });
    }

    function majAssis(dt) {
        const a = assis;
        a.t += dt;
        const lisse = x => x * x * (3 - 2 * x);
        if (a.phase === 'monte') {
            const p = Math.min(1, a.t / 0.6);
            pos.lerpVectors(a.depart, a.arrivee, lisse(p));
            if (p >= 1) { a.phase = 'assis'; a.t = 0; }
        } else if (a.phase === 'assis' || a.phase === 'dort') {
            a.assisDepuis += dt;
            if (a.phase === 'assis' && a.assisDepuis > TEMPS_ASSIS_SOMMEIL && actions['Dozing_Elderly']) {
                a.phase = 'dort';
                jouer('Dozing_Elderly', { fondu: 0.9 });
            }
            if (a.phase === 'dort') a.dort = Math.min(1, a.dort + dt / 0.9);
            pos.copy(positionAssise(a, a.dort));
        } else if (a.phase === 'leve') {
            const p = Math.min(1, a.t / 0.55);
            pos.lerpVectors(a.depart, a.arrivee, lisse(p));
            if (p >= 1) {
                pos.copy(a.arrivee);
                assis = null;
                vel.set(0, 0, 0); vitesseH = 0;
                surLeSol = true; etatSaut = false; tempsAir = 0; tempsSol = 0.2; tempsImmobile = 0;
                dernierPointSur.copy(pos);
            }
        }
        vel.set(0, 0, 0);
    }

    function majInvite() {
        let texte = '';
        if (mode === 'perso' && !mort && relever <= 0) {
            if (assis) texte = assis.phase === 'leve' ? '' : 'R — se lever';
            else if (!pompes && !grimpe && !boxe && siegeVise()) texte = 'R — s’asseoir';
        }
        if (texte) { invite.textContent = texte; invite.style.display = 'block'; }
        else invite.style.display = 'none';
    }

    // ── Grimper un rebord : Espace une 2e fois en l'air, près d'un mur ou d'une clôture ──
    const _v1 = new THREE.Vector3(), _v2 = new THREE.Vector3();
    const HAUT = new THREE.Vector3(0, 1, 0), BAS = new THREE.Vector3(0, -1, 0);
    function lancer(origine, direction, portee) {
        if (fantome) return [];
        rayonSouris.set(origine, direction);
        rayonSouris.near = 0;
        rayonSouris.far = portee;
        return rayonSouris.intersectObject(collisionneur);
    }

    function nomAnimGrimpe() {
        if (ANIM_GRIMPE && actions[ANIM_GRIMPE]) return ANIM_GRIMPE;
        return Object.keys(actions).find(n => /climb|hang|vault|mantle|ledge/i.test(n)) || '';
    }

    function tenterGrimper() {
        if (mode !== 'perso' || mort || relever > 0 || pompes || grimpe || boxe || assis) return;
        if (surLeSol && !etatSaut) return;                     // au sol : c'est un simple saut
        const f = new THREE.Vector3(Math.sin(cap), 0, Math.cos(cap));

        // 1. Un mur devant lui ? (rayons horizontaux à plusieurs hauteurs)
        let dw = Infinity;
        for (const hh of [0.5, 0.9, 1.3, 1.7]) {
            const h = lancer(_v1.set(pos.x, pos.y + hh, pos.z), f, PORTEE_GRIMPE);
            if (h.length && Math.abs(h[0].face.normal.y) < 0.5) dw = Math.min(dw, h[0].distance);
        }
        if (!isFinite(dw)) return;

        // 2. Le dessus du rebord, avec de la place pour se tenir debout
        for (const avance of [0.5, 0.35, 0.25]) {
            const d = dw + avance;
            const ox = pos.x + f.x * d, oz = pos.z + f.z * d;
            const hs = lancer(_v1.set(ox, pos.y + 2.4, oz), BAS, 3.2);
            if (!hs.length || Math.abs(hs[0].face.normal.y) < 0.7) continue;
            const top = hs[0].point.y;
            if (top - pos.y < 0.15 || top - pos.y > 2.2) continue;      // trop bas ou hors de portée des mains
            if (top - ySol > HAUTEUR_GRIMPE_MAX) continue;              // trop haut pour grimper
            if (lancer(_v1.set(ox, top + 0.05, oz), HAUT, HAUTEUR - 0.1).length) continue;   // plafond au-dessus

            // 3. C'est bon : trajet en 3 temps (se coller au mur, monter, passer par-dessus)
            const xm = pos.x + f.x * (dw - RAYON - 0.03), zm = pos.z + f.z * (dw - RAYON - 0.03);
            const yBas = Math.max(pos.y, top - 1.1);
            const pts = [
                pos.clone(),
                new THREE.Vector3(xm, yBas, zm),
                new THREE.Vector3(xm, top + 0.02, zm),
                new THREE.Vector3(ox, top + 0.02, oz)
            ];
            const nom = nomAnimGrimpe();
            let dur = DUREE_GRIMPE;
            if (nom) {
                dur = Math.min(3, Math.max(0.8, actions[nom].getClip().duration));
                jouer(nom, { boucle: false, fondu: 0.1 });
                courant = nom + '#';
            } else if (actions['Regular_Jump']) {
                jouer('Regular_Jump', { boucle: false, fondu: 0.1, vitesse: 1.2, debut: SAUT_DEBUT });
                courant = 'Regular_Jump#';
            }
            grimpe = { t: 0, dur, pts };
            cap = Math.atan2(f.x, f.z);
            vel.set(0, 0, 0); vitesseH = 0;
            etatSaut = true; uneFois = null; coupRestant = 0; danse = false; tempsImmobile = 0;
            return;
        }
    }

    function majGrimpe(dt) {
        const g = grimpe;
        g.t += dt;
        const p = Math.min(1, g.t / g.dur);
        const lisse = x => x * x * (3 - 2 * x);
        const [a, b, c, e] = g.pts;
        if (p < 0.2)       pos.lerpVectors(a, b, lisse(p / 0.2));
        else if (p < 0.65) pos.lerpVectors(b, c, lisse((p - 0.2) / 0.45));
        else               pos.lerpVectors(c, e, lisse((p - 0.65) / 0.35));
        vel.set(0, 0, 0);
        if (p >= 1) {
            pos.copy(e);
            grimpe = null;
            surLeSol = true; etatSaut = false; tempsAir = 0; tempsSol = 0.2;
            tempsImmobile = 0; vitesseH = 0;
            dernierPointSur.copy(pos);
        }
    }

    // ── Action (clic droit / E) : ouvrir ou fermer la porte visée ──
    function agir() {
        if (mode !== 'perso' || mort || relever > 0 || grimpe || assis) return;
        if (pompes) { if (pompes.phase !== 'montee') pompes.phase = 'montee'; return; }   // se relève d'abord
        if (coupRestant > 0 || boxe) return;                          // geste en cours

        rayonSouris.setFromCamera(new THREE.Vector2(0, 0), camera);
        rayonSouris.far = DISTANCE_CAMERA + PORTEE + 1;

        let porteVisee = null, distPorte = Infinity, pointPorte = null;
        for (const p of portes) {
            const h = rayonSouris.intersectObject(p.visible);
            if (h.length && h[0].distance < distPorte) {
                distPorte = h[0].distance; porteVisee = p; pointPorte = h[0].point;
            }
        }
        if (!porteVisee) return;

        const mur = rayonSouris.intersectObject(collisionneur);
        if (mur.length && mur[0].distance < distPorte) return;          // un mur cache la porte

        const dx = pointPorte.x - pos.x, dz = pointPorte.z - pos.z;
        if (Math.hypot(dx, dz) > PORTEE) return;                        // trop loin

        tempsImmobile = 0;
        danse = false;
        if (porteVisee.cible === 0) {
            // ouvre en s'éloignant du joueur
            const d = new THREE.Vector3(porteVisee.axe.z, 0, -porteVisee.axe.x);
            const v = new THREE.Vector3(pos.x - porteVisee.hinge.x, 0, pos.z - porteVisee.hinge.z);
            porteVisee.cible = (v.dot(d) > 0 ? -1 : 1) * OUVERTURE_PORTE;
        } else {
            porteVisee.cible = 0;
        }
        geste('open_door', PORTE_DEBUT, PORTE_DUREE, PORTE_VITESSE);   // le geste de la main, à l'ouverture comme à la fermeture
        coupRestant = PORTE_DUREE / PORTE_VITESSE;
    }

    // ── Entrées ──
    addEventListener('keydown', e => {
        if (e.code === 'Escape') return;   // Échap : le navigateur libère la souris tout seul
        if (e.code === 'KeyM') { if (!e.repeat) { document.exitPointerLock(); touches.clear(); window.chrome.webview.postMessage('menu'); } return; }   // M : retour au menu principal
        if (e.code === 'KeyO') { passerEnOrbite(); return; }
        if (e.code === 'KeyF') { if (!e.repeat && !mort && !pompes && !assis) danse = (danse === 'Hip_Hop_Dance_3') ? false : 'Hip_Hop_Dance_3'; return; }
        if (e.code === 'KeyR') { if (!e.repeat) toucheSiege(); return; }
        if (e.code === 'KeyG') { if (!e.repeat) basculerFantome(); return; }
        if (e.code === 'KeyK') { if (!e.repeat) basculerMort(); return; }
        if (e.code === 'Space' && !e.repeat) tenterGrimper();
        if (e.code === 'Space' || e.code.startsWith('Arrow')) e.preventDefault();
        touches.add(e.code);
    });
    addEventListener('keyup', e => touches.delete(e.code));

    addEventListener('contextmenu', e => e.preventDefault());
    addEventListener('mousedown', e => {
        if (e.button === 2) agir();
        // clic gauche maintenu = boxe en boucle (seulement une fois la souris capturée par le jeu)
        if (e.button === 0 && mode === 'perso' && document.pointerLockElement && !mort && relever <= 0 && !grimpe && !assis) {
            boxe = true; coup = 1; danse = false; tempsImmobile = 0;
        }
    });
    addEventListener('mouseup', e => { if (e.button === 0) boxe = false; });
    addEventListener('blur', () => { boxe = false; });
    document.addEventListener('pointerlockchange', () => { if (!document.pointerLockElement) boxe = false; });
    addEventListener('mousemove', e => {
        if (mode !== 'perso' || !document.pointerLockElement) return;
        yaw -= e.movementX * 0.0025;
        pitch = THREE.MathUtils.clamp(pitch + e.movementY * 0.0025, -0.2, 1.3);
    });
    renderer.domElement.addEventListener('click', () => {
        if (mode === 'perso' && !document.pointerLockElement) {
            const p = renderer.domElement.requestPointerLock();
            if (p && p.catch) p.catch(() => {});
        }
    });
    renderer.domElement.addEventListener('dblclick', e => {
        if (mode !== 'orbite') return;
        const ndc = new THREE.Vector2(e.clientX / innerWidth * 2 - 1, -(e.clientY / innerHeight) * 2 + 1);
        rayonSouris.setFromCamera(ndc, camera);
        rayonSouris.far = Infinity;
        const touches3d = rayonSouris.intersectObject(collisionneur);
        if (touches3d.length) poser(touches3d[0].point);
    });
    addEventListener('resize', () => {
        camera.aspect = innerWidth / innerHeight;
        camera.updateProjectionMatrix();
        renderer.setSize(innerWidth, innerHeight);
    });

    // ── Logique du personnage ──
    function lireEntrees(dt) {
        const av = (touches.has('KeyW') ? 1 : 0) - (touches.has('KeyS') ? 1 : 0);
        const dr = (touches.has('KeyD') ? 1 : 0) - (touches.has('KeyA') ? 1 : 0);
        if (touches.has('ArrowLeft')) yaw += 1.8 * dt;
        if (touches.has('ArrowRight')) yaw -= 1.8 * dt;
        if (touches.has('ArrowUp')) pitch = Math.max(-0.2, pitch - 1.2 * dt);
        if (touches.has('ArrowDown')) pitch = Math.min(1.3, pitch + 1.2 * dt);

        const fx = Math.sin(yaw), fz = Math.cos(yaw);       // direction « avant » de la caméra
        souhait.set(fx * av - fz * dr, 0, fz * av + fx * dr);
        const bouge = souhait.lengthSq() > 0;
        // une touche de déplacement (ou le saut) pendant les pompes : il se relève d'abord
        if (pompes && pompes.phase !== 'montee' && (bouge || touches.has('Space'))) pompes.phase = 'montee';
        // une touche de déplacement (ou le saut) quand il est assis : il se lève d'abord
        if (assis && (assis.phase === 'assis' || assis.phase === 'dort') && (bouge || touches.has('Space'))) leverSiege();
        const fige = mort || relever > 0 || pompes || coupRestant > 0 || boxe || grimpe || assis;
        if (bouge && !fige) { souhait.normalize(); dirMouv.copy(souhait); }
        court = touches.has('ShiftLeft') || touches.has('ShiftRight');
        if (fige) { souhait.set(0, 0, 0); }
        const veutBouger = souhait.lengthSq() > 0;
        if (veutBouger) { danse = false; tempsImmobile = 0; }
        vitesseCible = veutBouger ? (court ? COURSE : MARCHE) : 0;
        vitesseH += (vitesseCible - vitesseH) * Math.min(1, 12 * dt);
        if (vitesseH < 0.02) vitesseH = 0;
    }

    const seg = new THREE.Line3();
    const zone = new THREE.Box3();
    const pointTri = new THREE.Vector3();
    const pointCap = new THREE.Vector3();
    const nouvellePos = new THREE.Vector3();
    const deltaV = new THREE.Vector3();

    // ── Mode fantôme (touche G) : on traverse tout sauf les planchers, escaliers, toits et le terrain ──
    const memoireMat = new Map();
    function appliquerFantome(actif) {
        perso.traverse(o => {
            if (!o.material) return;
            for (const m of (Array.isArray(o.material) ? o.material : [o.material])) {
                if (!m) continue;
                if (actif) {
                    if (!memoireMat.has(m)) memoireMat.set(m, { t: m.transparent, o: m.opacity, d: m.depthWrite });
                    m.transparent = true; m.opacity = 0.35; m.depthWrite = false; m.needsUpdate = true;
                } else {
                    const mem = memoireMat.get(m);
                    if (mem) { m.transparent = mem.t; m.opacity = mem.o; m.depthWrite = mem.d; m.needsUpdate = true; }
                }
            }
        });
        if (!actif) memoireMat.clear();
    }
    let minuteurBadge = 0;
    function afficherBadge(texte, duree) {
        badgeFantome.textContent = texte; badgeFantome.style.display = 'block';
        clearTimeout(minuteurBadge);
        if (duree) minuteurBadge = setTimeout(() => { if (!fantome) badgeFantome.style.display = 'none'; badgeFantome.textContent = 'GHOST MODE'; }, duree);
    }
    function desactiverFantome() {
        if (!fantome) return;
        fantome = false;
        appliquerFantome(false);
        badgeFantome.style.display = 'none';
    }
    function basculerFantome() {
        if (mode !== 'perso' || assis) return;
        if (fantome) { desactiverFantome(); return; }
        if (!data.sol.p.length) { afficherBadge('No floors found in this view', 2500); return; }
        if (!geoSol) {
            geoSol = new THREE.BufferGeometry();
            geoSol.setAttribute('position', new THREE.BufferAttribute(data.sol.p, 3));
            geoSol.boundsTree = new MeshBVH(geoSol);
        }
        fantome = true;
        appliquerFantome(true);
        afficherBadge('GHOST MODE', 0);
    }

    // La capsule (pieds -> tête) est repoussée par chaque triangle qu'elle touche
    function pousser(arbre) {
        arbre.shapecast({
            intersectsBounds: b => b.intersectsBox(zone),
            intersectsTriangle: tri => {
                const distance = tri.closestPointToSegment(seg, pointTri, pointCap);
                if (distance < RAYON) {
                    const profondeur = RAYON - distance;
                    const dir = pointCap.sub(pointTri).normalize();
                    seg.start.addScaledVector(dir, profondeur);
                    seg.end.addScaledVector(dir, profondeur);
                }
            }
        });
    }

    function resoudre(dt) {
        seg.start.set(pos.x, pos.y + RAYON, pos.z);
        seg.end.set(pos.x, pos.y + HAUTEUR - RAYON, pos.z);
        zone.makeEmpty();
        zone.expandByPoint(seg.start);
        zone.expandByPoint(seg.end);
        zone.min.addScalar(-RAYON);
        zone.max.addScalar(RAYON);

        pousser(fantome ? geoSol.boundsTree : geoCollision.boundsTree);
        // une porte fermée (ou qui se referme) bloque, une porte ouverte laisse passer
        for (const p of portes) {
            if (!fantome && p.cible === 0 && p.boite.intersectsBox(zone)) pousser(p.geo.boundsTree);
        }

        nouvellePos.set(seg.start.x, seg.start.y - RAYON, seg.start.z);
        deltaV.subVectors(nouvellePos, pos);
        // Poussé surtout vers le haut = on est sur le sol
        surLeSol = deltaV.y > Math.abs(dt * vel.y * 0.25);
        const decalage = Math.max(0, deltaV.length() - 1e-5);
        deltaV.normalize().multiplyScalar(decalage);
        pos.add(deltaV);

        if (!surLeSol) {
            deltaV.normalize();
            vel.addScaledVector(deltaV, -deltaV.dot(vel));
        } else {
            vel.set(0, 0, 0);
            dernierPointSur.copy(pos);
        }
    }

    // Escaliers : si on est bloqué par une marche, on essaie de monter dessus
    function tenterMarche(dx, dz, dt) {
        sauvePos.copy(pos);
        sauveVel.copy(vel);
        const sauveSol = surLeSol;
        const faitAvant = Math.hypot(pos.x - depart.x, pos.z - depart.z);

        pos.set(depart.x + dx, depart.y + HAUTEUR_MARCHE, depart.z + dz);
        vel.set(0, 0, 0);
        resoudre(dt);

        const monte = pos.y - depart.y;
        const fait = Math.hypot(pos.x - depart.x, pos.z - depart.z);
        const voulu = Math.hypot(dx, dz);

        if (monte >= HAUTEUR_MARCHE - 0.02 && fait > faitAvant + voulu * 0.3) {
            // on a de la place : redescendre jusqu'à toucher le dessus de la marche
            for (let i = 0; i < 9; i++) {
                pos.y -= HAUTEUR_MARCHE / 8;
                const y0 = pos.y;
                resoudre(dt);
                if (pos.y > y0 + 1e-4) break;
            }
            vel.set(0, 0, 0);
        } else {
            pos.copy(sauvePos);
            vel.copy(sauveVel);
            surLeSol = sauveSol;
        }
    }

    function etapePhysique(dt, saute) {
        const etaitAuSol = surLeSol;
        if (surLeSol) {
            vel.y = dt * GRAVITE;
            if (saute) vel.y = SAUT;
        } else {
            vel.y += dt * GRAVITE;
        }
        depart.copy(pos);
        const dx = dirMouv.x * vitesseH * dt;
        const dz = dirMouv.z * vitesseH * dt;
        pos.addScaledVector(vel, dt);
        pos.x += dx;
        pos.z += dz;
        resoudre(dt);

        if (etaitAuSol && vel.y <= 0.1 && (dx !== 0 || dz !== 0)) {
            const voulu = Math.hypot(dx, dz);
            const fait = Math.hypot(pos.x - depart.x, pos.z - depart.z);
            if (fait < voulu * 0.6) tenterMarche(dx, dz, dt);
        }

        if (pos.y < boite.min.y - 30) {              // tombé hors du monde : retour au dernier point sûr
            pos.copy(dernierPointSur);
            vel.set(0, 0, 0);
            etatSaut = false;
            seRelever();
        }
    }

    function angleDiff(a, b) {
        let d = a - b;
        while (d > Math.PI) d -= 2 * Math.PI;
        while (d < -Math.PI) d += 2 * Math.PI;
        return d;
    }

    // ── Animations du personnage ──
    function jouer(nom, { boucle = true, fondu = 0.2, vitesse = 1, debut = 0 } = {}) {
        const a = actions[nom];
        if (!a) return;
        if (courant === nom) { a.setEffectiveTimeScale(vitesse); return; }
        a.reset();
        a.enabled = true;
        a.setEffectiveWeight(1);
        a.setEffectiveTimeScale(vitesse);
        a.setLoop(boucle ? THREE.LoopRepeat : THREE.LoopOnce, Infinity);
        a.clampWhenFinished = !boucle;
        a.time = debut;
        if (courantAction && courantAction !== a) a.crossFadeFrom(courantAction, fondu, false);
        else a.fadeIn(fondu);
        a.play();
        courant = nom;
        courantAction = a;
    }

    // Geste ponctuel (coup, porte...) : on joue un morceau de l'animation, puis on revient
    function geste(nom, debut, duree, vitesse) {
        if (!mixer || !actions[nom]) return;
        jouer(nom, { boucle: false, fondu: 0.08, vitesse, debut });
        courant = nom + '#';                     // force un nouveau départ au prochain geste
        uneFois = { reste: duree / vitesse };
    }

    function seRelever() {
        mort = false;
        relever = DUREE_RELEVER;
        uneFois = null; pompes = null; coupRestant = 0;
        jouer('Arise', { boucle: false, fondu: 0.1 });
        courant = 'Arise#';
    }

    function basculerMort() {
        if (mode !== 'perso' || relever > 0) return;
        if (!mort) {
            mort = true; danse = false; uneFois = null; pompes = null; coupRestant = 0; boxe = false; grimpe = null; assis = null;
            jouer('Dead', { boucle: false, fondu: 0.15 });
        } else {
            seRelever();
        }
    }

    // ── Pompes : descendre au sol, NB_POMPES pompes, se relever ──
    // L'animation « idle_to_push_up » va de debout (0 s) jusqu'en bas d'une pompe (2.5 s).
    // On la pilote à la main : descente (0 → HAUT), va-et-vient (HAUT ↔ BAS) puis retour (→ 0).
    function commencerPompes() {
        jouer('idle_to_push_up', { boucle: true, fondu: 0.3 });
        actions['idle_to_push_up'].setEffectiveTimeScale(0);      // c'est nous qui avançons le temps
        pompes = { phase: 'descente', t: 0, rep: 0, sens: 1 };
        actions['idle_to_push_up'].time = 0;
    }

    function majPompes(dt) {                       // renvoie true quand c'est fini
        const p = pompes;
        if (p.phase === 'descente') {
            p.t += dt * POMPES_VITESSE_DESCENTE;
            if (p.t >= POMPES_HAUT) { p.t = POMPES_HAUT; p.phase = 'pompes'; p.sens = 1; }
        } else if (p.phase === 'pompes') {
            p.t += p.sens * dt * POMPES_VITESSE;
            if (p.sens > 0 && p.t >= POMPES_BAS) { p.t = POMPES_BAS; p.sens = -1; }
            else if (p.sens < 0 && p.t <= POMPES_HAUT) {
                p.t = POMPES_HAUT; p.sens = 1; p.rep++;
                if (p.rep >= NB_POMPES) p.phase = 'montee';
            }
        } else {
            p.t -= dt * POMPES_VITESSE_MONTEE;
            if (p.t <= 0) {
                pompes = null;
                tempsImmobile = 0;                  // le compteur d'ennui repart de zéro
                return true;
            }
        }
        actions['idle_to_push_up'].time = p.t;
        return false;
    }

    function majAnimation(dt) {
        if (relever > 0) { relever -= dt; if (relever > 0) return; }
        if (mort) return;                                    // « Dead » reste figé sur la dernière image
        if (grimpe) return;                                  // le grimpé joue tout seul
        if (assis) return;                                   // assis : majAssis s'en occupe
        if (coupRestant > 0) coupRestant = Math.max(0, coupRestant - dt);
        if (pompes && !majPompes(dt)) return;                // true = pompes terminées : on continue normalement
        if (uneFois) { uneFois.reste -= dt; if (uneFois.reste > 0) return; uneFois = null; }

        // Boxe tant que le clic gauche est maintenu : le combo de coups tourne en boucle
        if (boxe && surLeSol && actions['Punch_Combo_1']) {
            tempsImmobile = 0; tempsCourse = 0;
            jouer('Punch_Combo_1', { boucle: true, fondu: 0.12, vitesse: COUP_VITESSE });
            return;
        }

        if (surLeSol) { tempsSol += dt; tempsAir = 0; } else { tempsAir += dt; tempsSol = 0; }
        if (surLeSol && tempsSol > 0.1) etatSaut = false;

        // En l'air
        if (!surLeSol && tempsAir > 0.12 && vel.y < -11) { jouer('Fall3', { fondu: 0.2 }); return; }
        if (etatSaut) return;                                // le saut joue tout seul jusqu'à l'atterrissage

        // Au sol
        if (vitesseH > 0.15) {
            tempsImmobile = 0;
            if (vitesseH > MARCHE * 1.25) {
                tempsCourse += dt;
                jouer('Running', { vitesse: Math.min(1.6, Math.max(0.6, vitesseH / ANIM_COURSE_REF)) });
            } else {
                tempsCourse = 0;
                jouer('Casual_Walk', { vitesse: Math.min(1.8, Math.max(0.5, vitesseH / ANIM_MARCHE_REF)) });
            }
            return;
        }

        // Immobile
        if (tempsCourse > TEMPS_COURSE_ESSOUFFLE) {
            tempsCourse = 0;
            geste('Catching_Breath', 0, 3, 1);
            return;
        }
        tempsCourse = 0;
        tempsImmobile += dt;
        if (danse && actions[danse]) { jouer(danse); return; }
        if (tempsImmobile > TEMPS_ENNUI && actions['idle_to_push_up']) { commencerPompes(); return; }
        jouer('Idle');
    }

    function animerPerso(dt) {
        perso.position.copy(pos);
        if (vitesseH > 0.1 && !mort && relever <= 0) {
            const cible = Math.atan2(dirMouv.x, dirMouv.z);
            cap += angleDiff(cible, cap) * Math.min(1, 12 * dt);
        }
        perso.rotation.y = cap;
        if (mixer) {
            majAnimation(dt);
            mixer.update(dt);
            if (coup > 0) coup = Math.max(0, coup - dt / DUREE_COUP);
            return;
        }
        phase += dt * vitesseH * 2.4;
        const amp = Math.min(1, vitesseH / COURSE) * 0.9 + (vitesseH > 0.1 ? 0.15 : 0);
        const sw = Math.sin(phase) * (surLeSol ? amp : 0.3);
        perso.jambeG.rotation.x = sw;
        perso.jambeD.rotation.x = -sw;
        perso.brasG.rotation.x = -sw;
        perso.brasD.rotation.x = sw;

        // Coup de bras droit (clic droit), comme dans Minecraft
        if (coup > 0) {
            coup = Math.max(0, coup - dt / DUREE_COUP);
            const t = 1 - coup;
            perso.brasD.rotation.x = -Math.sin(Math.PI * t) * 2.0;
        }
    }

    const tete = new THREE.Vector3();
    const versCamera = new THREE.Vector3();
    function majCamera() {
        tete.set(pos.x, pos.y + HAUTEUR * 0.9, pos.z);
        versCamera.set(-Math.sin(yaw) * Math.cos(pitch), Math.sin(pitch), -Math.cos(yaw) * Math.cos(pitch)).normalize();
        let dist = DISTANCE_CAMERA;
        rayonCamera.set(tete, versCamera);
        rayonCamera.far = dist + 0.3;
        const murs = fantome ? [] : rayonCamera.intersectObjects(objetsCamera);
        if (murs.length) dist = Math.max(0.4, murs[0].distance - 0.3);   // la caméra ne traverse pas les murs
        camera.position.copy(tete).addScaledVector(versCamera, dist);
        camera.lookAt(tete);
    }

    // ═════════════ HUD « BIM City » ═════════════
    const HUD_COULEUR = '#ffb25e';
    const hudCss = document.createElement('style');
    hudCss.textContent = `
      #hud { left:50%!important; top:6px!important; transform:translateX(-50%); font-size:11px!important; opacity:.55; }
      #aide.grande { left:50%!important; right:auto!important; transform:translateX(-50%); bottom:26px!important; max-width:90vw; width:max-content; text-align:center; font-size:15px!important; opacity:1; padding:8px 18px; background:rgba(26,15,8,.72); border:2px solid #ffb25e88; border-radius:6px; }
      #aide { left:auto!important; right:12px!important; bottom:10px!important; max-width:300px; text-align:right; font-size:11px!important; opacity:.75; line-height:1.35; }
      .hud-b { position:fixed; pointer-events:none; font-family:'Arial Black',Impact,'Segoe UI',sans-serif; user-select:none; transition:opacity .25s; }
      #hud-logo { left:22px; top:14px; line-height:.86; transform:skewX(-8deg); }
      #hud-logo .a { display:block; font-size:62px; letter-spacing:2px; color:#fff3cf; -webkit-text-stroke:3px #2a1408; paint-order:stroke fill; text-shadow:3px 3px 0 #2a1408, 0 0 14px #ff9a3c; }
      #hud-logo .b { display:block; font-size:44px; letter-spacing:6px; margin-left:6px; color:#ff9a3c; -webkit-text-stroke:3px #2a1408; paint-order:stroke fill; text-shadow:3px 3px 0 #2a1408; }
      #hud-logo .c { display:block; font-size:12px; letter-spacing:5px; margin:6px 0 0 8px; color:#fff3cf; text-shadow:1px 1px 0 #2a1408; font-family:'Segoe UI',sans-serif; font-weight:700; }
      #hud-droite { right:22px; top:16px; display:flex; flex-direction:column; align-items:flex-end; gap:6px; width:230px; }
      #hud-haut { display:flex; align-items:center; gap:14px; }
      #hud-icone { width:74px; height:74px; border:4px solid #1a0f08; background:rgba(40,24,12,.55); border-radius:10px; box-shadow:0 0 0 2px #ffb25e55; }
      #hud-heure { font-size:30px; color:#f3e6c4; -webkit-text-stroke:4px #1a0f08; paint-order:stroke fill; letter-spacing:2px; }
      #hud-vie { width:140px; height:12px; border:3px solid #1a0f08; background:#3a0d0d; border-radius:2px; overflow:hidden; align-self:flex-end; }
      #hud-vie i { display:block; height:100%; width:100%; background:linear-gradient(#ff5a4a,#b3180f); transition:width .25s; }
      #hud-argent { font-size:34px; color:#7ed957; -webkit-text-stroke:5px #11240a; paint-order:stroke fill; letter-spacing:1px; text-shadow:0 0 10px #7ed95755; }
      #hud-gain { font-size:22px; color:#bff5a0; -webkit-text-stroke:4px #11240a; paint-order:stroke fill; opacity:0; position:fixed; right:30px; top:186px; }
      #hud-carte { left:20px; bottom:20px; width:208px; height:208px; }
      #hud-piece { left:50%; bottom:46px; transform:translateX(-50%); font-size:34px; color:#fff3cf; -webkit-text-stroke:5px #2a1408; paint-order:stroke fill; letter-spacing:3px; font-style:italic; text-transform:uppercase; text-shadow:0 0 16px #ff9a3c; opacity:0; white-space:nowrap; }
    `;
    document.head.appendChild(hudCss);

    const hudRacine = document.createElement('div');
    hudRacine.innerHTML = `
      <div class="hud-b" id="hud-logo"><span class="a">BIM</span><span class="b">CITY</span><span class="c">REVIT EDITION</span></div>
      <div class="hud-b" id="hud-droite">
        <div id="hud-haut">
          <div id="hud-heure">00:00</div>
          <svg id="hud-icone" viewBox="0 0 64 64">
            <g stroke="#1a0f08" stroke-width="2.6" stroke-linejoin="round" stroke-linecap="round">
              <path d="M19 49 h26 v9 a3 3 0 0 1 -3 3 h-20 a3 3 0 0 1 -3 -3 z" fill="#c9b38a"/>
              <path d="M12 29 q0 -4 4 -4 h32 q4 0 4 4 v14 q0 8 -8 8 h-24 q-8 0 -8 -8 z" fill="#f1ddb6"/>
              <rect x="11" y="13" width="11" height="22" rx="5.5" fill="#f1ddb6"/>
              <rect x="21" y="9" width="11" height="25" rx="5.5" fill="#f1ddb6"/>
              <rect x="31" y="9" width="11" height="25" rx="5.5" fill="#f1ddb6"/>
              <rect x="41" y="13" width="11" height="22" rx="5.5" fill="#f1ddb6"/>
              <path d="M8 38 q0 -6 7 -6 h22 q6 0 6 6 q0 6 -6 6 h-18 q-11 0 -11 -6 z" fill="#f1ddb6"/>
            </g>
            <path d="M16.5 20 v5 M26.5 17 v6 M36.5 17 v6 M46.5 20 v5" stroke="#1a0f08" stroke-width="2" stroke-linecap="round" fill="none" opacity=".75"/>
          </svg>
        </div>
        <div id="hud-vie"><i></i></div>
        <div id="hud-argent">$00000000</div>
      </div>
      <div class="hud-b" id="hud-gain">+10 $</div>
      <canvas class="hud-b" id="hud-carte" width="208" height="208"></canvas>
      <div class="hud-b" id="hud-piece"></div>`;
    document.body.appendChild(hudRacine);
    const elLogo = document.getElementById('hud-logo'), elDroite = document.getElementById('hud-droite'),
          elHeure = document.getElementById('hud-heure'), elVie = document.querySelector('#hud-vie i'),
          elArgent = document.getElementById('hud-argent'), elGain = document.getElementById('hud-gain'),
          elCarte = document.getElementById('hud-carte'), elPiece = document.getElementById('hud-piece');
    const ctxCarte = elCarte.getContext('2d');
    const touteLaHud = [elLogo, elDroite, elCarte, elPiece];

    // ── Argent : chaque coup de poing rapporte ──
    let argent = 0, argentAffiche = 0, minuteurCoup = 0, gainTemps = 0, gainTotal = 0;
    function gagner(n) {
        argent += n;
        gainTotal = gainTemps > 0 ? gainTotal + n : n;
        gainTemps = 1.2;
        elGain.textContent = '+' + gainTotal + ' $';
    }

    // ── Pièces Revit : le nom s'affiche quand on entre dans une pièce ──
    const pieces = (data.pieces ?? []).map(d => {
        let x0 = 1e9, x1 = -1e9, z0 = 1e9, z1 = -1e9;
        for (let i = 0; i < d.p.length; i += 2) {
            x0 = Math.min(x0, d.p[i]); x1 = Math.max(x1, d.p[i]);
            z0 = Math.min(z0, d.p[i + 1]); z1 = Math.max(z1, d.p[i + 1]);
        }
        return { n: d.n, y0: d.z0, y1: d.z1, p: d.p, x0, x1, z0, z1 };
    });
    function pieceA(x, y, z) {
        for (const r of pieces) {
            if (x < r.x0 || x > r.x1 || z < r.z0 || z > r.z1 || y < r.y0 - 0.3 || y > r.y1) continue;
            let dedans = false;
            for (let i = 0, j = r.p.length - 2; i < r.p.length; j = i, i += 2) {
                const xi = r.p[i], zi = r.p[i + 1], xj = r.p[j], zj = r.p[j + 1];
                if ((zi > z) !== (zj > z) && x < (xj - xi) * (z - zi) / (zj - zi) + xi) dedans = !dedans;
            }
            if (dedans) return r.n;
        }
        return '';
    }
    let pieceActuelle = '', pieceTemps = 0, pieceMinuteur = 0;

    // ── Minimap : coupe horizontale vue du dessus, rendue dans une petite texture ──
    const CARTE_RAYON = 16;          // mètres autour du personnage
    const CARTE_COUPE = 1.5;         // on retire tout ce qui est plus haut que ça (plafonds, toits)
    const rtCarte = new THREE.WebGLRenderTarget(192, 192, { samples: 4 });
    rtCarte.texture.colorSpace = THREE.SRGBColorSpace;
    const camCarte = new THREE.OrthographicCamera(-CARTE_RAYON, CARTE_RAYON, CARTE_RAYON, -CARTE_RAYON, 1, 200);
    const pixelsCarte = new Uint8Array(192 * 192 * 4);
    const toileCarte = document.createElement('canvas'); toileCarte.width = toileCarte.height = 192;
    const ctxToile = toileCarte.getContext('2d');
    const imgCarte = ctxToile.createImageData(192, 192);
    const _fwd = new THREE.Vector3(), _clr = new THREE.Color();
    let imageCarte = 0;

    function rendreCarte(forward) {
        const oldFog = scene.fog, oldCiel = ciel.visible, oldPerso = perso.visible;
        const oldAlpha = renderer.getClearAlpha(); renderer.getClearColor(_clr); const oldHex = _clr.getHex();
        scene.fog = null; ciel.visible = false; perso.visible = false;
        camCarte.up.set(forward.x, 0, forward.z);
        camCarte.position.set(pos.x, pos.y + 100, pos.z);
        camCarte.lookAt(pos.x, pos.y, pos.z);
        camCarte.near = 100 - CARTE_COUPE;
        camCarte.far = 100 + 40;
        camCarte.updateProjectionMatrix();
        renderer.setClearColor(0x2b1d12, 1);
        renderer.setRenderTarget(rtCarte);
        renderer.clear();
        renderer.render(scene, camCarte);
        renderer.setRenderTarget(null);
        renderer.setClearColor(oldHex, oldAlpha);
        scene.fog = oldFog; ciel.visible = oldCiel; perso.visible = oldPerso;
        renderer.readRenderTargetPixels(rtCarte, 0, 0, 192, 192, pixelsCarte);
        // le bas de l'image GPU est la ligne 0 : on retourne verticalement en recopiant
        for (let y = 0; y < 192; y++) {
            imgCarte.data.set(pixelsCarte.subarray((191 - y) * 768, (192 - y) * 768), y * 768);
        }
        ctxToile.putImageData(imgCarte, 0, 0);
    }

    function dessinerCarte(forward) {
        const W = 208, c = W / 2, R = 96;
        ctxCarte.clearRect(0, 0, W, W);
        ctxCarte.save();
        ctxCarte.beginPath(); ctxCarte.arc(c, c, R, 0, Math.PI * 2); ctxCarte.clip();
        ctxCarte.filter = 'sepia(.55) saturate(.9) contrast(1.1) brightness(.95)';
        ctxCarte.drawImage(toileCarte, c - R, c - R, R * 2, R * 2);
        ctxCarte.filter = 'none';
        ctxCarte.restore();
        // anneau
        ctxCarte.lineWidth = 6; ctxCarte.strokeStyle = '#1a0f08';
        ctxCarte.beginPath(); ctxCarte.arc(c, c, R + 2, 0, Math.PI * 2); ctxCarte.stroke();
        ctxCarte.lineWidth = 1.5; ctxCarte.strokeStyle = '#ffb25eaa';
        ctxCarte.beginPath(); ctxCarte.arc(c, c, R - 1, 0, Math.PI * 2); ctxCarte.stroke();
        // flèche du joueur (toujours vers le haut)
        ctxCarte.fillStyle = '#fff3cf'; ctxCarte.strokeStyle = '#1a0f08'; ctxCarte.lineWidth = 2.5;
        ctxCarte.beginPath(); ctxCarte.moveTo(c, c - 9); ctxCarte.lineTo(c + 6.5, c + 7); ctxCarte.lineTo(c, c + 3); ctxCarte.lineTo(c - 6.5, c + 7); ctxCarte.closePath();
        ctxCarte.fill(); ctxCarte.stroke();
        // le N tourne autour de l'anneau (le nord de Revit est vers -z)
        const nx = -forward.x, nu = -forward.z;
        const nxp = c + nx * (R + 2), nyp = c - nu * (R + 2);
        ctxCarte.fillStyle = '#1a0f08'; ctxCarte.beginPath(); ctxCarte.arc(nxp, nyp, 12, 0, Math.PI * 2); ctxCarte.fill();
        ctxCarte.fillStyle = '#ffb25e'; ctxCarte.font = "900 17px 'Arial Black',Impact,sans-serif";
        ctxCarte.textAlign = 'center'; ctxCarte.textBaseline = 'middle'; ctxCarte.fillText('N', nxp, nyp + 1);
    }

    let heureTexte = '';
    function majHud(dt) {
        const actif = mode === 'perso';
        for (const e of touteLaHud) e.style.opacity = actif ? (e === elPiece ? e.style.opacity : 1) : 0;
        if (!actif) { elGain.style.opacity = 0; return; }

        // heure de l'ordinateur
        const d = new Date();
        const h = String(d.getHours()).padStart(2, '0') + ':' + String(d.getMinutes()).padStart(2, '0');
        if (h !== heureTexte) { heureTexte = h; elHeure.textContent = h; }

        // vie (décorative) : vide quand il est mort
        const cibleVie = mort ? 0 : 100;
        const vie = parseFloat(elVie.dataset.v ?? '100');
        const v2 = vie + (cibleVie - vie) * Math.min(1, 4 * dt);
        elVie.dataset.v = v2; elVie.style.width = v2.toFixed(0) + '%';

        // argent : un coup de poing = +ARGENT_PAR_COUP
        if (boxe && surLeSol && !mort) {
            minuteurCoup -= dt;
            if (minuteurCoup <= 0) { gagner(ARGENT_PAR_COUP); minuteurCoup = COUP_PERIODE; }
        } else minuteurCoup = 0;
        argentAffiche += (argent - argentAffiche) * Math.min(1, 10 * dt);
        if (Math.abs(argent - argentAffiche) < 0.5) argentAffiche = argent;
        elArgent.textContent = '$' + String(Math.round(argentAffiche)).padStart(8, '0');
        if (gainTemps > 0) {
            gainTemps -= dt;
            elGain.style.opacity = Math.min(1, gainTemps * 2);
            elGain.style.transform = 'translateY(' + ((1.2 - gainTemps) * -14).toFixed(1) + 'px)';
        } else elGain.style.opacity = 0;

        // nom de la pièce
        pieceMinuteur -= dt;
        if (pieceMinuteur <= 0 && pieces.length) {
            pieceMinuteur = 0.25;
            const n = pieceA(pos.x, pos.y + 0.4, pos.z);
            if (n !== pieceActuelle) {
                pieceActuelle = n;
                if (n) { elPiece.textContent = n; pieceTemps = 4; }
            }
        }
        if (pieceTemps > 0) { pieceTemps -= dt; elPiece.style.opacity = Math.min(1, pieceTemps * 1.5); }
        else elPiece.style.opacity = 0;

        // minimap : on la redessine 1 image sur 3
        camera.getWorldDirection(_fwd); _fwd.y = 0;
        if (_fwd.lengthSq() < 1e-6) _fwd.set(0, 0, -1);
        _fwd.normalize();
        if ((imageCarte++ % 3) === 0) rendreCarte(_fwd);
        dessinerCarte(_fwd);
    }

    // ── Boucle principale ──
    const horloge = new THREE.Clock();
    renderer.setAnimationLoop(() => {
        const dt = Math.min(horloge.getDelta(), 0.05);

        // animation des portes
        for (const p of portes) {
            if (Math.abs(p.cible - p.angle) > 0.001) {
                p.angle += (p.cible - p.angle) * Math.min(1, VITESSE_PORTE * dt);
                p.pivot.rotation.y = p.angle;
            }
        }

        if (mode === 'perso') {
            lireEntrees(dt);
            const bloque = mort || relever > 0 || pompes || coupRestant > 0 || boxe || grimpe || assis;
            const saute = touches.has('Space') && !bloque;
            if (saute && surLeSol && !etatSaut && mixer) {
                etatSaut = true; danse = false; tempsImmobile = 0; uneFois = null;
                jouer('Regular_Jump', { boucle: false, fondu: 0.08, vitesse: SAUT_VITESSE, debut: SAUT_DEBUT });
                courant = 'Regular_Jump#';
            }
            if (grimpe) majGrimpe(dt);
            else if (assis) majAssis(dt);
            else for (let i = 0; i < PAS_PHYSIQUE; i++) etapePhysique(dt / PAS_PHYSIQUE, saute);
            if (surLeSol && !grimpe && !assis) ySol = pos.y;
            animerPerso(dt);
            majCamera();
            majInvite();
        } else {
            controles.update();
        }
        ciel.position.copy(camera.position);
        renderer.render(scene, camera);
        majHud(dt);
    });
}

demarrer().catch(erreur);