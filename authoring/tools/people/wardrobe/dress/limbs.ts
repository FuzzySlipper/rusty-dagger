// What is worn on the arms and legs: gloves, bracers, bindings and fur boot cuffs. All in rest-pose metres.
import {
  type Frame,
  type V,
  Sheet,
  add,
  at,
  clamp,
  cloth,
  dice,
  dot,
  ease,
  frame,
  joint,
  len,
  mix,
  reach,
  sub,
  wear,
  unit,
} from "./shapes";
import { armWeight, done, isTop } from "./cut";
import { spikes } from "./adorn";
import { plate } from "./armour";
import { fringe, locks } from "./fur";
import { buckle } from "./trims";
import { refineGarment } from "@src/nedo";
import { BufferAttribute, BufferGeometry, MeshStandardMaterial, SkinnedMesh } from "three";
const TAU = 2 * Math.PI,
  SIDES = ["l", "r"] as const,
  skinOf = (ctx: any) => ctx.meshes["body.skin"],
  boots = (ctx: any) => Object.keys(ctx.meshes).filter(k => /^garment\.boots/.test(k));
/** The part of a mesh on one side of the body. */
const half = (m: any, side: number) => {
  const { p, t } = cloth(m),
    q: number[] = [];
  for (let i = 0; i < t.length; i += 3) if (p[t[i] * 3] * side > 0.01) q.push(t[i], t[i + 1], t[i + 2]);
  return { p, t: q };
};
/** A sleeve of leather or cloth round a limb, following what is worn beneath it. `thick` is given by turn and share of its length. */
function cuff(
  s: Sheet,
  f: Frame,
  on: any[],
  from: number,
  to: number,
  far: number,
  box: number[],
  thick: (t: number, u: number) => number,
  rows = 22,
  /** how far short of `to` its edge is torn off */
  torn: (t: number) => number = () => 0,
) {
  const out = reach(on, f, from - 0.01, to + 0.01, far, 26, 48);
  s.panel(
    44,
    rows + 4,
    box,
    (u, v) => {
      // the first and last rows turn in under the edge
      const j = Math.round(v * (rows + 4)) - 2,
        k = clamp(j / rows),
        inn =
          j < 0 || j > rows
            ? Math.abs(j < 0 ? j : j - rows) === 2
              ? -0.004
              : thick(u * TAU, k) * 0.35
            : thick(u * TAU, k),
        l = mix(from, to - torn(u * TAU), k);
      return at(f, u * TAU, out(u * TAU, l) + inn, l);
    },
    false,
    null,
    p => {
      const d = sub(p, f.c);
      return add(d, f.a, -dot(d, f.a));
    },
  );
}
const forearm = (ctx: any, x: string) => {
  const a = joint(ctx, "lowerarm_" + x),
    b = joint(ctx, "hand_" + x);
  return { f: frame(a, sub(b, a)), L: len(sub(b, a)) };
};
const shin = (ctx: any, x: string) => {
  const a = joint(ctx, "calf_" + x),
    b = joint(ctx, "foot_" + x);
  return { f: frame(a, sub(b, a)), L: len(sub(b, a)) };
};
/** Bracers: a stiff plate or wound leather from below the elbow to the wrist, over any sleeve. `steel` straps a plate along the back of
 * leather ones, `fur` lines them, and there may be `only` one. */
export function bracers(ctx: any, o: any) {
  const s = new Sheet(),
    tops = Object.keys(ctx.meshes).filter(k => isTop(k)),
    on = [skinOf(ctx), ...[...tops, "garment.collar.sleevelets"].map(k => ctx.meshes[k]).filter(Boolean)],
    steel = new Sheet(),
    lining = locks();
  SIDES.forEach((x, i) => {
    if (o.only && o.only[0] !== x) return;
    const { f, L } = forearm(ctx, x),
      side = x === "l" ? 1 : -1;
    if (o.steel || o.fur) {
      const from = L * (o.from ?? 0.38),
        to = L * (o.to ?? 0.9),
        out = reach(on.map(m => half(m, side)), f, from - 0.02, to + 0.02, 0.1, 26, 48),
        // the back of the forearm looks away from the body
        back = Math.atan2(dot([side, 0.25, 0], f.v), dot([side, 0.25, 0], f.u));
      if (o.steel)
        plate(steel, {
          f,
          from: back - 1.05,
          to: back + 1.05,
          lo: t => from + 0.012 + 0.012 * ease(0.5, 1, Math.abs(t - back)),
          hi: t => to - 0.012 - 0.006 * ease(0.5, 1, Math.abs(t - back)),
          r: (t, s, v) => out(t, s) + 0.0095 + 0.004 * ease(0.3, 0, v) + 0.003 * Math.exp(-(((t - back) / 0.14) ** 2)),
          rim: 0.0035,
          columns: 20,
          rows: 12,
          box: [0.01 + 0.5 * i, 0.01, 0.48, 0.94],
        });
      // a row of them down the back of the arm
      if (o.spikes)
        spikes(
          steel,
          Array.from({ length: o.spikes }, (_, k): [V, V] => {
            const s = mix(from, to, (k + 1) / (o.spikes + 1));
            return [at(f, back, out(back, s) + 0.012, s), sub(at(f, back, 1, 0), f.c)];
          }),
          o.long ?? 0.034,
        );
      if (o.fur) for (const [s, way] of [[from + 0.008, -1], [to - 0.008, 1]]) fringe(lining, f, t => out(t, s), s, way, o.fur, 31 + i + way);
    }
    cuff(
      s,
      f,
      on.map(m => half(m, side)),
      L * (o.from ?? 0.38),
      L * (o.to ?? 0.9),
      0.1,
      [0.01 + 0.5 * i, 0.01, 0.48, 0.98],
      (t, u) =>
        o.wound
          ? 0.0035 + 0.0028 * Math.abs(Math.sin(Math.PI * (u * 7 + t / TAU)))
          : 0.004 + 0.0025 * (ease(0.1, 0.03, u) + ease(0.9, 0.97, u)) + 0.007 * ease(0.25, 0, u),
    );
  });
  wear(ctx, o.plate ? "garment.plate.bracers" : "garment.strap.bracers", s, on, o.color);
  if (o.steel) wear(ctx, "garment.plate.bracers", steel, on, o.steel);
  if (o.fur) lining.wear(ctx, "hair.lining", on);
}
/** Bindings crossed up the shin from the ankle. */
export function wraps(ctx: any, o: any) {
  const s = new Sheet(),
    on = [skinOf(ctx), ...boots(ctx).map(k => ctx.meshes[k])];
  SIDES.forEach((x, i) => {
    const { f, L } = shin(ctx, x),
      side = x === "l" ? 1 : -1;
    cuff(
      s,
      f,
      on.map(m => half(m, side)),
      L * (o.from ?? 0.35),
      L * 0.99,
      0.11,
      [0.01 + 0.5 * i, 0.01, 0.48, 0.98],
      (t, u) => {
        const a = Math.abs(Math.sin(Math.PI * (u * 4.5 + t / TAU))),
          b = Math.abs(Math.sin(Math.PI * (u * 4.5 - t / TAU)));
        return 0.002 + 0.0042 * Math.max(a, b) ** 3;
      },
      40,
    );
  });
  wear(ctx, "garment.strap.wraps", s, on, o.color);
}
/** Soft leather sunk into creases: deep ones round the ankle, slacker ones up the shaft, none on the foot. */
export function slouch(ctx: any, o: any) {
  const m = ctx.meshes["garment.boots"],
    top = bootTop(ctx),
    deep = o.deep ?? 0.009;
  m.geometry = refineGarment(m.geometry, 1);
  const P = m.geometry.attributes.position;
  for (const [i, x] of SIDES.entries()) {
    const { f, L } = shin(ctx, x),
      from = (f.c[1] - top) / -f.a[1];
    for (let v = 0; v < P.count; v++) {
      const p: V = [P.getX(v), P.getY(v), P.getZ(v)];
      if (p[0] > 0 !== (x === "l")) continue;
      const d = sub(p, f.c),
        l = dot(d, f.a),
        out = add(d, f.a, -l),
        t = Math.atan2(dot(out, f.v), dot(out, f.u)),
        k = l / L,
        // each crease runs aslant and dies away round the leg
        line = (pitch: number, lean: number, turn: number) => {
          const q = l / pitch + lean * Math.sin(t + turn + 2 * i);
          return (1 - Math.abs(Math.sin(Math.PI * q))) ** 1.6 * (0.55 + 0.45 * Math.sin(t * 2 + turn + Math.floor(q) * 2.4));
        },
        ankle = Math.exp(-(((k - 0.86) / 0.12) ** 2)),
        shaft = 0.55 * ease(from, from + 0.05, l) * ease(0.95, 0.75, k),
        h = deep * (ankle + shaft) * ease(1.02, 0.95, k) * (1 - 0.6 * line(0.041, 0.42, 0.6) - 0.5 * line(0.067, -0.5, 2.1));
      const q = add(p, unit(out), Math.max(0, h));
      P.setXYZ(v, q[0], q[1], q[2]);
    }
  }
  done(m);
}
/** How high the boots reach. */
export function bootTop(ctx: any) {
  let top = 0;
  for (const k of boots(ctx)) {
    const p = cloth(ctx.meshes[k]).p;
    for (let i = 1; i < p.length; i += 3) top = Math.max(top, p[i]);
  }
  return top;
}
/** The tops of tall boots folded down, wide at the lower edge, and hanging in `ragged` tongues or topped with `fur` if asked; on bare
 * legs, the same `at` metres up. */
export function cuffs(ctx: any, o: any) {
  const s = new Sheet(),
    on = [skinOf(ctx), ...boots(ctx).map(k => ctx.meshes[k])],
    top = o.at ?? bootTop(ctx),
    lining = locks();
  SIDES.forEach((x, i) => {
    const { f } = shin(ctx, x),
      l = (f.c[1] - top) / -f.a[1];
    if (o.fur) {
      const out = reach(on.map(m => half(m, x === "l" ? 1 : -1)), f, l - 0.03, l + 0.04, 0.12, 8, 48);
      for (const [d, way] of [[0.006, -1], [0.004, 1], [0.022, 1]]) fringe(lining, f, t => out(t, l + d) + 0.006, l + d, way, { count: 44, ...o.fur }, 51 + 3 * i + way + 100 * d);
    }
    cuff(
      s,
      f,
      on.map(m => half(m, x === "l" ? 1 : -1)),
      l - 0.004,
      l + (o.deep ?? 0.105),
      0.12,
      [0.01 + 0.5 * i, 0.01, 0.48, 0.98],
      (t, u) => 0.004 + (o.ragged ? 0.02 * u : 0.021 * ease(0, 0.9, u)) + 0.0025 * Math.sin(3 * t + 2 * i) * u + 0.004 * ease(0.15, 0, u),
      22,
      t => (o.ragged ?? 0) * (0.7 * Math.abs(Math.sin(2.5 * t + i)) ** 0.8 + 0.3 * Math.abs(Math.sin(6.5 * t + 1.3 + 2 * i))),
    );
  });
  wear(ctx, "garment.strap.cuffs", s, on, o.color);
  if (o.fur) lining.wear(ctx, "hair.cuffs", on);
}
/** A strap with a buckle round each ankle of a boot. */
export function ankles(ctx: any, o: any) {
  const s = new Sheet(),
    on = [skinOf(ctx), ...boots(ctx).map(k => ctx.meshes[k])];
  SIDES.forEach((x, i) => {
    const { f, L } = shin(ctx, x),
      side = x === "l" ? 1 : -1,
      own = on.map(m => half(m, side)),
      from = L - (o.up ?? 0.045),
      out = reach(own, f, from - 0.02, from + 0.045, 0.12, 10, 48),
      t = 0.55 * side,
      face = unit(sub(at(f, t, 1, 0), f.c));
    cuff(s, f, own, from, from + 0.026, 0.12, [0.01 + 0.5 * i, 0.01, 0.48, 0.5], () => 0.0055, 6);
    buckle(s, at(f, t, out(t, from + 0.013) + 0.005, from + 0.013), face, f.a, 0.03, 0.034, 0.0028, [0.01 + 0.5 * i, 0.6, 0.48, 0.2]);
  });
  wear(ctx, "garment.strap.ankles", s, on, o.color);
}
/** A thick roll of fur round the top of each boot. */
export function fur(ctx: any, o: any) {
  const s = new Sheet(),
    on = [skinOf(ctx), ...boots(ctx).map(k => ctx.meshes[k])],
    r = dice(17),
    n = 60,
    rough = Array.from({ length: (n + 1) * 32 }, () => r());
  SIDES.forEach((x, i) => {
    const { f } = shin(ctx, x),
      side = x === "l" ? 1 : -1,
      own = on.map(m => half(m, side)),
      top = (f.c[1] - bootTop(ctx)) / -f.a[1],
      from = top - 0.016,
      to = top + (o.deep ?? 0.085),
      out = reach(own, f, from - 0.01, to + 0.01, 0.12, 14, 48);
    s.panel(
      n,
      18,
      [0.01 + 0.5 * i, 0.01, 0.48, 0.98],
      (u, v) => {
        const t = u * TAU,
          l = mix(from, to, v),
          a = Math.round(u * n) % n,
          tuft = rough[a + (n + 1) * Math.round(v * 18)] - 0.5,
          fat = Math.pow(Math.max(0, Math.sin(Math.PI * clamp(v, 0.0, 1))), 0.5);
        return at(f, t, out(t, l) - 0.004 + (0.021 + 0.009 * tuft) * fat, l + 0.007 * tuft * fat);
      },
      false,
      null,
      p => {
        const d = sub(p, f.c);
        return add(d, f.a, -dot(d, f.a));
      },
    );
  });
  wear(ctx, "garment.collar.fur", s, on, o.color);
}
/** A skin-tight layer: the body's own surface where `along` lies between `from` and `to`, stood off by `lift`, so it bends as
 * the skin does. The skin further than `edge` inside it is left out. */
function shell(
  ctx: any,
  name: string,
  along: Float64Array,
  from: number,
  to: number,
  edge: number,
  lift: (along: number) => number,
  color: string,
) {
  const g = skinOf(ctx).geometry,
    A = g.attributes,
    I = g.index.array,
    k = A.skinIndex.itemSize,
    mine: number[] = [],
    left: number[] = [];
  for (let i = 0; i < I.length; i += 3) {
    const v = [I[i], I[i + 1], I[i + 2]];
    if (v.every(q => along[q] > from && along[q] < to)) mine.push(...v);
    if (!v.every(q => along[q] > from + edge && along[q] < to - edge)) left.push(...v);
  }
  const used = [...new Set(mine)],
    at = new Map(used.map((v, i) => [v, i])),
    pos = new Float32Array(used.length * 3),
    uv = new Float32Array(used.length * 2),
    lo = [9, 9],
    hi = [-9, -9];
  used.forEach((v, i) => {
    const N: V = [A.normal.getX(v), A.normal.getY(v), A.normal.getZ(v)];
    pos.set(add([A.position.getX(v), A.position.getY(v), A.position.getZ(v)], N, lift(along[v])), i * 3);
    const t = [A.uv.getX(v), A.uv.getY(v)];
    uv.set(t, i * 2);
    for (const c of [0, 1]) {
      lo[c] = Math.min(lo[c], t[c]);
      hi[c] = Math.max(hi[c], t[c]);
    }
  });
  for (let i = 0; i < uv.length; i++) uv[i] = 0.01 + (0.98 * (uv[i] - lo[i % 2])) / (hi[i % 2] - lo[i % 2]);
  const b = new BufferGeometry(),
    take = (a: any) =>
      new a.array.constructor(used.flatMap(v => Array.from({ length: k }, (_, c) => a.array[v * k + c])));
  b.setAttribute("position", new BufferAttribute(pos, 3));
  b.setAttribute("uv", new BufferAttribute(uv, 2));
  b.setAttribute("skinIndex", new BufferAttribute(take(A.skinIndex), k));
  b.setAttribute("skinWeight", new BufferAttribute(take(A.skinWeight), k, A.skinWeight.normalized));
  b.setIndex(mine.map(v => at.get(v)!));
  b.computeVertexNormals();
  const m = new SkinnedMesh(b, new MeshStandardMaterial({ color, roughness: 0.7, side: 2 }));
  m.name = name;
  ctx.meshes[name] = m;
  g.setIndex(left);
}
/** Ruched cloth drawn up each arm from below the elbow to the middle of the upper arm, in shares of each bone. */
export function sleevelets(ctx: any, o: any) {
  const { position: P } = skinOf(ctx).geometry.attributes,
    w = armWeight(ctx, skinOf(ctx)),
    along = new Float64Array(P.count).fill(-1);
  for (let i = 0; i < P.count; i++) {
    if (w[i] < 0.9) continue;
    const p: V = [P.getX(i), P.getY(i), P.getZ(i)],
      A = ctx.cut.arms[p[0] > 0 ? 0 : 1],
      s = dot(sub(p, A.F1.c), A.F1.a);
    along[i] = s < A.L1 ? s / A.L1 : 1 + dot(sub(p, A.F2.c), A.F2.a) / A.L2;
  }
  const from = o.from ?? 0.5,
    to = 1 + (o.to ?? 0.3);
  shell(ctx, "garment.collar.sleevelets", along, from, to, 0.08, a => 0.0035 + 0.0035 * Math.sin((a - from) * 46) ** 2, o.color);
}
/** Gloves are the hand's own surface, thickened, with a gauntlet over the end of the sleeve. The hand inside is left out. */
export function gloves(ctx: any, o: any) {
  const skin = skinOf(ctx),
    g = skin.geometry,
    A = g.attributes,
    n = A.position.count,
    along = new Float64Array(n).fill(-1),
    L = SIDES.map(x => forearm(ctx, x)),
    from = 0.88,
    at3 = (i: number): V => [A.position.getX(i), A.position.getY(i), A.position.getZ(i)],
    arm = ctx.skin.skeleton.bones.map((b: any) =>
      /lowerarm|hand|index|middle|ring|pinky|thumb|forearm|wrist/.test(b.name),
    ),
    k = A.skinIndex.itemSize;
  for (let i = 0; i < n; i++) {
    let w = 0;
    for (let c = 0; c < k; c++) if (arm[A.skinIndex.array[i * k + c]]) w += A.skinWeight.array[i * k + c];
    if (w < 0.6) continue;
    const p = at3(i),
      q = L[p[0] > 0 ? 0 : 1];
    along[i] = dot(sub(p, q.f.c), q.f.a) / q.L;
  }
  shell(ctx, "garment.strap.gloves", along, from, 9, 0.05, () => 0.0024, o.color);
  const s = new Sheet(),
    on = [
      skin,
      ...Object.keys(ctx.meshes)
        .filter(isTop)
        .map(q => ctx.meshes[q]),
    ];
  SIDES.forEach((x, i) => {
    const { f, L } = forearm(ctx, x);
    cuff(
      s,
      f,
      on.map(q => half(q, x === "l" ? 1 : -1)),
      L * (o.from ?? 0.66),
      L * 0.99,
      0.1,
      [0.01 + 0.5 * i, 0.01, 0.48, 0.98],
      (t, u) => 0.004 + (o.flare ?? 0.016) * ease(0.9, 0, u) ** 1.5,
    );
  });
  wear(ctx, "garment.strap.gauntlets", s, on, o.color);
}
