// Open bank vault; each coin stack is one part of the money, its height follows the amount.
// data: [{ value, color }]
import { BoxGeometry, Color, CylinderGeometry, DoubleSide, Group, InstancedMesh, LatheGeometry, Mesh, MeshStandardMaterial, Object3D, SphereGeometry, TorusGeometry, Vector2 } from 'three';
import { mergeGeometries } from 'three/examples/jsm/utils/BufferGeometryUtils.js';
import { RoundedBoxGeometry } from 'three/examples/jsm/geometries/RoundedBoxGeometry.js';
import { clamp, noise, normalsOf, paint, rnd } from './stage.js';

const R = 0.86; const T = 0.17; const MOST = 21; const SLOTS = 6;

/** Struck coin face: rim, beads and a raised dong sign. */
function coinFace() {
  const S = 256; const h = new Float32Array(S * S); const t = paint(S, S, (g) => {
    g.fillStyle = '#000'; g.fillRect(0, 0, S, S); g.translate(S / 2, S / 2); g.fillStyle = g.strokeStyle = '#fff'; g.lineWidth = 11; g.beginPath(); g.arc(0, 0, 116, 0, 7); g.stroke();
    for (let i = 0; i < 48; i++) { g.beginPath(); g.arc(Math.cos(i * 0.1309) * 99, Math.sin(i * 0.1309) * 99, 3.2, 0, 7); g.fill(); }
    g.font = '700 140px "Be Vietnam Pro", Arial'; g.textAlign = 'center'; g.textBaseline = 'middle'; g.fillText('₫', 0, 4);
  });
  const px = t.image.getContext('2d').getImageData(0, 0, S, S).data; const grain = noise(S, 32, 3);
  for (let y = 0; y < S; y++) for (let x = 0; x < S; x++) { let v = 0; for (let k = -1; k <= 1; k++) for (let j = -1; j <= 1; j++) v += px[(clamp(y + k, 0, S - 1) * S + clamp(x + j, 0, S - 1)) * 4]; h[y * S + x] = v / 2295 + grain[y * S + x] * 0.12; }
  t.dispose(); return normalsOf(h, S, 1.7);
}

export function build({ scene, lamp, redraw }) {
  const brushed = paint(512, 512, (g, w, h) => { g.fillStyle = '#c9d2d6'; g.fillRect(0, 0, w, h); for (let i = 0; i < 2600; i++) { const v = 150 + rnd() * 105; g.fillStyle = `rgba(${v},${v + 3},${v + 6},.22)`; g.fillRect(rnd() * w - 60, rnd() * h, 60 + rnd() * 260, 1); } });
  const steel = new MeshStandardMaterial({ color: '#dbe6e6', map: brushed, metalness: 0.92, roughness: 0.3 });
  const dark = new MeshStandardMaterial({ color: '#23413a', metalness: 0.6, roughness: 0.45, side: DoubleSide });
  const brass = new MeshStandardMaterial({ color: '#e7b04a', metalness: 1, roughness: 0.22 });
  const solid = (geo, mat, parent) => { const m = new Mesh(geo, mat); m.castShadow = m.receiveShadow = true; parent.add(m); return m; };

  // frame: turned steel ring with a dark room behind it
  const vault = new Group(); vault.position.set(0.5, 3.15, -5.4); scene.add(vault);
  const lathe = (pts) => new LatheGeometry(pts.map((p) => new Vector2(...p)), 96).rotateX(Math.PI / 2);
  solid(lathe([[2.75, -1.6], [2.75, 0.25], [2.95, 0.5], [3.35, 0.5], [3.42, 0.4], [3.42, 0.2], [3.75, 0.2], [3.85, 0.1], [3.85, -0.9], [3.5, -1.6]]), steel, vault);
  solid(new CylinderGeometry(2.76, 2.76, 3.4, 64, 1, true).rotateX(Math.PI / 2).translate(0, 0, -1.9), dark, vault); solid(new CylinderGeometry(2.76, 2.76, 0.1, 64).rotateX(Math.PI / 2).translate(0, 0, -3.6), dark, vault);
  const rivets = []; for (let i = 0; i < 24; i++) rivets.push(new SphereGeometry(0.085, 14, 8).translate(Math.cos(i * 0.2618) * 3.6, Math.sin(i * 0.2618) * 3.6, 0.2)); solid(mergeGeometries(rivets), brass, vault);
  solid(new RoundedBoxGeometry(5.6, 0.7, 2.6, 3, 0.1).translate(0, -3.45, -0.5), steel, vault);
  // gold bars inside
  const bar = new RoundedBoxGeometry(1.02, 0.3, 0.46, 2, 0.05); const bars = []; for (let k = 0; k < 6; k++) for (let i = 0; i < 4 - (k >> 1); i++) bars.push([(i - (3 - (k >> 1)) / 2) * 1.1, -2.05 + k * 0.31, -1.1 - (k % 2) * 0.12]);
  const gold = new InstancedMesh(bar, brass, bars.length); const o = new Object3D(); bars.forEach((b, i) => { o.position.set(...b); o.updateMatrix(); gold.setMatrixAt(i, o.matrix); }); vault.add(gold);
  lamp(0, 1.3, -1, 5.5, '#ffb84a', vault);

  // door, swung open on the right
  const hinge = new Group(); hinge.position.set(3.55, 0, 0.35); vault.add(hinge); const door = new Group(); door.position.set(-3.1, 0, 0.45); hinge.add(door);
  solid(lathe([[0, -0.55], [2.45, -0.55], [2.5, -0.5], [2.5, -0.1], [2.72, -0.1], [2.85, 0], [2.85, 0.42], [2.75, 0.52], [2.2, 0.52], [2.1, 0.44], [1.3, 0.44], [1.2, 0.56], [0, 0.56]]), steel, door);
  const pins = []; for (let i = 0; i < 12; i++) { const a = i * 0.5236; pins.push(new CylinderGeometry(0.13, 0.13, 0.7, 18).rotateZ(Math.PI / 2).translate(2.6, 0, -0.32).rotateZ(a)); } solid(mergeGeometries(pins), brass, door);
  const wheel = new Group(); wheel.position.z = 0.95; door.add(wheel); const spokes = [new TorusGeometry(0.95, 0.085, 14, 60), new CylinderGeometry(0.24, 0.3, 0.6, 28).rotateX(Math.PI / 2)];
  for (let i = 0; i < 5; i++) spokes.push(new CylinderGeometry(0.055, 0.055, 1.25, 12).translate(0, 0.62, 0).rotateZ(i * 1.2566), new SphereGeometry(0.13, 16, 12).translate(0, 1.25, 0).rotateZ(i * 1.2566)); solid(mergeGeometries(spokes.map((g) => (g.index ? g.toNonIndexed() : g))), brass, wheel);
  for (const y of [-1.5, 1.5]) solid(new CylinderGeometry(0.2, 0.2, 0.9, 20).translate(0, y, 0.1), brass, hinge);

  // coins
  const face = coinFace(); const reeds = normalsOf(Float32Array.from({ length: 4096 }, (_, i) => Math.abs(((i % 64) / 8) % 1 - 0.5) * 2), 64, 1.6, { repeat: [14, 1] });
  const coinGeo = new CylinderGeometry(R, R, T * 0.94, 56); const skin = { metalness: 0.95, roughness: 0.24 };
  const mats = (color) => [new MeshStandardMaterial({ ...skin, color, normalMap: reeds }), new MeshStandardMaterial({ ...skin, color, normalMap: face }), new MeshStandardMaterial({ ...skin, color })];
  const stacks = Array.from({ length: SLOTS }, (_, i) => {
    const g = new Group(); g.userData.i = i; const set = mats('#ffffff'); const m = new InstancedMesh(coinGeo, set, MOST); m.castShadow = m.receiveShadow = true; m.count = 0; m.frustumCulled = false; g.add(m);
    const base = new Mesh(new CylinderGeometry(R + 0.16, R + 0.22, 0.14, 56).translate(0, 0.07, 0), new MeshStandardMaterial({ roughness: 0.35, metalness: 0.1 })); base.castShadow = base.receiveShadow = true; g.add(base);
    const jig = Array.from({ length: MOST }, () => [(rnd() - 0.5) * 0.07, (rnd() - 0.5) * 0.07, rnd() * 6]);
    scene.add(g); return { g, m, set, base, jig, want: 0, grown: 0, out: 0 };
  });
  const drop = new Mesh(coinGeo, mats('#ffc64d')); drop.castShadow = true; scene.add(drop);
  let used = 0;
  const lay = (s) => { // full coins plus the one that is still landing
    const n = Math.ceil(s.grown); for (let k = 0; k < n; k++) { const up = k === n - 1 ? (n - s.grown) * 1.6 : 0; o.position.set(s.jig[k][0], 0.14 + T * (k + 0.5) + up + k * s.out * 0.055, s.jig[k][1]); o.rotation.set(0, s.jig[k][2] + s.out * k * 0.12, 0); o.updateMatrix(); s.m.setMatrixAt(k, o.matrix); }
    s.m.count = n; s.m.instanceMatrix.needsUpdate = true; s.m.boundingSphere = null;
  };

  return {
    eye: [0.6, 4.7, 17.5], look: [0.6, 2.75, -1], fov: 27, aspect: 1.5, sway: 2.2, hot: stacks.map((s) => s.g),
    setData(parts = []) {
      const list = (parts || []).slice(0, SLOTS); used = list.length; const max = Math.max(1, ...list.map((p) => p.value));
      stacks.forEach((s, i) => {
        s.g.visible = i < used; s.want = i < used ? clamp(Math.round((Math.max(0, list[i].value) / max) * MOST), 1, MOST) : 0; if (i >= used) return;
        const a = (i - (used - 1) / 2) * 2.25; s.g.position.set(a, 0, 1.5 - Math.abs(a) * 0.12); const c = new Color(list[i].color); for (const m of s.set) m.color.copy(c).lerp(new Color('#fff3d0'), 0.12); s.base.material.color.copy(c).multiplyScalar(0.75);
      });
    },
    update(t, dt, { open, mouse }) {
      const e = (r) => 1 - Math.pow(1 - r, dt); hinge.rotation.y = 1.02 + Math.sin(t * 0.4) * 0.05 + mouse.x * 0.1; wheel.rotation.z = t * 0.35 + mouse.x * 1.5;
      stacks.forEach((s, i) => {
        if (i >= used) return; const was = s.grown; const far = s.out; const wait = clamp(t * 14 - i * 5, 0, 99);
        s.grown += clamp(Math.min(s.want, wait) - s.grown, -0.6 * dt, 0.32 * dt); s.out += ((open === i ? 1 : 0) - s.out) * e(0.14);
        if (Math.abs(s.grown - was) > 1e-4 || Math.abs(s.out - far) > 5e-4) lay(s);
      });
      // one gold coin keeps arriving, on the stacks in turn
      const beat = t / 2.6; const s = stacks[Math.floor(beat) % Math.max(1, used)]; const k = beat % 1; drop.visible = used > 0 && t > 4 && k < 0.8;
      if (drop.visible) { const f = k / 0.8; const top = 0.14 + T * (s.grown + 0.5) + s.grown * s.out * 0.055; drop.scale.setScalar(clamp(f * 6, 0.01, 1)); drop.position.set(s.g.position.x, top + (1 - f * f) * Math.max(0.6, 6.1 - top), s.g.position.z); drop.rotation.set((1 - f) * 9, f * 3, 0); }
      redraw();
    },
  };
}
