// What a fighter's armour is set off with: crests and spikes, plates hung over the hips, and the hair that falls from under
// a helm. All in rest-pose metres.
import { type Frame, type V, Sheet, add, at, clamp, cloth, cross, dice, ease, frame, joint, mix, mul, reach, sub, unit, upright, wear } from "./shapes";
import { BufferAttribute, BufferGeometry, Color, MeshStandardMaterial, SkinnedMesh } from "three";
import { plate, strapped } from "./armour";
import { carried, lowers, trunk } from "./pieces";
import { tops } from "./hood";
const TAU = 2 * Math.PI;
/** A smooth way through points. */
export const through = (q: V[]) => (v: number): V => {
  const x = clamp(v) * (q.length - 1),
    i = Math.min(q.length - 2, Math.floor(x)),
    t = x - i,
    [a, b, c, d] = [-1, 0, 1, 2].map(k => q[clamp(i + k, 0, q.length - 1)]);
  return [0, 1, 2].map(
    k => 0.5 * (2 * b[k] + (c[k] - a[k]) * t + (2 * a[k] - 5 * b[k] + 4 * c[k] - d[k]) * t * t + (3 * b[k] - a[k] - 3 * c[k] + d[k]) * t ** 3),
  ) as V;
};
/** Something round that tapers along a way. */
export function horn(s: Sheet, way: (v: number) => V, r: (v: number) => number, box: number[], rows = 26, bone: string | null = null) {
  s.panel(
    12,
    rows,
    box,
    (u, v) => {
      const a = unit(sub(way(v + 0.02), way(v - 0.02))),
        x = unit(cross([0, 0, 1], a)),
        y = cross(a, x),
        q = u * TAU;
      return add(add(way(v), x, Math.cos(q) * r(v)), y, Math.sin(q) * r(v));
    },
    false,
    bone,
    (p, _, v) => sub(p, way(v)),
  );
}
/** Steel spikes standing on a plate, each from a small boss, `stout` times as thick as a nail-like one. */
export function spikes(s: Sheet, places: [V, V][], long: number, stout = 1) {
  places.forEach(([p, out], i) =>
    s.lathe(
      frame(p, out, [0, 0.2, 1]),
      9,
      [
        [-0.004, 0.017, 0.017],
        [0.003, 0.016, 0.016],
        [0.006, 0.0125, 0.0125],
        [long * 0.5, 0.0068, 0.0068],
        [long, 0.0003, 0.0003],
      ].map(([y, a, b]) => [y, a * stout, b * stout] as V),
      [0.02 + 0.03 * (i % 30), 0.66, 0.026, 0.3],
    ),
  );
}
const CRESTS: Record<string, V[]> = {
  // up and over from the temples and down, with the tips turned out, as a ram's
  ram: [[-0.016, 0.012, 0], [0.022, 0.034, 0], [0.058, 0.034, 0.004], [0.083, 0.008, 0.01], [0.092, -0.026, 0.014], [0.108, -0.04, 0.016], [0.128, -0.026, 0.016]],
  // straight out, then up, with the tips drawn in, as a bull's
  bull: [[-0.016, 0, 0], [0.036, -0.004, 0.002], [0.082, 0.006, 0.008], [0.112, 0.036, 0.014], [0.114, 0.074, 0.018], [0.096, 0.1, 0.018]],
  // up in a narrow crescent
  crescent: [[-0.014, -0.004, 0], [0.022, 0.012, 0], [0.04, 0.044, 0.004], [0.037, 0.082, 0.008], [0.018, 0.118, 0.01]],
};
/** Horns or wings at the temples of a helm. `side` gives a place on the helm, and the way out of it, for one side of the head. */
export function crests(ctx: any, o: any, side: (e: number) => V) {
  const s = new Sheet();
  for (const e of [-1, 1]) {
    const root = side(e),
      to = ([x, y, z]: V): V => [root[0] + e * x, root[1] + y, root[2] + z],
      k = e > 0 ? 0.5 : 0;
    if (o.kind === "wings") {
      // Long feathers behind, shorter ones laid over their roots.
      for (const [row, n, tall] of [
        [0, 7, 0.19],
        [1, 6, 0.11],
        [2, 4, 0.055],
      ])
        for (let i = 0; i < n; i++) {
          const q = i / (n - 1),
            long = tall * mix(1, 0.52, q),
            lean = mix(0.02, 1.02, q),
            // they fan out to the side as well as back, to show from in front
            back = (v: number) => long * v * Math.sin(lean) * (0.72 + 0.28 * v),
            way = through(
              [0, 0.35, 0.7, 1].map(v =>
                to([0.006 + 0.003 * row + 0.02 * Math.sin(v * 1.9) * (long / 0.19) + 0.6 * back(v), 0.004 + long * v * Math.cos(lean), -0.012 * q - 0.8 * back(v)]),
              ),
            ),
            path = Array.from({ length: 9 }, (_, j) => way(j / 8));
          s.strip(
            path,
            path.map(() => [e * 0.8, 0.12, 0.6] as V),
            v => mix(0.021, 0.027, v) * Math.sqrt(Math.max(0.03, 1 - clamp((v - 0.62) / 0.38) ** 2)),
            0.0028,
            [0.01 + k + 0.066 * i, 0.01 + 0.32 * row, 0.06, 0.3],
          );
        }
      s.lathe(frame(to([-0.004, 0, 0]), [e, 0, 0]), 14, [[0, 0.024, 0.024], [0.008, 0.023, 0.023], [0.014, 0.014, 0.014], [0.017, 0.0006, 0.0006]], [0.01 + k, 0.97, 0.4, 0.02]);
    } else {
      const points = CRESTS[o.kind],
        size = o.size ?? 1;
      if (!points) throw Error("no crest " + o.kind);
      horn(s, through(points.map(p => to(mul(p, size)))), v => size * mix(o.kind === "crescent" ? 0.0175 : 0.025, 0.0012, Math.pow(clamp(v), 1.35)) * (1 + 0.07 * Math.sin(v * 74) * (1 - v)), [0.01 + k, 0.01, 0.48, 0.96], 60);
    }
  }
  wear(ctx, "garment.plate.crest", s, [ctx.meshes["body.skin"]], o.color);
  strapped(ctx, "garment.plate.crest", () => [["head", 1]]);
}
/** Plates hung from the belt over each hip, and a pointed one in front if asked. */
export function tassets(ctx: any, o: any) {
  const { axis, y0, half } = ctx.cut,
    f = upright(axis),
    drop = o.drop ?? 0.2,
    on = [...tops(ctx), ...lowers(ctx), ...["tails", "peplum"].map(k => ctx.meshes["garment.collar." + k]).filter(Boolean)],
    rows = 24,
    out = reach(on.map(m => trunk(ctx, m)).map(cloth), f, y0 - drop - 0.04, y0, 0.4, rows, 72),
    hang = (t: number, y: number) => {
      // straight down from what stands out furthest above
      let r = 0;
      for (let h = y0 - half; h >= y - 1e-6; h -= 0.02) r = Math.max(r, out(t, h) - 0.1 * (h - y));
      return Math.max(r, out(t, y));
    };
  for (const [name, mid, wide, deep] of [
    ["l", o.turn ?? 1.05, o.wide ?? 0.62, drop],
    ["r", -(o.turn ?? 1.05), o.wide ?? 0.62, drop],
    ...(o.front ? [["front", 0, 0.24, drop * 0.72]] : []),
  ] as [string, number, number, number][]) {
    const s = new Sheet(),
      r = (t: number, y: number) =>
        Math.max(hang(t, y), hang(t - 0.1, y), hang(t + 0.1, y)) + 0.008 + 0.006 * Math.exp(-Math.abs(t - mid) / 0.08);
    plate(s, {
      f,
      from: mid - wide,
      to: mid + wide,
      // its sides are cut away to a blunt point
      lo: t => y0 - deep + 0.38 * deep * Math.pow(Math.abs(t - mid) / wide, 2.2),
      hi: () => y0 - half * 0.3,
      r,
      rim: 0.0045,
      columns: 26,
      rows: 14,
      box: [0.01, 0.01, 0.98, 0.94],
    });
    wear(ctx, "garment.plate.tasset." + name, s, on, o.color);
    carried(ctx, "garment.plate.tasset." + name, at(f, mid, r(mid, y0 - deep * 0.45), y0 - deep * 0.45));
  }
}
/** Long hair that falls from under a helm down the back: a mass with locks laid over it, lit from above in its own colour. */
export function mane(ctx: any, o: any) {
  const head = joint(ctx, "head"),
    neck = joint(ctx, "neck_01"),
    C: V = [0, 0, mix(head[2], neck[2], 0.5) + 0.004],
    f = upright(C),
    long = o.long ?? 0.26,
    y1 = head[1] + 0.02,
    y0 = neck[1] - long,
    rows = 22,
    on = Object.values(ctx.meshes).filter((m: any) => /^body\.skin$|^garment\.(tunic|shirt|top|robe|plate\.cuirass|collar\.(mantle|cloak))$/.test(m.name)),
    out = reach(on.map(m => trunk(ctx, m)).map(cloth), f, y0 - 0.02, y1, 0.3, 30, 72),
    r = dice((ctx.seed ?? 1) + 70),
    w = [r() * 6, r() * 6, r() * 6],
    wide = o.wide ?? 1.25,
    far = (t: number, v: number) => {
      const y = mix(y1, y0, v);
      let m = 0.072;
      for (let h = y1; h >= y - 1e-6; h -= 0.02) m = Math.max(m, out(t, h) - 0.16 * (h - y));
      return m;
    },
    table = Array.from({ length: rows + 1 }, (_, j) => Array.from({ length: 41 }, (_, i) => far(Math.PI + mix(-wide, wide, i / 40), j / rows))),
    lies = (u: number, v: number) => {
      const x = clamp(u) * 40,
        y = clamp(v) * rows,
        i = Math.min(39, Math.floor(x)),
        j = Math.min(rows - 1, Math.floor(y));
      return mix(mix(table[j][i], table[j][i + 1], x - i), mix(table[j + 1][i], table[j + 1][i + 1], x - i), y - j);
    },
    wave = (u: number, v: number) => Math.sin(5 * v + 7 * u + w[0]) * 0.6 + Math.sin(9 * v - 12 * u + w[1]) * 0.4,
    // it narrows and runs to points
    place = (u: number, v: number, lift: number): V => {
      const k = u * 2 - 1,
        t = Math.PI + k * wide * mix(1, 0.72, ease(0.3, 1, v)) + 0.11 * wave(u, v) * v;
      return at(f, t, lies((t - Math.PI) / (2 * wide) + 0.5, v) + 0.004 + lift + 0.016 * Math.sin(Math.PI * clamp(v * 0.9)) * (1 - k * k), mix(y1, y0, v));
    };
  const pos: number[] = [],
    uv: number[] = [],
    tone: number[] = [],
    index: number[] = [],
    put = (p: V, u: number, v: number, light: number) => {
      pos.push(...p);
      uv.push(u, v);
      tone.push(light);
    },
    // dark under the helm, a sheen over the crown of the fall, dim at the tips
    shade = (u: number, v: number) => mix(0.5, 1, ease(0.02, 0.2, v)) + 1.3 * Math.exp(-(((v - 0.34 - 0.05 * wave(u, 0)) / 0.1) ** 2)) - 0.25 * ease(0.6, 1, v);
  const n = 40;
  for (let j = 0; j <= rows; j++)
    for (let i = 0; i <= n; i++) {
      const u = i / n,
        tip = 1 - 0.16 * Math.abs(Math.sin(i * 1.7 + w[2])) - 0.3 * Math.abs(u * 2 - 1) ** 3;
      put(place(u, (j / rows) * tip, -0.002 + 0.003 * (i % 2)), u, j / rows, 0.55 * shade(u, j / rows) * (i % 2 ? 1.15 : 0.8));
      if (i < n && j < rows) {
        const a = j * (n + 1) + i;
        index.push(a, a + 1, a + n + 1, a + 1, a + n + 2, a + n + 1);
      }
    }
  const locks = o.locks ?? 84,
    steps = 9;
  for (let l = 0; l < locks; l++) {
    const u = (l + r()) / locks,
      from = 0.02 + 0.3 * r() * r(),
      // short hair ends as raggedly, in metres, as long hair does
      to = 1.03 - Math.min(0.55, (0.09 * r()) / (y1 - y0)) * 1.1 - 0.26 * Math.abs(u * 2 - 1) ** 3,
      broad = mix(0.006, 0.013, r()),
      lift = mix(0.002, 0.008, r()),
      light = mix(0.75, 1.3, r()),
      side = 0.02 * (r() - 0.5),
      k = pos.length / 3;
    for (let i = 0; i <= steps; i++) {
      const q = i / steps,
        v = mix(from, to, q),
        c = place(u + side * Math.sin(q * 4), v, lift * Math.sin(Math.PI * Math.min(0.9, q + 0.15))),
        ahead = sub(place(u + side * Math.sin(q * 4) + 0.01, v, lift), c),
        b = broad * (q < 0.15 ? 0.5 + 3.3 * q : Math.sqrt(1 - ((q - 0.15) / 0.86) ** 2.4)) * 0.5;
      for (const e of [-1, 1]) put(add(c, unit(ahead), e * b), 0.5 + 0.4 * e, q, light * shade(u, v) * (e < 0 ? 0.84 : 1.08));
      if (i < steps) {
        const a = k + i * 2;
        index.push(a, a + 1, a + 2, a + 1, a + 3, a + 2);
      }
    }
  }
  const g = new BufferGeometry(),
    tint = new Color(ctx.params["style.hairColor"]),
    lift = Math.max(0, 0.03 - tint.g),
    bones = ctx.skin.skeleton.bones.map((b: any) => b.name),
    ids = ["head", "neck_01", "spine_04"].map(b => bones.indexOf(b)),
    k = ctx.skin.geometry.attributes.skinIndex.itemSize,
    which: number[] = [],
    share: number[] = [];
  for (let i = 0; i < pos.length; i += 3) {
    const y = pos[i + 1],
      up = ease(neck[1] - 0.06, neck[1] + 0.05, y),
      top = ease(neck[1] + 0.03, head[1], y),
      l = [up * top, up * (1 - top), 1 - up];
    for (let c = 0; c < k; c++) {
      which.push(ids[c] ?? 0);
      share.push(l[c] ?? 0);
    }
  }
  const f32 = (a: number[], size: number) => new BufferAttribute(Float32Array.from(a), size);
  g.setAttribute("position", f32(pos, 3));
  g.setAttribute("uv", f32(uv, 2));
  g.setAttribute("color", f32(tone.flatMap(v => [tint.r, tint.g, tint.b].map(c => Math.min(1, (c * 1.3 + lift) * v))), 3));
  g.setAttribute("skinIndex", new BufferAttribute(Uint16Array.from(which), k));
  g.setAttribute("skinWeight", f32(share, k));
  g.setIndex(index);
  g.computeVertexNormals();
  const N = g.attributes.normal;
  // it faces away from the head, whichever way a lock is wound
  for (let i = 0; i < N.count; i++) {
    const d: V = [pos[i * 3], 0, pos[i * 3 + 2] - C[2]],
      a: V = [N.getX(i), N.getY(i), N.getZ(i)];
    if (a[0] * d[0] + a[2] * d[2] < 0) N.setXYZ(i, ...mul(a, -1));
  }
  const m = new SkinnedMesh(g, new MeshStandardMaterial({ vertexColors: true, roughness: 0.9, side: 2 }));
  m.name = m.material.name = "hair.mane";
  ctx.meshes[m.name] = m;
}
