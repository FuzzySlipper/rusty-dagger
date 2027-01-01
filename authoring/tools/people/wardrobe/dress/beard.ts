// A beard grown from the skin, after Rusty Wandering's whiskers.js: a brushed foundation that follows the jaw, with tapered
// locks combed over it. Places are thousandths of the face tile every MetaHuman head shares, across from the centre line and
// down from the crown; lengths are metres.
import { BufferAttribute, BufferGeometry, Color, MeshStandardMaterial, SkinnedMesh, Vector3 } from "three";
import { clamp, dice, ease, mix } from "./shapes";
type Line = [number, number][];
const along = (l: Line, x: number) => {
  for (let i = 1; i < l.length; i++) {
    const [a, from] = l[i - 1],
      [b, to] = l[i];
    if (x <= b) return from + (to - from) * clamp((x - a) / (b - a));
  }
  return l[l.length - 1][1];
};
/** The upper edge runs from the lower lip by the cheeks to the temple, the lower one under the jaw back to the ear. */
const CHEEK: Line = [
    [0, 638],
    [16, 640],
    [36, 654],
    [51, 655],
    [72, 641],
    [90, 609],
    [100, 577],
    [119, 576],
    [148, 580],
    [193, 566],
    [228, 531],
    [252, 483],
    [269, 421],
    [279, 374],
    [295, 358],
    [306, 385],
    [314, 458],
  ],
  JAW: Line = [
    [0, 742],
    [68, 745],
    [154, 737],
    [210, 720],
    [254, 693],
    [288, 662],
    [309, 620],
    [314, 530],
  ];
/** Finds the skin, its normal and its bones at a place on the face tile. */
function face(skin: any) {
  const { position: P, normal: N, uv: U, skinIndex: J, skinWeight: W } = skin.geometry.attributes,
    I = skin.geometry.index.array,
    cell = (x: number) => Math.floor(x / 16),
    bins = new Map<number, number[]>(),
    at = (i: number) => [2000 * U.getX(i) - 500, 1000 * U.getY(i)];
  for (let i = 0; i < I.length; i += 3) {
    const v = [at(I[i]), at(I[i + 1]), at(I[i + 2])];
    if (Math.abs(v[0][0]) > 375 || v[0][1] < 300 || v[0][1] > 820) continue;
    const [x, y] = [0, 1].map(c => v.map(q => cell(q[c])));
    for (let r = Math.min(...y); r <= Math.max(...y); r++)
      for (let c = Math.min(...x); c <= Math.max(...x); c++) {
        const k = r * 100 + c;
        bins.has(k) ? bins.get(k)!.push(i) : bins.set(k, [i]);
      }
  }
  return (x: number, y: number) => {
    for (const i of bins.get(cell(y) * 100 + cell(x)) ?? []) {
      const [a, b, c] = [at(I[i]), at(I[i + 1]), at(I[i + 2])],
        det = (b[0] - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (b[1] - a[1]);
      if (Math.abs(det) < 1e-8) continue;
      const r = ((x - a[0]) * (c[1] - a[1]) - (y - a[1]) * (c[0] - a[0])) / det,
        s = ((y - a[1]) * (b[0] - a[0]) - (x - a[0]) * (b[1] - a[1])) / det;
      if (r < -1e-6 || s < -1e-6 || r + s > 1.000001) continue;
      const mixed = (A: any) =>
        new Vector3(
          ...([0, 1, 2].map(
            k =>
              A.getComponent(I[i], k) * (1 - r - s) + A.getComponent(I[i + 1], k) * r + A.getComponent(I[i + 2], k) * s,
          ) as [number, number, number]),
        );
      const near = I[i + (r > s ? (r > 1 - r - s ? 1 : 0) : s > 1 - r - s ? 2 : 0)],
        n = J.itemSize;
      return {
        p: mixed(P),
        n: mixed(N).normalize(),
        bones: J.array.slice(near * n, near * n + n),
        share: W.array.slice(near * n, near * n + n),
      };
    }
    // A wrong tile would silently put hair on the teeth or the body.
    throw Error("no skin for the beard at " + x + ", " + y);
  };
}
/** `long` is how full it grows below the chin, `grey` the share of silver locks, `wide` how far it grows along the jaw: all of
 * it is 314, a goatee about 90. */
export function beard(ctx: any, o: any) {
  const skin = ctx.meshes["body.skin"],
    at = face(skin),
    long = o.long ?? 0.5,
    END = o.wide ?? 314,
    /** a goatee is kept short, and stops under the chin */
    short = o.wide ? 0.55 : 1,
    rand = dice((ctx.seed ?? 1) + 90),
    phase = rand() * 6.28,
    wave = (x: number, y: number) =>
      Math.sin(x * 0.13 + y * 0.043 + phase) * 0.62 + Math.cos(x * 0.38 - y * 0.06) * 0.38,
    pos: number[] = [],
    nrm: number[] = [],
    uv: number[] = [],
    tone: number[] = [],
    bones: number[] = [],
    share: number[] = [],
    index: number[] = [];
  type Root = { p: Vector3; n: Vector3; y: number; lip: number; bones: ArrayLike<number>; share: ArrayLike<number> };
  /** The hairs of the upper lip hang from the crease under the nose to just above the red of the lip. */
  const moustache = (x: number, t: number): Root => {
    const a = Math.abs(x),
      edge = ease(55, 111, a),
      corner = ease(16, 95, a),
      cleft = 1 - ease(0, 17, a),
      lip = at(x, 575).p.y,
      hem = lip + 0.0041 + 0.0008 * cleft - 0.0055 * corner,
      deep = Math.min(0.014, (at(x, 525 + corner * 12).p.y - hem) * 0.89) * (1 - 0.54 * edge - 0.33 * cleft),
      height = hem + deep * (1 - t);
    let hi = 523,
      lo = 562;
    for (let i = 0; i < 6; i++) {
      const mid = (hi + lo) / 2;
      at(x, mid).p.y > height ? (hi = mid) : (lo = mid);
    }
    const y = (hi + lo) / 2,
      s = at(x, y),
      n = s.n.clone();
    n.y = 0.22 - 0.4 * t;
    const fan = 0.0053 * (1 - 0.55 * edge - 0.29 * cleft),
      out = Math.max(0, at(x, 554).p.z - s.p.z) * ease(0, 0.78, t) + 0.00075 + fan * Math.sin(t * 2.42),
      p = new Vector3(s.p.x + Math.sign(x) * 0.001 * (edge + t), height - 0.004 * edge * edge, s.p.z + out);
    return { ...s, p, n: n.normalize(), y, lip };
  };
  const jaw = (x: number, t: number): Root => {
    const a = Math.abs(x),
      top = along(CHEEK, a),
      low = along(JAW, a) - (o.wide ? 45 : 0),
      y = top + (low - top) * t + 2.9 * wave(x, top) * (1 - t) * ease(5, 32, low - top),
      rim = ease(0, 27, y - top) * ease(0, 32, low - y) * ease(END, END - 28, a),
      centre = 1 - ease(27, 204, a),
      down = ease(548, 700, y),
      s = at(x, y),
      n = s.n.clone();
    // Longer hair hangs, instead of turning in under the chin.
    n.y *= 0.72;
    n.normalize();
    const p = s.p
        .clone()
        .addScaledVector(n, 0.00025 + rim * (0.0016 + 0.014 * ease(388, 551, y) * (0.35 + 0.65 * down))),
      grown = long * rim * ease(582, 686, y) * (1 - ease(205, 302, a)),
      front = 1 - ease(35, 235, a),
      flow = wave(x, y * 0.33);
    p.x -= 0.002 * Math.sign(x) * rim * down + grown * 0.05 * p.x;
    p.y -= rim * (0.011 + 0.01 * centre) * down * down + grown * (0.028 + 0.012 * front + 0.004 * flow);
    p.z += grown * (0.006 + 0.01 * front + 0.003 * flow);
    n.y *= 1 - grown * 0.85;
    return { ...s, p, n: n.normalize(), y, lip: 0 };
  };
  const put = (r: Root, p: Vector3, n: Vector3, u: number, v: number, light: number) => {
    pos.push(p.x, p.y, p.z);
    nrm.push(n.x, n.y, n.z);
    uv.push(u, v);
    tone.push(light);
    bones.push(...Array.from(r.bones));
    share.push(...Array.from(r.share));
  };
  const quad = (a: number, b: number, c: number, d: number) => index.push(a, c, b, b, c, d);
  /** Lit from above: dark in under the chin and down the throat. */
  const shade = (r: Root) => mix(1.08, 0.58, ease(560, 735, r.y));
  /** Unbroken colour under the locks, so no skin shows between them from across a street. */
  const sheet = (from: number, to: number, on: (x: number, t: number) => Root, step: number, rows: number) => {
    const cols = Math.ceil((to - from) / step);
    for (let j = 0; j <= rows; j++)
      for (let i = 0; i <= cols; i++) {
        const x = from + ((to - from) * i) / cols,
          r = on(x, j / rows),
          k = pos.length / 3;
        put(r, r.p, r.n, i / cols, j / rows, (0.42 + 0.06 * wave(x, r.y)) * shade(r));
        if (i < cols && j < rows) quad(k, k + 1, k + cols + 1, k + cols + 2);
      }
  };
  const lock = (x: number, t: number, lip: boolean) => {
    const r = (lip ? moustache : jaw)(x, t),
      a = Math.abs(x),
      side = Math.sign(x),
      thin = rand() < 0.28,
      chin = 1 - ease(0, 140, a),
      low = ease(590, 710, r.y),
      flow = wave(x, r.y),
      wide = (lip ? 0.002 : 0.0029) * (thin ? 0.36 : 1) * (0.72 + rand() * 0.54),
      length =
        (lip ? 0.0038 + 0.005 * ease(0, 65, a) : short * (0.021 + (0.007 * chin + 0.014 * long) * low)) *
        (0.63 + 0.53 * rand()) *
        (0.88 + flow * 0.21),
      move = lip
        ? new Vector3(side * (0.74 + ease(0, 48, a) * 1.24), -1 + ease(56, 108, a) * 0.23, -0.2)
        : new Vector3(-side * 0.28 * (1 - chin) + 0.19 * flow, -1, 0.16 + 0.16 * flow - 0.11 * low * long);
    move.normalize();
    const across = r.n.clone().cross(move).normalize(),
      lift = 0.001 + rand() * (lip ? 0.00235 : 0.0038),
      light = (0.78 + rand() * 0.22 + 0.16 * flow) * (thin ? 1.25 : 1) * (rand() < (o.grey ?? 0) ? 1.6 : 1),
      k = pos.length / 3;
    for (const h of [0, 0.47, 1]) {
      const c = r.p
        .clone()
        .addScaledVector(r.n, -0.00025 + lift * Math.sin(h * 2.5) * (lip ? 1 : 1.4))
        .addScaledVector(move, h * length)
        .addScaledVector(across, 0.08 * flow * length * Math.sin(h * Math.PI));
      if (!lip && t < 0.13) c.addScaledVector(move, -(1 - h) * 0.004 * clamp((a - 96) / 28));
      if (lip && a < 15) c.x += side * 0.0014 * (1 - h) * (1 - a / 15);
      for (const e of [-1, 1]) {
        const p = c.clone().addScaledVector(across, e * wide * (h === 1 ? 0.08 : h === 0 ? 0.42 : 1));
        // The mouth keeps a clear edge; only at its corners may the tips hang lower.
        if (lip) p.y += ease(75, 48, a) * Math.max(0, r.lip + 0.001 - p.y);
        put(
          r,
          p,
          r.n
            .clone()
            .addScaledVector(across, e * 0.24)
            .normalize(),
          0.5 + e * 0.4,
          h,
          light * shade(r) * [0.45, 1, 0.8][Math.round(h * 2)],
        );
      }
    }
    quad(k, k + 1, k + 2, k + 3);
    quad(k + 2, k + 3, k + 4, k + 5);
  };
  for (const s of [-1, 1]) {
    sheet(s < 0 ? -END : 0, s < 0 ? 0 : END, jaw, 8, 15);
    for (let u = 2; u < END; u += 6) {
      const n = Math.ceil((along(JAW, u) - along(CHEEK, u)) / 13);
      for (let i = 0; i < n; i++) lock(s * (u + rand() * 4 - 2), (i + rand()) / n, false);
    }
    sheet(s < 0 ? -111 : 0, s < 0 ? 0 : 111, moustache, 5, 5);
    for (let u = 1; u < 111; u += 3.1)
      for (let i = 0; i < 3; i++) lock(s * (u + rand() * 2 - 1), (i + rand()) / 3, true);
  }
  const g = new BufferGeometry(),
    k = skin.geometry.attributes.skinIndex.itemSize,
    tint = new Color(ctx.params["style.hairColor"]),
    // black hair still catches a little light
    lift = Math.max(0, 0.02 - tint.g),
    f = (a: number[], n: number) => new BufferAttribute(Float32Array.from(a), n);
  g.setAttribute("position", f(pos, 3));
  g.setAttribute("normal", f(nrm, 3));
  g.setAttribute("uv", f(uv, 2));
  g.setAttribute(
    "color",
    f(
      tone.flatMap(v => [tint.r, tint.g, tint.b].map(c => Math.min(1, (c * 1.15 + lift) * v))),
      3,
    ),
  );
  g.setAttribute("skinIndex", new BufferAttribute(Uint16Array.from(bones), k));
  g.setAttribute("skinWeight", f(share, k));
  g.setIndex(index);
  const m = new SkinnedMesh(g, new MeshStandardMaterial({ vertexColors: true, roughness: 0.95, side: 2 }));
  m.name = "hair.beard";
  m.material.name = "hair.beard";
  ctx.meshes[m.name] = m;
}
