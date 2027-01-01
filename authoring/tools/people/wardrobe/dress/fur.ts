// Fur and plaited hair, as solid locks in their own colours. All in rest-pose metres.
import { type Frame, type V, Near, Sheet, add, at, clamp, cloth, cross, dice, dot, ease, frame, joint, len, mix, mul, reach, sub, unit, wear } from "./shapes";
import { BufferAttribute, Color, MeshStandardMaterial } from "three";
import { strapped } from "./armour";
import { horn, through } from "./adorn";
import { tops } from "./hood";
const TAU = 2 * Math.PI,
  skinOf = (ctx: any) => ctx.meshes["body.skin"],
  worn = (ctx: any) => [skinOf(ctx), ...tops(ctx), ...Object.values(ctx.meshes).filter((m: any) => /cuirass|cloak/.test(m.name))] as any[];
/** Locks laid one by one, each vertex with its own light. */
class Locks {
  s = new Sheet();
  rgb: number[] = [];
  out: number[] = [];
  /** where the tufts begin that move as their roots do */
  rooted: number[] = [];
  /** Colours what was added since, and gives the way it faces. */
  paint(tint: (i: number) => number[], out: V) {
    const n = this.s.p.length / 3;
    for (let i = this.rgb.length / 3; i < n; i++) {
      this.rgb.push(...tint(i).map(c => clamp(c)));
      this.out.push(...out);
    }
  }
  /** one tongue of fur from `p` along `way`, standing off along `out` */
  tuft(p: V, way: V, out: V, long: number, broad: number, rise: number, dark: Color, fair: Color, light: number) {
    const side = unit(cross(out, way)),
      from = this.s.p.length / 3,
      wide = [0.6, 1, 0.66, 0.05];
    this.s.panel(
      2,
      3,
      [0, 0, 1, 1],
      (u, v) => {
        const k = Math.round(v * 3),
          x = u * 2 - 1,
          c = add(add(p, way, long * v), out, rise * Math.sin(1.9 * v) + (x ? 0 : 0.34 * broad * wide[k]));
        return add(c, side, x * broad * wide[k] * 0.5);
      },
      false,
      null,
      () => out,
    );
    this.paint(i => {
      const k = i - from,
        v = Math.floor(k / 3) / 3,
        q = light * mix(0.5, 1.18, ease(0, 0.8, v)) * [0.78, 1.12, 0.96][k % 3];
      return [dark.r, dark.g, dark.b].map((c, d) => mix(c, [fair.r, fair.g, fair.b][d], ease(0.15, 1, v)) * q);
    }, out);
  }
  wear(ctx: any, name: string, on: any[]) {
    const m = wear(ctx, name, this.s, on),
      N = m.geometry.attributes.normal;
    m.geometry.setAttribute("color", new BufferAttribute(Float32Array.from(this.rgb), 3));
    for (const q of ["skinIndex", "skinWeight"]) {
      const { array, itemSize } = m.geometry.attributes[q];
      for (const i of this.rooted) for (let v = 0; v < 12; v++) array.copyWithin((i + v) * itemSize, (i + 1) * itemSize, (i + 2) * itemSize);
    }
    // fur takes the light as the mass it is, hardly as single locks
    for (let i = 0; i < N.count; i++)
      N.setXYZ(i, ...unit(add(mul([N.getX(i), N.getY(i), N.getZ(i)], 0.45), this.out.slice(3 * i, 3 * i + 3) as V)));
    m.material = new MeshStandardMaterial({ vertexColors: true, roughness: 0.9, side: 2 });
    m.material.name = name;
  }
}
/** A fringe of fur round a limb: `r` is how far out it grows, `way` up or down the limb. */
export function fringe(l: Locks, f: Frame, r: (t: number) => number, s: number, way: number, o: any, seed: number) {
  const q = dice(seed),
    n = o.count ?? 30,
    dark = new Color(o.dark),
    fair = new Color(o.color);
  for (let row = 0; row < 2; row++)
    for (let i = 0; i < n; i++) {
      const t = ((i + 0.5 * row + 0.5 * q()) / n) * TAU,
        out = unit(sub(at(f, t, 1, 0), f.c));
      l.rooted.push(l.s.p.length / 3);
      l.tuft(
        at(f, t, r(t) + 0.001, s - way * 0.006 * row),
        unit(add(add(mul(f.a, way), out, 0.35 + 0.5 * q()), cross(f.a, out), q() - 0.5)),
        out,
        (o.long ?? 0.026) * mix(0.75, 1.2, q()),
        0.011 * mix(0.8, 1.25, q()),
        0.004,
        dark,
        fair,
        mix(0.75, 1.15, q()),
      );
    }
}
export const locks = () => new Locks();
/** A hide over the shoulders. `deep` says how far it reaches from the neck, as [degrees from the front towards their left, metres],
 * and `end` the colour its fur turns to down there. */
export function pelt(ctx: any, o: any) {
  const l = new Locks(),
    q = dice((ctx.seed ?? 1) + 90),
    neck = joint(ctx, "neck_01"),
    on = worn(ctx),
    deep = [...o.deep].sort((a: number[], b: number[]) => a[0] - b[0]),
    far = (turn: number) => {
      const deg = (turn + 360) % 360,
        n = deep.length,
        k = deep.findIndex((d: number[]) => d[0] > deg),
        b = deep[k < 0 ? 0 : k],
        a = deep[(k < 0 ? n : k) - 1] ?? deep[n - 1],
        gap = (b[0] - a[0] + 360) % 360 || 360;
      return mix(a[1], b[1], ease(0, 1, ((deg - a[0] + 360) % 360) / gap));
    },
    long = o.long ?? 0.09,
    apart = o.apart ?? 0.0145,
    roots: V[] = [],
    grid = new Map<string, V[]>(),
    key = (p: V, d = [0, 0, 0]) => p.map((c, k) => Math.floor(c / apart) + d[k]).join(),
    free = (p: V) => {
      for (const x of [-1, 0, 1]) for (const y of [-1, 0, 1]) for (const z of [-1, 0, 1]) if (grid.get(key(p, [x, y, z]))?.some(r => len(sub(r, p)) < apart)) return false;
      return true;
    },
    dark = new Color(o.dark),
    fair = new Color(o.color),
    end = new Color(o.end ?? o.color),
    outer = on.map(m => new Near(cloth(m).p));
  for (const m of on) {
    const { p, t } = cloth(m),
      N = m.geometry.attributes.normal.array;
    for (let i = 0; i < t.length; i += 3) {
      const P = [0, 1, 2].map(k => [0, 1, 2].map(d => p[t[i + k] * 3 + d]) as V),
        area = len(cross(sub(P[1], P[0]), sub(P[2], P[0]))) / 2;
      for (let k = (area / apart ** 2) * 6 + q(); k >= 1; k--) {
        const a = Math.sqrt(q()),
          b = q(),
          w = [1 - a, a * (1 - b), a * b],
          c = P.reduce((s, x, e) => add(s, x, w[e]), [0, 0, 0] as V),
          n = unit([0, 1, 2].map(d => [0, 1, 2].reduce((s, e) => s + N[t[i + e] * 3 + d] * w[e], 0)) as V),
          x = c[0],
          z = c[2] - neck[2],
          d = Math.hypot(Math.max(0, Math.hypot(x, z) - 0.065), Math.max(0, neck[1] + 0.03 - c[1])),
          most = far((Math.atan2(x, z) * 180) / Math.PI);
        // none grows on the neck itself
        if (c[1] > neck[1] + 0.045 || Math.hypot(x, z) < 0.095 || most < 0.06 || d > most * mix(0.9, 1.06, q())) continue;
        // something else lies over it here
        const above = add(c, n, 0.014);
        if (outer.some((g, e) => { const v = g.find(above, 1); return on[e] !== m && v >= 0 && len(sub([0, 1, 2].map(h => g.p[v * 3 + h]) as V, above)) < 0.008; })) continue;
        if (!free(c)) continue;
        (grid.get(key(c)) ?? grid.set(key(c), []).get(key(c))!).push(c);
        roots.push(c);
        const fall = add([0, -1, 0], unit([x, 0, z]), 0.75),
          way = unit(add(add(fall, n, -dot(fall, n)), cross(n, unit(fall)), 0.9 * (q() - 0.5))),
          low = ease(0.35, 1, d / most);
        l.tuft(add(c, n, 0.004), way, n, long * mix(0.45, 1, ease(0, 0.06, d)) * mix(0.7, 1.25, q()), (o.broad ?? 0.015) * mix(0.75, 1.25, q()), (o.rise ?? 0.024) * mix(0.4, 1.3, q()), dark, fair.clone().lerp(end, low), mix(0.55, 1.2, q()) * mix(1, 0.85, low));
      }
    }
  }
  console.log("  pelt of", roots.length, "locks");
  l.wear(ctx, "hair.pelt", on);
}
/** A head shaved at the sides: rows plaited back over the crown, gathered into a braid down the back, and thin braids over the
 * shoulders in front. `high` is how thick it lies on the crown, and `tail` and `front` are how far those hang below the base of the neck. */
export function crest(ctx: any, o: any) {
  const l = new Locks(),
    head = joint(ctx, "head"),
    neck = joint(ctx, "neck_01"),
    tint = new Color(ctx.params["style.hairColor"]),
    lift = Math.max(0, 0.016 - tint.g),
    rgb = (k: number) => [tint.r, tint.g, tint.b].map(c => (c * 1.3 + lift) * k),
    c: V = [0, head[1] + 0.085, head[2] + 0.02],
    f = frame(c, [1, 0, 0], [0, 0, 1]),
    wide = o.wide ?? 0.042,
    out = reach([cloth(skinOf(ctx))], f, -0.07, 0.07, 0.2, 20, 96),
    // from the hairline over the crown to the nape
    from = o.from ?? -0.85,
    to = -3.75,
    /** half its width, from the hairline to the nape */
    edge = (v: number) => wide * (0.72 + 0.34 * ease(0, 0.3, v) - 0.12 * ease(0.62, 1, v)),
    swell = (v: number, x: number) => (o.high ?? 0) * Math.sqrt(Math.max(0, 1 - (x / edge(v)) ** 2)) * (0.12 + 0.88 * ease(0, 0.22, v)) * ease(1, 0.5, v),
    lies = (v: number, x: number, up: number): V => at(f, mix(from, to, v), out(mix(from, to, v), x) + up + swell(v, x), x),
    /** two strands laid over one another along a way */
    plait = (way: (v: number) => V, face: (v: number) => V, r: (v: number) => number) => {
      // as many turns as the way is long, evenly along it
      const gone = [0];
      for (let i = 1; i <= 200; i++) gone.push(gone[i - 1] + len(sub(way(i / 200), way((i - 1) / 200))));
      const n = Math.round(gone[200] / (1.2 * r(0.3))),
        even = (q: number) => {
          const i = clamp(gone.findIndex(g => g >= q * gone[200]), 1, 200);
          return (i - 1 + (q * gone[200] - gone[i - 1]) / (gone[i] - gone[i - 1] || 1)) / 200;
        };
      for (let i = 0; i < n; i++)
        for (const e of [-1, 1]) {
          const v = even(clamp((i + (e > 0 ? 0.5 : 0)) / n)),
            w = r(v),
            a = unit(sub(way(v + 0.01), way(v - 0.01))),
            o = face(v),
            side = unit(cross(a, o)),
            lie = unit(add(a, side, -e * 0.75)),
            k = add(way(v), side, e * 0.42 * w),
            at0 = l.s.p.length / 3,
            h = 1.35 * w;
          l.s.lathe(frame(add(k, lie, -h), lie, o), 6, [[0, 0.1 * w, 0.1 * w], [0.6 * h, 0.66 * w, 0.66 * w], [1.3 * h, 0.7 * w, 0.66 * w], [2 * h, 0.1 * w, 0.1 * w]], [0, 0, 1, 1]);
          l.paint(j => {
            const up = Math.cos(((((j - at0) % 7) / 6) * TAU));
            return rgb([0.4, 1.5, 1.1, 0.45][Math.floor((j - at0) / 7)] * mix(0.55, 1.25, ease(-1, 1, up)));
          }, o);
        }
    },
    bead = (p: V, a: V, r: number) => {
      const at0 = l.s.p.length / 3;
      l.s.lathe(frame(add(p, a, -0.009), a), 8, [[0, r, r], [0.001, 1.25 * r, 1.25 * r], [0.017, 1.25 * r, 1.25 * r], [0.018, r, r]], [0, 0, 1, 1]);
      const gold = new Color(o.bead ?? "#b98a3a");
      l.paint(j => [gold.r, gold.g, gold.b].map(c => c * mix(0.5, 1.5, 0.5 + 0.5 * Math.cos((((j - at0) % 9) / 8) * TAU))), a);
    },
    brush = (p: V, a: V, face: V, r: number, long: number) => {
      const q = dice(5);
      for (let i = 0; i < 9; i++) {
        const t = (i / 9) * TAU,
          d = add(mul(face, Math.cos(t)), cross(a, face), Math.sin(t));
        l.tuft(add(p, d, 0.5 * r), unit(add(a, d, 0.12)), d, long * mix(0.7, 1.1, q()), 1.3 * r, 0.3 * r, new Color().setRGB(...(rgb(0.9) as V)), new Color().setRGB(...(rgb(1.2) as V)), 1);
      }
    },
    // the outermost of what is worn at a place on their front or back
    cloths = worn(ctx).map(m => cloth(m).p),
    stands = (x: number, y: number, way: 1 | -1) => {
      let z = -9;
      for (const p of cloths) for (let i = 0; i < p.length; i += 3) if (Math.hypot(p[i] - x, p[i + 1] - y) < 0.016 && p[i + 2] * way > z) z = p[i + 2] * way;
      return z * way;
    },
    above = (x: number, z: number) => {
      let y = -9;
      for (const p of cloths) for (let i = 0; i < p.length; i += 3) if (Math.hypot(p[i] - x, p[i + 2] - z) < 0.016 && p[i + 1] < head[1]) y = Math.max(y, p[i + 1]);
      return y;
    };
  // the cap the rows are plaited from
  const first = l.s.p.length / 3;
  l.s.panel(14, 36, [0, 0, 1, 1], (u, v) => lies(mix(0.075 * (u * 2 - 1) ** 2, 1, v), (u * 2 - 1) * edge(v), 0.0015 + 0.005 * Math.sqrt(Math.max(0, 1 - (u * 2 - 1) ** 2)) * ease(0, 0.06, v)), false, null, p => sub(p, c));
  l.paint(i => {
    const u = ((i - first) % 15) / 14;
    return rgb(0.5 + 0.25 * ((i - first) % 2) - 0.2 * Math.abs(u * 2 - 1));
  }, [0, 1, 0]);
  const rows = o.rows ?? 5,
    r = (0.94 * wide) / rows,
    end = lies(0.93, 0, 0.006);
  for (let k = 0; k < rows; k++) {
    const x = (k / (rows - 1)) * 2 - 1,
      way = (v: number) => {
        const s = mix(0.075 * x * x, 0.95, v);
        return lies(s, x * edge(s) * 0.86 * mix(1, 0.45, ease(0.7, 0.95, s)), 0.0035);
      };
    plait(way, v => unit(sub(way(v), c)), v => r * (0.72 + 0.28 * ease(0, 0.25, v)));
  }
  const hung = (x: number, y: number, way: 1 | -1, r: number): V => [x, y, stands(x, y, way) + way * (r + 0.003)];
  if (o.tail) {
    const w = o.thick ?? 0.017,
      lean = o.lean ?? 0,
      down = Array.from({ length: 5 }, (_, i) => hung(lean * ((i + 1) / 5), mix(neck[1] - 0.02, neck[1] - o.tail, i / 4), -1, w + (o.off ?? 0)));
    const way = through([end, [lean * 0.12, neck[1] + 0.03, Math.min(end[2] - 0.006, neck[2] - 0.075)], ...down]);
    plait(way, v => (v < 0.15 ? [0, 0.3, -1] : [0, 0, -1]) as V, v => w * (0.85 + 0.25 * Math.sin(Math.PI * clamp(v * 1.1)) - 0.3 * ease(0.7, 1, v)));
    bead(way(0.995), unit(sub(way(0.99), way(0.95))), w * 0.62);
    brush(way(1), unit(sub(way(1), way(0.95))), [0, 0, -1], w * 0.62, 0.07);
  }
  for (const [side, hangs] of o.front ?? []) {
    const w = 0.0078,
      x = side * (o.out ?? 0.088),
      root: V = lies(0.62, side * edge(0.62) * 0.8, 0.003),
      top = above(x, neck[2] + 0.02),
      off = o.off ?? 0,
      // down the back of the head, clear of the ear, and forward over the shoulder
      way = through([
        root,
        hung(side * 0.05, head[1] + 0.07, -1, w),
        hung(side * 0.056, head[1] + 0.015, -1, w),
        [side * 0.07, mix(head[1], top, 0.55), neck[2] - 0.035],
        [x, top + w + 0.004 + off, neck[2] + 0.025],
        ...Array.from({ length: 4 }, (_, i) => hung(x * mix(1, 0.94, i / 3), mix(Math.min(top, neck[1]) - 0.035, neck[1] - hangs, i / 3), 1, w + off * (1 - i / 3))),
      ]),
      face = (v: number): V => unit(v < 0.35 ? [side * 0.5, 0.1, -1] : v < 0.55 ? [side, 0.4, 0] : [side * 0.2, 0.25, 1]);
    plait(way, face, v => w * (1 - 0.22 * ease(0.8, 1, v)));
    bead(way(0.985), unit(sub(way(0.98), way(0.94))), w * 0.85);
    brush(way(1), unit(sub(way(1), way(0.95))), [0, 0, 1], w * 0.8, 0.045);
  }
  l.wear(ctx, "hair.crest", [skinOf(ctx)]);
  strapped(ctx, "hair.crest", p => {
    const up = ease(neck[1] - 0.05, neck[1] + 0.05, p[1]),
      top = ease(neck[1] + 0.04, head[1] + 0.02, p[1]);
    return [
      ["head", up * top],
      ["neck_01", up * (1 - top)],
      ["spine_04", 1 - up],
    ];
  });
}
/** Two tusks that stand up out of the lower lip and over the upper one. */
export function tusks(ctx: any, o: any) {
  const s = new Sheet(),
    skin = cloth(skinOf(ctx)).p,
    wide = o.x ?? 0.0165,
    tall = o.long ?? 0.02,
    thick = o.thick ?? 0.0046;
  let teeth: ArrayLike<number> = [];
  ctx.skin.traverse((m: any) => {
    if (/^teeth/.test(m.name)) teeth = cloth(m).p;
  });
  const ys = Array.from(teeth).filter((_, i) => i % 3 === 1),
    lo = ys.reduce((a, b) => Math.min(a, b), 9),
    hi = ys.reduce((a, b) => Math.max(a, b), -9),
    mouth = mix(lo, hi, 0.54),
    face = (d: number, y: number) => {
      let z = -9;
      for (let i = 0; i < skin.length; i += 3) if (Math.hypot(skin[i] - d, skin[i + 1] - y) < 0.0045) z = Math.max(z, skin[i + 2]);
      return z;
    };
  // `inner` is how large the lesser pair between them is
  for (const [e, x, long, r, box] of [-1, 1].flatMap(e => [[e, wide, tall, thick, 0], ...(o.inner ? [[e, 0.52 * wide, o.inner * tall, 0.72 * thick, 0.25]] : [])])) {
    const z = Math.max(face(e * x, mouth), face(e * x, mouth - 0.005)),
      over = face(e * (x + 0.003), mouth + 0.6 * long),
      way = through([
        [e * x * 0.95, mouth - 0.007, z - 0.007],
        [e * x, mouth - 0.001, z + 0.0005],
        [e * (x + 0.0025), mouth + 0.45 * long, Math.max(z, over) + 0.004],
        [e * (x + 0.0045), mouth + long, Math.max(z - 0.002, over) + 0.0045],
      ]);
    horn(s, way, v => r * Math.pow(Math.max(0.02, 1 - v), 0.62), [(e > 0 ? 0.02 : 0.52) + box, 0.02, 0.21, 0.96], 14, "head");
  }
  wear(ctx, "garment.strap.tusks", s, [skinOf(ctx)], o.color);
}
