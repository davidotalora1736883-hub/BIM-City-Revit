// ═══════════════════════════════════════════════════════════════
//  jeu.js : visite 3D à pied, ambiance synthwave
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
    hud.textContent = 'Erreur : ' + (e?.message ?? e);
    hud.style.color = '#ff8080';
    console.error(e);
}
addEventListener('error', ev => erreur(ev.error ?? ev.message));
addEventListener('unhandledrejection', ev => erreur(ev.reason));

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
const FICHIER_PERSO = 'modeles/Dave_Perso.glb';
const HAUTEUR_MODELE = 1.9;     // taille du personnage dans le fichier GLB (m) : change si le fichier change
const ANIM_MARCHE_REF = 1.8;   // vitesse (m/s) à laquelle la marche joue à vitesse normale : baisse = pas plus lents
const ANIM_COURSE_REF = 4.2;   // idem pour la course
const COUP_DEBUT = 0.0;        // coup de poing : début dans l'animation (s)
const COUP_DUREE = 0.7;        // coup de poing : durée jouée (s)
const COUP_VITESSE = 1.3;      // coup de poing : vitesse de lecture
const PORTE_DEBUT = 0.4;       // geste d'ouvrir une porte : début (s)
const PORTE_DUREE = 1.1;       // durée jouée (s)
const PORTE_VITESSE = 1.5;
const SAUT_DEBUT = 0.45;       // saut : on saute le début (le temps de plier les genoux)
const SAUT_VITESSE = 1.5;
const TEMPS_ENNUI = 12;        // secondes immobile avant les pompes
const TEMPS_COURSE_ESSOUFFLE = 4;  // course continue (s) avant de reprendre son souffle à l'arrêt
const DUREE_RELEVER = 1.8;     // durée de « Arise » (se relever)

const AIDE_ORBITE = 'Clic gauche = tourner · clic droit = déplacer · molette = zoom · DOUBLE-CLIC sur le sol = poser le personnage';
const AIDE_PERSO = 'WASD = marcher · Maj = courir · Espace = sauter · souris = caméra · CLIC DROIT ou E = frapper / ouvrir une porte · G = danser · K = test mort · O = vue orbite · Échap = libérer la souris, puis quitter';

async function demarrer() {
    const { MeshBVH, acceleratedRaycast } = await import('three-mesh-bvh');
    THREE.Mesh.prototype.raycast = acceleratedRaycast;

    // ── Scène, caméra, rendu ──
    const scene = new THREE.Scene();
    scene.background = new THREE.Color(0x2a0f4d);
    const camera = new THREE.PerspectiveCamera(70, innerWidth / innerHeight, 0.05, 5000);
    const renderer = new THREE.WebGLRenderer({ antialias: true });
    renderer.setSize(innerWidth, innerHeight);
    renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
    document.body.appendChild(renderer.domElement);

    // Petit viseur au centre de l'écran (visible seulement en mode personnage)
    const viseur = document.createElement('div');
    viseur.style.cssText = 'position:fixed;left:50%;top:50%;width:6px;height:6px;margin:-3px 0 0 -3px;' +
        'border-radius:50%;background:#fff;box-shadow:0 0 8px #00e5ff;pointer-events:none;display:none';
    document.body.appendChild(viseur);

    scene.add(new THREE.HemisphereLight(0xffa6e8, 0x1b0b3a, 1.0));
    const soleil = new THREE.DirectionalLight(0xff77cc, 1.2);
    soleil.position.set(50, 100, 30);
    scene.add(soleil);

    // Ciel dégradé (rose à l'horizon, violet en haut)
    const ciel = new THREE.Mesh(
        new THREE.SphereGeometry(1000, 32, 16),
        new THREE.ShaderMaterial({
            side: THREE.BackSide, depthWrite: false,
            vertexShader: `varying vec3 vPos;
                void main() { vPos = position; gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0); }`,
            fragmentShader: `varying vec3 vPos;
                void main() {
                    float h = normalize(vPos).y;
                    vec3 bas = vec3(1.0, 0.45, 0.7), mid = vec3(0.55, 0.2, 0.75), haut = vec3(0.1, 0.05, 0.35);
                    vec3 c = h < 0.0 ? bas : (h < 0.35 ? mix(bas, mid, h / 0.35) : mix(mid, haut, min((h - 0.35) / 0.65, 1.0)));
                    gl_FragColor = vec4(c, 1.0);
                }`
        }));
    scene.add(ciel);

    // ── Modèle exporté de Revit ──
    const data = await (await fetch('scene.json?v=' + version)).json();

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
        g.setAttribute('position', new THREE.Float32BufferAttribute(d.p, 3));
        g.setAttribute('color', new THREE.BufferAttribute(couleurs, 3));
        g.computeVertexNormals();
        return new THREE.Mesh(g, materiau);
    }

    const matOpaque = new THREE.MeshLambertMaterial({ vertexColors: true, side: THREE.DoubleSide });
    const groupe = new THREE.Group();
    const opaque = construire(data.opaque, matOpaque);
    const verre = construire(data.verre, new THREE.MeshLambertMaterial({
        vertexColors: true, side: THREE.DoubleSide, transparent: true, opacity: 0.35, depthWrite: false }));
    if (opaque) groupe.add(opaque);
    if (verre) groupe.add(verre);
    scene.add(groupe);

    // ── Collisions : tous les triangles dans une structure rapide (BVH) ──
    hud.textContent = 'Construction des collisions…';
    await new Promise(r => setTimeout(r, 50));   // laisse le texte s'afficher
    const nbOpaque = data.opaque.p.length;
    const positions = new Float32Array(nbOpaque + data.verre.p.length);
    positions.set(data.opaque.p, 0);
    positions.set(data.verre.p, nbOpaque);
    const geoCollision = new THREE.BufferGeometry();
    geoCollision.setAttribute('position', new THREE.BufferAttribute(positions, 3));
    geoCollision.boundsTree = new MeshBVH(geoCollision);
    const collisionneur = new THREE.Mesh(geoCollision, new THREE.MeshBasicMaterial({ side: THREE.DoubleSide }));

    // ── Les portes : chaque panneau pivote autour de sa charnière ──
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
        const gltf = await new GLTFLoader().loadAsync(FICHIER_PERSO + '?v=' + version);
        const modele = gltf.scene;
        modele.scale.setScalar(HAUTEUR / HAUTEUR_MODELE);
        modele.traverse(o => {
            if (o.isMesh || o.isSkinnedMesh) {
                o.frustumCulled = false;
                const ancien = o.material;
                o.material = new THREE.MeshLambertMaterial({ map: ancien.map ?? null, color: 0xffffff });
            }
        });
        // Pas de déplacement « dans l'animation » : c'est le jeu qui déplace le personnage
        for (const clip of gltf.animations) {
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
        for (const clip of gltf.animations) actions[clip.name] = mixer.clipAction(clip);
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
    let mode = 'orbite';
    let dernierPointSur = new THREE.Vector3();
    const touches = new Set();

    const rayonSouris = new THREE.Raycaster();
    rayonSouris.firstHitOnly = true;
    const rayonCamera = new THREE.Raycaster();
    rayonCamera.firstHitOnly = true;

    const s = data.stats;
    hud.textContent = `${s.elements} éléments · ${s.triangles} triangles · ${portes.length} portes` +
        (s.tronque ? ' · MODÈLE TRONQUÉ (utilise une boîte de section)' : '');
    aide.textContent = AIDE_ORBITE;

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
        mode = 'perso';
        controles.enabled = false;
        const p = renderer.domElement.requestPointerLock();
        if (p && p.catch) p.catch(() => {});
        aide.textContent = AIDE_PERSO;
    }

    function passerEnOrbite() {
        if (mode === 'orbite') return;
        mode = 'orbite';
        controles.enabled = true;
        viseur.style.display = 'none';
        controles.target.set(pos.x, pos.y + 1, pos.z);
        controles.update();
        document.exitPointerLock();
        aide.textContent = AIDE_ORBITE;
    }

    // ── Action : coup de bras + ouvrir/fermer la porte visée ──
    function agir() {
        if (mode !== 'perso' || mort || relever > 0) return;
        coup = 1;
        tempsImmobile = 0;
        danse = false;
        geste('Punch_Combo_1', COUP_DEBUT, COUP_DUREE, COUP_VITESSE);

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

        if (porteVisee.cible === 0) {
            // ouvre en s'éloignant du joueur
            const d = new THREE.Vector3(porteVisee.axe.z, 0, -porteVisee.axe.x);
            const v = new THREE.Vector3(pos.x - porteVisee.hinge.x, 0, pos.z - porteVisee.hinge.z);
            porteVisee.cible = (v.dot(d) > 0 ? -1 : 1) * OUVERTURE_PORTE;
            geste('open_door', PORTE_DEBUT, PORTE_DUREE, PORTE_VITESSE);
        } else {
            porteVisee.cible = 0;
        }
    }

    // ── Entrées ──
    addEventListener('keydown', e => {
        if (e.code === 'Escape') {
            if (!document.pointerLockElement) window.chrome.webview.postMessage('fermer');
            return;
        }
        if (e.code === 'KeyO') { passerEnOrbite(); return; }
        if (e.code === 'KeyE') { if (!e.repeat) agir(); return; }
        if (e.code === 'KeyG') { if (!e.repeat && !mort) danse = !danse; return; }
        if (e.code === 'KeyK') { if (!e.repeat) basculerMort(); return; }
        if (e.code === 'Space' || e.code.startsWith('Arrow')) e.preventDefault();
        touches.add(e.code);
    });
    addEventListener('keyup', e => touches.delete(e.code));

    addEventListener('contextmenu', e => e.preventDefault());
    addEventListener('mousedown', e => {
        if (e.button === 2) agir();
    });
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
        if (bouge && !mort && relever <= 0) { souhait.normalize(); dirMouv.copy(souhait); }
        court = touches.has('ShiftLeft') || touches.has('ShiftRight');
        if (mort || relever > 0) { souhait.set(0, 0, 0); }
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

        pousser(geoCollision.boundsTree);
        // une porte fermée (ou qui se referme) bloque, une porte ouverte laisse passer
        for (const p of portes) {
            if (p.cible === 0 && p.boite.intersectsBox(zone)) pousser(p.geo.boundsTree);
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
        uneFois = null;
        jouer('Arise', { boucle: false, fondu: 0.1 });
        courant = 'Arise#';
    }

    function basculerMort() {
        if (mode !== 'perso' || relever > 0) return;
        if (!mort) {
            mort = true; danse = false; uneFois = null;
            jouer('Dead', { boucle: false, fondu: 0.15 });
        } else {
            seRelever();
        }
    }

    function majAnimation(dt) {
        if (relever > 0) { relever -= dt; if (relever > 0) return; }
        if (mort) return;                                    // « Dead » reste figé sur la dernière image
        if (uneFois) { uneFois.reste -= dt; if (uneFois.reste > 0) return; uneFois = null; }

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
        if (danse) { jouer('Hip_Hop_Dance_3'); return; }
        if (tempsImmobile > TEMPS_ENNUI) { jouer('idle_to_push_up', { boucle: false, fondu: 0.3 }); return; }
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
        const murs = rayonCamera.intersectObjects(objetsCamera);
        if (murs.length) dist = Math.max(0.4, murs[0].distance - 0.3);   // la caméra ne traverse pas les murs
        camera.position.copy(tete).addScaledVector(versCamera, dist);
        camera.lookAt(tete);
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
            const bloque = mort || relever > 0;
            const saute = touches.has('Space') && !bloque;
            if (saute && surLeSol && !etatSaut && mixer) {
                etatSaut = true; danse = false; tempsImmobile = 0; uneFois = null;
                jouer('Regular_Jump', { boucle: false, fondu: 0.08, vitesse: SAUT_VITESSE, debut: SAUT_DEBUT });
                courant = 'Regular_Jump#';
            }
            for (let i = 0; i < PAS_PHYSIQUE; i++) etapePhysique(dt / PAS_PHYSIQUE, saute);
            animerPerso(dt);
            majCamera();
        } else {
            controles.update();
        }
        ciel.position.copy(camera.position);
        renderer.render(scene, camera);
    });
}

demarrer().catch(erreur);