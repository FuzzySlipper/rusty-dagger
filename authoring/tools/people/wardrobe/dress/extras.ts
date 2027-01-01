// A cloak down the back, and the small things laid on finished clothes: bodice laces, a brooch, a pendant.
import { type V, Sheet, at, cloth, dice, ease, frame, joint, mix, reach, sub, upright, wear } from "./shapes";
import { tops } from "./hood";
import { trunk } from "./pieces";
const TAU = 2 * Math.PI;
/** How far forward the clothes stand at a place on the front of the figure. */
function front(ctx: any) {
  const list = Object.values(ctx.meshes)
    .filter((m: any) => /^garment\.(shirt|tunic|top|robe|collar\.)|^body\.skin/.test(m.name))
    .map((m: any) => cloth(m).p);
  return (x: number, y: number, r = 0.014) => {
    let z = -9;
    for (const p of list)
      for (let i = 0; i < p.length; i += 3)
        if (Math.abs(p[i] - x) < r && Math.abs(p[i + 1] - y) < r) z = Math.max(z, p[i + 2]);
    return z;
  };
}
/** A cloak hung from the shoulders. It falls straight from whatever stands out furthest, and leaves the arms free. `deep` is how
 * heavily it folds, and `off` how much further out it hangs. */
export function cloak(ctx: any, o: any) {
  const { axis } = ctx.cut,
    neck = joint(ctx, "neck_01"),
    hip = joint(ctx, "thigh_l"),
    f = upright(axis),
    y1 = neck[1] - 0.05 + (o.rise ?? 0),
    y0 = joint(ctx, "foot_l")[1] + (o.drop ?? 0.16),
    rows = 48,
    on = Object.values(ctx.meshes)
      .filter((m: any) => /^body\.skin|^garment\.(?!boots)/.test(m.name))
      .map(m => trunk(ctx, m)),
    out = reach(on.map(cloth), f, y0, y1, 0.5, rows, 96),
    r = dice((ctx.seed ?? 1) + 40),
    w = [r() * 6, r() * 6, r() * 6],
    deep = o.deep ?? 1,
    far: number[][] = [];
  for (let j = 0; j <= rows; j++)
    far.push(
      Array.from({ length: 97 }, (_, b) =>
        Math.max(out((b / 96) * TAU, mix(y1, y0, j / rows)), j ? far[j - 1][b] - 0.0015 : 0),
      ),
    );
  const s = new Sheet(),
    P = (u: number, v: number, inn = 0): V => {
      const open = mix(o.open ?? 1.72, (o.open ?? 1.72) + (o.narrow ?? 0.25), v),
        t = mix(open, TAU - open, u),
        x = (t / TAU) * 96,
        b = Math.floor(x),
        q = v * rows,
        j = Math.min(rows - 1, Math.floor(q)),
        g = (k: number) => mix(far[k][b], far[k][b + 1], x - b),
        fold = Math.sin(9 * t + w[0] + v) * 0.6 + Math.sin(15 * t + w[1] - v) * 0.4;
      return at(
        f,
        t,
        mix(g(j), g(j + 1), q - j) + 0.008 + (o.off ?? 0) * v ** 0.5 + 0.022 * v + deep * (0.003 + 0.019 * v) * (fold + 0.7) - inn,
        mix(y1, y0, v) + 0.012 * v * Math.sin(3 * t + w[2]),
      );
    };
  const away = (k: number) => (p: V) => [p[0] * k, 0, (p[2] - axis[2]) * k] as V;
  s.panel(110, rows, [0.01, 0.01, 0.98, 0.6], (u, v) => P(u, v), false, null, away(1));
  s.panel(110, rows, [0.01, 0.63, 0.98, 0.35], (u, v) => P(u, v, 0.004 + 0.011 * ease(0, 0.06, Math.min(u, 1 - u, 1 - v))), false, null, away(-1));
  wear(ctx, "garment.collar.cloak", s, Object.values(ctx.meshes).filter((m: any) => /^body\.skin$|^garment\.[a-z]*skirt$/.test(m.name)) as any[], o.color);
  // It swings with the back and a little with both legs, never with one alone.
  const g = ctx.meshes["garment.collar.cloak"].geometry,
    names = ctx.skin.skeleton.bones.map((b: any) => b.name),
    id = ["spine_04", "spine_02", "pelvis", "thigh_l", "thigh_r"].map(b => {
      const i = names.indexOf(b);
      if (i < 0) throw Error("no bone " + b);
      return i;
    }),
    A = g.attributes,
    k = A.skinIndex.itemSize,
    chest = joint(ctx, "spine_04")[1],
    waist = joint(ctx, "spine_02")[1];
  for (let i = 0; i < A.position.count; i++) {
    const y = A.position.getY(i),
      a = ease(waist, chest, y),
      b = ease(hip[1], waist, y),
      legs = 0.62 * ease(hip[1], y0 + 0.2, y),
      l = ease(-0.2, 0.2, A.position.getX(i)),
      v: [number, number][] = [
        [id[0], a],
        [id[1], (1 - a) * b],
        [id[2], (1 - b) * (1 - legs)],
        [id[3], (1 - b) * legs * l],
        [id[4], (1 - b) * legs * (1 - l)],
      ];
    v.sort((p, q) => q[1] - p[1]);
    const sum = v.slice(0, k).reduce((p, q) => p + q[1], 0);
    for (let c = 0; c < k; c++) {
      A.skinIndex.array[i * k + c] = v[c]?.[0] ?? 0;
      A.skinWeight.array[i * k + c] = (v[c]?.[1] ?? 0) / sum;
    }
  }
}
/** Laces crossed down the front of a bodice, tied at the top. */
export function stays(ctx: any, o: any) {
  const s = new Sheet(),
    z = front(ctx),
    lo = ctx.cut.y0 + ctx.cut.half + 0.018,
    hi = joint(ctx, "upperarm_l")[1] - (o.top ?? 0.1),
    n = o.count ?? 6,
    half = o.wide ?? 0.03;
  let c = 0;
  const line = (a: [number, number], b: [number, number], r = 0.0021) =>
    s.tube(
      Array.from({ length: 7 }, (_, i): V => {
        const x = mix(a[0], b[0], i / 6),
          y = mix(a[1], b[1], i / 6);
        return [x, y, z(x, y) + 0.0032 + (c % 2 ? 0.0016 : 0) * Math.sin((Math.PI * i) / 6)];
      }),
      r,
      5,
      [0.02 + (c % 8) * 0.12, 0.02 + (Math.floor(c++ / 8) % 5) * 0.19, 0.11, 0.17],
    );
  const y = (i: number) => mix(lo, hi, i / (n - 1)),
    x = (i: number) => half * mix(0.7, 1.15, i / (n - 1));
  for (let i = 0; i + 1 < n; i++) {
    line([-x(i), y(i)], [x(i + 1), y(i + 1)]);
    line([x(i), y(i)], [-x(i + 1), y(i + 1)]);
  }
  line([-x(n - 1), hi], [x(n - 1), hi]);
  for (const d of [-1, 1]) {
    line([d * 0.004, hi], [d * 0.03, hi + 0.012]);
    line([d * 0.03, hi + 0.012], [d * 0.034, hi - 0.012]);
    line([d * 0.004, hi], [d * 0.018, hi - 0.055]);
  }
  wear(ctx, "garment.strap.stays", s, tops(ctx), o.color);
}
/** A round clasp pinned to whatever lies outermost at that place, given in metres from the base of the neck; `x` is
 * how far towards their left, and a `pair` has one on either side. */
export function brooch(ctx: any, o: any) {
  const s = new Sheet(),
    n = joint(ctx, "neck_01"),
    y = n[1] + (o.y ?? -0.07),
    z = front(ctx),
    e = 0.02,
    r = o.size ?? 0.021;
  for (const x of o.pair ? [-o.x, o.x] : [o.x ?? 0]) {
    const here = z(x, y, 0.02),
      out: V = [(z(x - e, y, 0.02) - z(x + e, y, 0.02)) / (2 * e), (z(x, y - e, 0.02) - z(x, y + e, 0.02)) / (2 * e), 1];
    s.lathe(
      frame([x, y, here + 0.001], out, [0, 1, 0]),
      18,
      [
        [-0.003, r, r],
        [0.003, r, r],
        [0.0055, r * 0.86, r * 0.86],
        [0.0035, r * 0.7, r * 0.7],
        [0.0065, r * 0.42, r * 0.42],
        [0.0085, r * 0.05, r * 0.05],
      ],
      [0.02, 0.02, 0.96, 0.96],
    );
  }
  const on = Object.values(ctx.meshes).filter((m: any) =>
    /^garment\.(collar\.(mantle|hood)|tunic|shirt)$/.test(m.name),
  );
  wear(ctx, "garment.strap.brooch", s, on as any[], o.color);
}
/** Two long eyeteeth that come out from under the upper lip and lie over the lower one. */
export function fangs(ctx: any, o: any) {
  const s = new Sheet(),
    skin = cloth(ctx.meshes["body.skin"]).p,
    x = o.x ?? 0.0125,
    long = o.long ?? 0.011;
  let teeth: ArrayLike<number> = [],
    lo = 9,
    hi = -9;
  ctx.skin.traverse((m: any) => {
    if (/^teeth/.test(m.name)) teeth = cloth(m).p;
  });
  for (let i = 1; i < teeth.length; i += 3) {
    lo = Math.min(lo, teeth[i]);
    hi = Math.max(hi, teeth[i]);
  }
  // the lips meet a little above the middle of both rows and the gums
  const mouth = mix(lo, hi, 0.54),
    face = (d: number, y: number) => {
      let z = -9;
      for (let i = 0; i < skin.length; i += 3)
        if (Math.hypot(skin[i] - d, skin[i + 1] - y) < 0.004) z = Math.max(z, skin[i + 2]);
      return z;
    };
  for (const d of [-x, x]) {
    const root: V = [d, mouth + 0.0025, face(d, mouth + 0.004) - 0.003],
      tip: V = [d * 0.97, mouth - long + 0.0025, face(d, mouth - long + 0.0025) + 0.0008],
      way = sub(tip, root),
      L = Math.hypot(...way);
    s.lathe(
      frame(root, way, [0, 0, 1]),
      8,
      [
        [0, 0.0018, 0.0016],
        [0.35 * L, 0.0017, 0.0015],
        [0.7 * L, 0.001, 0.001],
        [L, 0.0002, 0.0002],
      ],
      [d > 0 ? 0.02 : 0.52, 0.02, 0.46, 0.96],
      "head",
    );
  }
  wear(ctx, "garment.strap.fangs", s, [ctx.meshes["body.skin"]], o.color);
}
/** A looped cross on a cord round the neck. */
export function pendant(ctx: any, o: any) {
  const s = new Sheet(),
    n = joint(ctx, "neck_01"),
    z = front(ctx),
    y = n[1] - (o.drop ?? 0.2),
    on = (x: number, h: number, up = 0.004): V => [x, h, z(x, h) + up],
    bar = (path: V[], r: number, box: number[], closed = false) => s.tube(path, r, 6, box, null, closed);
  for (const d of [-1, 1])
    bar(
      Array.from({ length: 9 }, (_, i) => on(d * mix(0.004, 0.055, i / 8), mix(y + 0.022, n[1] - 0.075, i / 8))),
      0.0016,
      [0.02, d > 0 ? 0.02 : 0.2, 0.9, 0.15],
    );
  const face = z(0, y - 0.02) + 0.006;
  bar(
    [
      [0, y, face],
      [0, y - 0.05, face],
    ],
    0.0042,
    [0.02, 0.4, 0.4, 0.15],
  );
  bar(
    [
      [-0.017, y - 0.012, face],
      [0.017, y - 0.012, face],
    ],
    0.0038,
    [0.5, 0.4, 0.4, 0.15],
  );
  bar(
    Array.from({ length: 17 }, (_, i): V => {
      const a = (i / 16) * TAU;
      return [0.0085 * Math.sin(a), y + 0.011 + 0.0115 * Math.cos(a), face];
    }),
    0.0032,
    [0.02, 0.6, 0.9, 0.2],
    true,
  );
  wear(ctx, "garment.strap.pendant", s, tops(ctx), o.color);
}
