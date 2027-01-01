// Shared wardrobe pieces the Studio cannot cut yet: a shoulder mantle, a hood on a mantle, a drawstring pouch.
// All in rest-pose metres. They are laid over the settled clothes and take their joint weights.
import { buckle, lacing, collar as turned } from "./trims";
import { beard } from "./beard";
import { hood, mantle, tops } from "./hood";
import { curls } from "./cut";
import { ankles, bootTop, bracers, cuffs, fur, gloves, sleevelets, slouch, wraps } from "./limbs";
import { cops, cuirass, cuisses, helm, pauldrons, shield, staff, tails } from "./armour";
import { mane, tassets } from "./adorn";
import { crest, fringe, locks, pelt, tusks } from "./fur";
import { bones, straps } from "./harness";
import { brooch, cloak, fangs, pendant, stays } from "./extras";
import {
  V,
  Sheet,
  add,
  at,
  clamp,
  cloth,
  cross,
  dice,
  dot,
  ease,
  frame,
  joint,
  mix,
  mul,
  reach,
  round,
  sub,
  unit,
  upright,
  wear,
} from "./shapes";
const TAU = 2 * Math.PI,
  turn0 = (t: number) => ((((t + Math.PI) % TAU) + TAU) % TAU) - Math.PI;
/** The slope the cloth makes below the belt at one side: what hangs there leans on it. */
function slope(ctx: any, t: number, a: number, b: number) {
  const { y0, axis } = ctx.cut,
    on = [...tops(ctx), ...lowers(ctx)].map(m => trunk(ctx, m)),
    f = upright(axis),
    out = reach(on.map(cloth), f, y0 - 0.24, y0 - 0.02, 0.36, 30, 72),
    h = (dn: number) => Math.max(out(t - 0.14, y0 - dn), out(t, y0 - dn), out(t + 0.14, y0 - dn)),
    d: V = [Math.sin(t), 0, Math.cos(t)],
    lean = clamp((h(b) - h(a)) / (b - a), 0, 0.5),
    down = unit(add([0, -1, 0], d, lean)),
    n = unit(add(d, [0, 1, 0], lean));
  let r = h(a);
  for (let e = a; e <= b; e += 0.01) r = Math.max(r, h(e) - lean * (e - a));
  return { on, d, t, n, down, p: (dn: number): V => at(f, t, r + lean * (dn - a), y0 - dn) };
}
/** A stiff thing hung on cloth goes wherever that one place of the cloth goes. */
export function carried(ctx: any, name: string, q: V) {
  let best: any = null,
    d = 9;
  for (const m of [...tops(ctx), ...lowers(ctx)]) {
    const p = cloth(m).p;
    for (let i = 0; i < p.length; i += 3) {
      const e = Math.hypot(p[i] - q[0], p[i + 1] - q[1], p[i + 2] - q[2]);
      if (e < d) {
        d = e;
        best = { m, v: i / 3 };
      }
    }
  }
  const a = best.m.geometry.attributes,
    b = ctx.meshes[name].geometry.attributes,
    k = b.skinIndex.itemSize;
  for (let i = 0; i < b.position.count; i++)
    for (let c = 0; c < k; c++) {
      b.skinIndex.array[i * k + c] = a.skinIndex.array[best.v * k + c];
      b.skinWeight.array[i * k + c] = a.skinWeight.array[best.v * k + c];
    }
}
/** A drawstring pouch hanging at the belt. */
export function pouch(ctx: any, o: any) {
  const s = new Sheet(),
    L = slope(ctx, o.turn, 0.045, 0.12),
    k = o.size ?? 1,
    { t } = L,
    p = add(L.p(0.052), L.n, 0.02 * k),
    ax = frame(p, L.down, L.n),
    r = dice(4),
    w = r() * 6;
  const row: [number, number, number][] = [
    [-0.012, 0.012, 0.01],
    [-0.01, 0.021, 0.017],
    [0.002, 0.017, 0.013],
    [0.012, 0.013, 0.01],
    [0.016, 0.014, 0.011],
    [0.026, 0.026, 0.019],
    [0.045, 0.04, 0.029],
    [0.068, 0.047, 0.034],
    [0.088, 0.043, 0.032],
    [0.103, 0.028, 0.022],
    [0.11, 0.01, 0.008],
    [0.111, 0.001, 0.001],
  ];
  s.panel(
    28,
    row.length - 1,
    [0.02, 0.02, 0.96, 0.6],
    (u, v) => {
      const [a, x, z] = row[Math.round(v * (row.length - 1))],
        q = u * TAU,
        g = 1 + 0.07 * Math.sin(7 * q + w) * (a < 0.05 ? 1 : 0.35),
        side = unit(cross(ax.a, ax.u));
      return add(add(add(p, ax.a, a * k), side, Math.sin(q) * x * g * k), ax.u, Math.cos(q) * z * g * k);
    },
    false,
    null,
    round(ax),
  );
  // Two cords from its neck up over the strap.
  const side = unit(cross(ax.a, ax.u)),
    { y0, axis, ring: taut, half } = ctx.cut,
    f = upright(axis);
  for (const e of [-1, 1]) {
    const a = add(add(p, ax.a, 0.012 * k), side, e * 0.012 * k),
      q = (h: number, o: number) => add(at(f, t, taut(t) + o, y0 + h), side, e * 0.009),
      b = q(-half - 0.002, 0.0065),
      c = q(half * 0.2, 0.0068),
      g = q(half + 0.002, 0.0055),
      z = q(half + 0.003, -0.001);
    s.tube(
      [a, mix3(a, b, 0.33), mix3(a, b, 0.7), b, c, g, z],
      0.0026,
      6,
      [0.1 + 0.4 * (e > 0 ? 1 : 0), 0.7, 0.3, 0.1],
      null,
    );
  }
  s.tube(
    Array.from({ length: 17 }, (_, i) => {
      const q = (i / 16) * TAU;
      return add(add(add(p, ax.a, 0.012 * k), side, Math.sin(q) * 0.0155 * k), ax.u, Math.cos(q) * 0.0125 * k);
    }),
    0.0026,
    6,
    [0.1, 0.85, 0.7, 0.1],
    null,
    true,
  );
  wear(ctx, "garment.strap.pouch", s, L.on, o.color);
  carried(ctx, "garment.strap.pouch", L.p(0.08));
}
/** A sheathed dagger thrust through the belt at `turn`, its foot swung `lean` to the side; `second` is its hilt's colour. */
export function dagger(ctx: any, o: any) {
  const sheath = new Sheet(),
    hilt = new Sheet(),
    L = slope(ctx, o.turn, 0.045, 0.16),
    across = unit(cross(L.down, L.n)),
    ax = frame(add(L.p(0.03), L.n, 0.012), unit(add(L.down, across, o.lean ?? 0.35)), L.n),
    side = unit(cross(ax.a, ax.u));
  // along it, half its width, half its depth
  sheath.lathe(ax, 12, [[-0.02, 0.012, 0.006], [-0.018, 0.018, 0.0095], [-0.004, 0.018, 0.0095], [-0.002, 0.015, 0.007], [0.14, 0.012, 0.006], [0.143, 0.0145, 0.0085], [0.185, 0.008, 0.006], [0.2, 0.004, 0.004], [0.201, 0.0005, 0.0005]], [0.02, 0.02, 0.96, 0.96]);
  hilt.lathe(ax, 12, [[-0.125, 0.0005, 0.0005], [-0.123, 0.01, 0.008], [-0.112, 0.013, 0.01], [-0.104, 0.007, 0.006], [-0.07, 0.0095, 0.0075], [-0.034, 0.0075, 0.006], [-0.02, 0.0075, 0.006]], [0.02, 0.02, 0.96, 0.6]);
  hilt.tube([-1, -0.5, 0, 0.5, 1].map(k => add(add(ax.c, ax.a, -0.026 - 0.007 * k * k), side, 0.034 * k)), 0.0052, 8, [0.02, 0.66, 0.96, 0.3], null);
  for (const [name, s, color] of [["garment.strap.sheath", sheath, o.color], ["garment.strap.hilt", hilt, o.second ?? "#8a4a20"]] as const) {
    wear(ctx, name, s, L.on, color);
    carried(ctx, name, L.p(0.08));
  }
}
/** The part of a garment that belongs to the trunk, so a belt never catches on a sleeve. */
export function trunk(ctx: any, m: any) {
  const names = ctx.skin.skeleton.bones.map((b: any) => /arm|hand|index|middle|ring|pinky|thumb/.test(b.name)),
    a = m.geometry.attributes,
    k = a.skinIndex.itemSize,
    n = a.position.count,
    keep = new Int32Array(n).fill(-1),
    at: number[] = [];
  for (let i = 0; i < n; i++) {
    let w = 0;
    for (let c = 0; c < k; c++) if (names[a.skinIndex.array[i * k + c]]) w += a.skinWeight.array[i * k + c];
    if (w < 0.12) {
      keep[i] = at.length;
      at.push(i);
    }
  }
  const pick = (b: any, s: number) => ({
      array: Float32Array.from(at.flatMap(i => Array.from({ length: s }, (_, c) => b.array[i * s + c]))),
      itemSize: s,
      count: at.length,
    }),
    ix: number[] = [],
    I = m.geometry.index.array;
  for (let i = 0; i < I.length; i += 3)
    if ([0, 1, 2].every(c => keep[I[i + c]] >= 0)) ix.push(keep[I[i]], keep[I[i + 1]], keep[I[i + 2]]);
  return {
    name: m.name,
    geometry: {
      attributes: {
        position: pick(a.position, 3),
        normal: pick(a.normal, 3),
        skinIndex: pick(a.skinIndex, k),
        skinWeight: pick(a.skinWeight, k),
      },
      index: { array: ix },
    },
  };
}
const waist = (ctx: any) => {
  const p = cloth(ctx.meshes["garment.belt"]).p;
  let a = 0,
    n = 0;
  for (let i = 1; i < p.length; i += 3) {
    a += p[i];
    n++;
  }
  return a / n;
};
export const lowers = (ctx: any) =>
  Object.values(ctx.meshes).filter((m: any) =>
    /^garment\.(skirt|longskirt|trousers|jeans|breeches|shorts|bottom)$|^garment\.[a-z-]*skirt$/.test(m.name),
  ) as any[];
/** A strap that lies on the gathered cloth, with a buckle and a hanging end, or edged with `fur`. It takes the place of the
 * Studio's belt. */
export function belt(ctx: any, o: any) {
  const { y0: y, axis, ring: taut, half } = ctx.cut,
    on = [...tops(ctx), ...lowers(ctx)].map(m => trunk(ctx, m)),
    s = new Sheet(),
    f = upright(axis),
    thick = 0.0045,
    mid = (t: number) => y + 0.003 * Math.sin(t + 0.6);
  const row =
    (d: number, e: number) =>
    (t: number): [number, number] => [mid(t) + d * half, taut(t) + e * thick];
  s.ring(
    f,
    96,
    [
      row(-1, -0.5),
      row(-1, 0.45),
      row(-0.9, 0.92),
      row(-0.4, 1),
      row(0.4, 1),
      row(0.9, 0.92),
      row(1, 0.45),
      row(1, -0.5),
    ],
    [0.01, 0.01, 0.98, 0.16],
    true,
  );
  const ring = (t: number, d = 0, e = 1): V => at(f, t, taut(t) + e * thick, mid(t) + d),
    out = reach(on.map(cloth), f, y - 0.22, y - half, 0.34, 30, 72);
  const strap = () => wear(ctx, "garment.belt.strap", s, on, o.color);
  if (o.fur) {
    const fur = locks();
    for (const [d, way] of [[-0.6, -1], [0.2, -1], [0.7, 1]]) fringe(fur, f, t => taut(t) + thick, y + d * half, way, { count: 110, ...o.fur }, 71 + 10 * d);
    fur.wear(ctx, "hair.belt", on);
  }
  if (o.plain) {
    strap();
    delete ctx.meshes["garment.belt"];
    return;
  }
  buckle(
    s,
    add(ring(0.05, 0, 1), [0, 0, 0.0005]),
    [0.05, 0, 1],
    [0, 1, 0],
    half * 2.35,
    half * 2.5,
    0.0036,
    [0.02, 0.24, 0.3, 0.08],
  );
  // The end passes the buckle, turns down over the strap and lies on the cloth.
  const t0 = -0.17,
    path: V[] = [],
    outs: V[] = [];
  for (let i = 0; i <= 12; i++) {
    const q = i / 12,
      dn = -half * 0.35 + q * 0.15,
      t = t0 - 0.05 * q,
      strap = taut(t) + thick,
      r = dn < half + 0.004 ? strap : mix(strap, out(t, y - dn) + 0.002, ease(half, half + 0.03, dn));
    path.push(at(f, t, r + 0.0012, y - dn));
    outs.push(unit([Math.sin(t), 0.08, Math.cos(t)]));
  }
  s.strip(
    path,
    outs,
    q => half * 1.3 * (q > 0.86 ? Math.sqrt(Math.max(0.02, 1 - ((q - 0.86) / 0.14) ** 2)) : 1),
    0.0032,
    [0.4, 0.24, 0.3, 0.2],
  );
  strap();
  delete ctx.meshes["garment.belt"];
}
/** A cloth sash wound twice and knotted at the side. */
export function sash(ctx: any, o: any) {
  const y = waist(ctx),
    pel = joint(ctx, "pelvis"),
    on = [...tops(ctx), ...lowers(ctx)].map(m => trunk(ctx, m)),
    s = new Sheet(),
    f = upright([0, 0, pel[2] + 0.018]),
    { ring: taut, half } = ctx.cut,
    out = reach(on.map(cloth), f, y - 0.09, y + 0.09, 0.34, 28, 72),
    r = dice(6),
    w = [r() * 6, r() * 6, r() * 6];
  const low = (t: number, d: number) =>
    Math.abs(d) <= half * 1.12 ? taut(t) : Math.max(taut(t) - 0.004, out(t, y + d));
  const rows = 13,
    row =
      (j: number) =>
      (t: number): [number, number] => {
        const q = (j / rows) * 2 - 1,
          d = q * half * (1 + 0.1 * Math.sin(2 * t + w[0])),
          pl = 0.0032 * Math.sin(q * 9 + 1.2 * Math.sin(t + w[1])) + 0.0015 * Math.sin(q * 17 + 3 * t + w[2]),
          rim = Math.pow(Math.max(0, 1 - q ** 6), 0.5);
        return [
          y + d + 0.007 * Math.sin(t + w[0]),
          low(t, d) + 0.0005 + (0.0065 + pl) * rim - (j === 0 || j === rows ? 0.003 : 0),
        ];
      };
  s.ring(
    f,
    110,
    Array.from({ length: rows + 1 }, (_, j) => row(j)),
    [0.01, 0.01, 0.98, 0.34],
    true,
  );
  const t0 = o.turn ?? 0.55,
    k = at(f, t0, low(t0, 0) + 0.013, y - 0.004),
    D: V = [Math.sin(t0), 0, Math.cos(t0)],
    S = unit(cross([0, 1, 0], D));
  s.lathe(
    frame(add(k, S, -0.019), S, D),
    14,
    [
      [0, 0.004, 0.004],
      [0.004, 0.013, 0.017],
      [0.013, 0.016, 0.021],
      [0.019, 0.0135, 0.017],
      [0.026, 0.0165, 0.021],
      [0.035, 0.013, 0.017],
      [0.039, 0.004, 0.004],
    ],
    [0.02, 0.4, 0.4, 0.2],
  );
  for (const e of [-1, 1]) {
    const L = e > 0 ? 0.27 : 0.21,
      path: V[] = [],
      outs: V[] = [];
    for (let i = 0; i <= 14; i++) {
      const q = i / 14,
        yy = k[1] - L * q - 0.006,
        rr =
          (yy > y - 0.088 ? low(t0, yy - y) : low(t0, -0.088) + (y - 0.088 - yy) * (o.slope ?? 0.16)) +
          0.01 +
          0.004 * Math.sin(q * 7 + e);
      path.push(add(at(f, t0, rr, yy), S, e * (0.008 + 0.022 * q)));
      outs.push(unit([D[0], 0.14, D[2]]));
    }
    s.strip(path, outs, q => 0.026 + 0.024 * q, 0.0042, [0.05 + 0.45 * (e > 0 ? 1 : 0), 0.64, 0.4, 0.34]);
  }
  wear(ctx, "garment.belt.sash", s, on, o.color);
  delete ctx.meshes["garment.belt"];
}
/** Plain turnshoes: the Studio's shoe without its laces, stitching or buttons. */
export function plainShoes(ctx: any) {
  for (const k of Object.keys(ctx.meshes))
    if (/^garment\.boots\.(laces|stitching|buttons)$/.test(k)) delete ctx.meshes[k];
}
export function laces(ctx: any, o: any) {
  const t = tops(ctx)[0],
    n = joint(ctx, "neck_01"),
    { p } = cloth(t);
  let v = 9;
  for (let i = 0; i < p.length; i += 3)
    if (Math.abs(p[i]) < 0.006 && p[i + 2] > 0.03 && p[i + 1] > n[1] - 0.24) v = Math.min(v, p[i + 1]);
  const lo = o.low ?? n[1] - 0.13;
  lacing(ctx, t, [0, 1, 2, 3].map(i => lo + i * (o.step ?? 0.021)).reverse());
}
/** Close-fitting hose drawn over the legs, one tube each, with the cloth's grain running down the leg. */
export function hose(ctx: any, o: any) {
  const s = new Sheet(),
    skin = cloth(ctx.meshes["body.skin"]);
  for (const [k, x] of [
    [0, "l"],
    [1, "r"],
  ] as const) {
    const hip = joint(ctx, "thigh_" + x),
      knee = joint(ctx, "calf_" + x),
      foot = joint(ctx, "foot_" + x),
      side = x === "l" ? 1 : -1,
      y1 = hip[1] - 0.045,
      shaft = ctx.meshes["garment.boots"] ? bootTop(ctx) : 0,
      // in tall boots the hose ends just inside them
      y0 = shaft > foot[1] + 0.12 ? shaft - 0.04 : foot[1] + (o.low ?? 0.0);
    const mid = (y: number) => {
      const q = y > knee[1] ? clamp((hip[1] - y) / (hip[1] - knee[1])) : clamp((knee[1] - y) / (knee[1] - foot[1])),
        [a, b] = y > knee[1] ? [hip, knee] : [knee, foot];
      return [mix(a[0], b[0], q), mix(a[2], b[2], q)];
    };
    const p = Float32Array.from(skin.p);
    for (let i = 0; i < p.length; i += 3) {
      if (p[i] * side < 0.004 || p[i + 1] > y1 + 0.03 || p[i + 1] < y0 - 0.03) {
        p[i] = 9;
        continue;
      }
      const c = mid(p[i + 1]);
      p[i] -= c[0];
      p[i + 2] -= c[1];
    }
    const f = upright([0, 0, 0]),
      out = reach([{ p, t: skin.t }], f, y0, y1, 0.16, 64, 60),
      r = dice(7 + k),
      w = [r() * 6, r() * 6],
      n = 72;
    s.panel(
      60,
      n,
      [0.01 + k * 0.5, 0.01, 0.48, 0.98],
      (u, v) => {
        const a = u * TAU,
          y = mix(y1, y0, v),
          c = mid(y),
          b = Math.exp(-(((y - knee[1]) / 0.05) ** 2)) + Math.exp(-(((y - y0 - 0.05) / 0.05) ** 2)),
          q = at(f, a, out(a, y) + 0.0022 + 0.0016 * b * Math.sin(y * 260 + 1.5 * Math.sin(a + w[0])), y);
        return [q[0] + c[0], q[1], q[2] + c[1]];
      },
      false,
      null,
      p => {
        const c = mid(p[1]);
        return [p[0] - c[0], 0, p[2] - c[1]];
      },
    );
  }
  wear(ctx, "garment.hose", s, [ctx.meshes["body.skin"]], o.color);
}
/** Hang what falls below the hips from both thighs at once, so a skirt swings as one bell and never follows a shin. */
export function hang(ctx: any, wide: number, share: number) {
  const names = ctx.skin.skeleton.bones.map((b: any) => b.name),
    id = (n: string) => names.indexOf(n),
    hip = joint(ctx, "thigh_l"),
    pel = id("pelvis"),
    L = id("thigh_l"),
    R = id("thigh_r"),
    low = lowers(ctx),
    long = low.some(m => /skirt/.test(m.name)),
    knee = joint(ctx, "calf_l"),
    CL = id("calf_l"),
    CR = id("calf_r"),
    arm = names.map((n: string) => /arm|hand|index|middle|ring|pinky|thumb/.test(n));
  if (long || share)
    for (const m of [
      ...tops(ctx),
      ...low.filter(m => /skirt/.test(m.name)),
      ...(Object.values(ctx.meshes).filter((m: any) => /\.belt\.|pouch|tails|nails|binding|\.under$/.test(m.name)) as any[]),
    ]) {
      const a = m.geometry.attributes,
        k = a.skinIndex.itemSize,
        P = a.position,
        I = a.skinIndex.array,
        W = a.skinWeight.array;
      for (let i = 0; i < P.count; i++) {
        const y = P.getY(i),
          x = P.getX(i),
          t = ease(hip[1] + 0.1, hip[1] - 0.06, y);
        if (t <= 0) continue;
        const w = new Map<number, number>();
        let sleeve = 0;
        for (let c = 0; c < k; c++) {
          if (arm[I[i * k + c]]) sleeve += W[i * k + c];
          w.set(I[i * k + c], (w.get(I[i * k + c]) ?? 0) + W[i * k + c] * (1 - t));
        }
        if (sleeve > 0.2) continue;
        // Behind the calves a long skirt goes with the leg it hangs on, or a heel kicked back comes through it.
        const deep = share * ease(hip[1] + 0.04, hip[1] - 0.22, y),
          back = long ? ease(knee[1] + 0.06, knee[1] - 0.2, y) * ease(hip[2] + 0.03, hip[2] - 0.08, P.getZ(i)) : 0,
          side = mix(wide, 0.13, back),
          l = ease(-side, side, x),
          shin = 0.85 * back;
        // A vertex has room for four bones: above the knees both thighs take over what the pelvis held, before the calves come in.
        const both = (1 - deep) * (long ? ease(knee[1] + 0.26, knee[1] + 0.06, y) : 0);
        for (const [b, v] of [
          [pel, 1 - deep - both],
          [L, (deep * l + both / 2) * (1 - shin)],
          [R, (deep * (1 - l) + both / 2) * (1 - shin)],
          [CL, (deep * l + both / 2) * shin],
          [CR, (deep * (1 - l) + both / 2) * shin],
        ] as const)
          w.set(b, (w.get(b) ?? 0) + v * t);
        const top = [...w].sort((p, q) => q[1] - p[1]).slice(0, k),
          sum = top.reduce((s, q) => s + q[1], 0);
        for (let c = 0; c < k; c++) {
          I[i * k + c] = top[c]?.[0] ?? 0;
          W[i * k + c] = (top[c]?.[1] ?? 0) / sum;
        }
      }
      a.skinIndex.needsUpdate = a.skinWeight.needsUpdate = true;
    }
  // Under a long skirt nobody sees the legs, and they would only come through it.
  const cut = (m: any, hi: number, lo: number) => {
    const g = m.geometry,
      p = g.attributes.position,
      I = g.index.array,
      keep: number[] = [],
      arms = (i: number) => {
        const k = g.attributes.skinIndex.itemSize;
        for (let c = 0; c < k; c++)
          if (arm[g.attributes.skinIndex.array[i * k + c]] && g.attributes.skinWeight.array[i * k + c] > 0.1)
            return true;
        return false;
      };
    for (let i = 0; i < I.length; i += 3) {
      const q = [I[i], I[i + 1], I[i + 2]];
      if (q.every(v => p.getY(v) < hi && p.getY(v) > lo && !arms(v))) continue;
      keep.push(...q);
    }
    g.setIndex(keep);
  };
  const foot = joint(ctx, "foot_l")[1];
  if (long && !ctx.cut.o.slit) {
    let hem = 9;
    for (const m of low.filter(m => /skirt/.test(m.name)))
      for (let i = 1, p = cloth(m).p; i < p.length; i += 3) hem = Math.min(hem, p[i]);
    cut(ctx.meshes["body.skin"], hip[1] + 0.1, Math.max(foot + 0.1, hem + 0.07));
  } else if (ctx.bare) cut(ctx.meshes["body.skin"], ctx.cut.y0, hip[1] + 0.03);
  else cut(ctx.meshes["body.skin"], hip[1] + 0.12, hip[1] - 0.1);
}
/** Drop the skin that cloth covers, and the cloth that a breastplate covers, well away from any opening: nobody sees it, and a
 * moving arm would bring it through. */
export function unseen(ctx: any) {
  const plate = Object.keys(ctx.meshes).filter(k => /cuirass/.test(k));
  if (plate.length) for (const m of tops(ctx)) bury(ctx, m, plate, 0.03);
  bury(
    ctx,
    ctx.meshes["body.skin"],
    Object.keys(ctx.meshes).filter(
      k =>
        /^garment\./.test(k) &&
        !/\.(lining|sole|laces|stitching|buttons|strap|sash)/.test(k) &&
        !/belt|pouch|chemise|turned/.test(k) &&
        k !== "garment.collar.hood",
    ),
  );
}
function bury(ctx: any, m: any, names: string[], keep = 0.055) {
  const g = m.geometry,
    P = g.attributes.position,
    N = g.attributes.normal,
    I = g.index.array,
    q = 0.03,
    cells = new Map<string, number[][]>();
  for (const k of names) {
    const m = ctx.meshes[k].geometry,
      p = m.attributes.position,
      t = m.index.array;
    for (let i = 0; i < t.length; i += 3) {
      const v = [t[i], t[i + 1], t[i + 2]].map((a: number) => [p.getX(a), p.getY(a), p.getZ(a)]),
        tri = v.flat(),
        lo = [0, 1, 2].map(d => Math.floor(Math.min(...v.map(w => w[d])) / q)),
        hi = [0, 1, 2].map(d => Math.floor(Math.max(...v.map(w => w[d])) / q));
      for (let x = lo[0]; x <= hi[0]; x++)
        for (let y = lo[1]; y <= hi[1]; y++)
          for (let z = lo[2]; z <= hi[2]; z++) {
            const c = x + "," + y + "," + z;
            let l = cells.get(c);
            if (!l) cells.set(c, (l = []));
            l.push(tri);
          }
    }
  }
  const hit = (o: number[], d: number[], far: number) => {
    // short steps: cloth lies a few millimetres off the skin, and a long one goes past the corner of its cell
    for (let s = 0; s <= far; s += q * 0.05) {
      const l = cells.get(o.map((v, i) => Math.floor((v + d[i] * s) / q)).join(","));
      if (l)
        for (const t of l) {
          const e = [t[3] - t[0], t[4] - t[1], t[5] - t[2]],
            f = [t[6] - t[0], t[7] - t[1], t[8] - t[2]],
            h = cross(d as any, f as any),
            a = e[0] * h[0] + e[1] * h[1] + e[2] * h[2];
          if (Math.abs(a) < 1e-12) continue;
          const w = [o[0] - t[0], o[1] - t[1], o[2] - t[2]],
            u = (w[0] * h[0] + w[1] * h[1] + w[2] * h[2]) / a;
          if (u < 0 || u > 1) continue;
          const r = cross(w as any, e as any),
            v = (d[0] * r[0] + d[1] * r[1] + d[2] * r[2]) / a;
          if (v < 0 || u + v > 1) continue;
          const T = (f[0] * r[0] + f[1] * r[1] + f[2] * r[2]) / a;
          if (T > -0.004 && T < far) return true;
        }
    }
    return false;
  };
  const n = P.count,
    open = new Map<string, number[][]>(),
    cov = new Uint8Array(n),
    used = new Uint8Array(n);
  for (const i of I) used[i] = 1;
  for (let i = 0; i < n; i++) {
    if (!used[i]) continue;
    const o = [P.getX(i), P.getY(i), P.getZ(i)];
    cov[i] = hit(o, [N.getX(i), N.getY(i), N.getZ(i)], 0.1) ? 1 : 0;
    if (!cov[i]) {
      const c = o.map(v => Math.floor(v / keep)).join(",");
      let l = open.get(c);
      if (!l) open.set(c, (l = []));
      l.push(o);
    }
  }
  const throat = joint(ctx, "neck_01")[1] - 0.075,
    S = g.attributes,
    ks = S.skinIndex.itemSize,
    limb = ctx.skin.skeleton.bones.map((b: any) => /upperarm|lowerarm|bicep|elbow|forearm|armtop/.test(b.name)),
    onArm = (i: number) => {
      let s = 0;
      for (let c = 0; c < ks; c++) if (limb[S.skinIndex.array[i * ks + c]]) s += S.skinWeight.array[i * ks + c];
      return s > 0.35;
    };
  // A raised arm opens its sleeve on the side of the chest.
  const shoulders = ["upperarm_l", "upperarm_r"].map(b => joint(ctx, b)),
    inSleeve = (p: number[]) => shoulders.some(q => Math.hypot(p[0] - q[0], p[1] - q[1], p[2] - q[2]) < 0.15);
  const deep = new Uint8Array(n);
  for (let i = 0; i < n; i++) {
    if (!cov[i]) continue;
    const o = [P.getX(i), P.getY(i), P.getZ(i)],
      c = o.map(v => Math.floor(v / keep));
    let far = true,
      near = keep;
    for (let x = -1; x < 2 && far; x++)
      for (let y = -1; y < 2 && far; y++)
        for (let z = -1; z < 2; z++)
          for (const r of open.get([c[0] + x, c[1] + y, c[2] + z].join(",")) ?? []) {
            const d = Math.hypot(r[0] - o[0], r[1] - o[1], r[2] - o[2]);
            if (d < near) {
              near = d;
              if (d < 0.004) {
                break;
              }
            }
          }
    far = near >= keep;
    deep[i] = far && !onArm(i) && !inSleeve(o) && !(ctx.meshes["garment.collar.hood"] && P.getY(i) > throat) ? 1 : 0;
    // what stays under the cloth's edge is drawn in a little, so a bent arm keeps inside its sleeve
    const s = 0.015 * Math.min(1, near / 0.035);
    P.setXYZ(i, o[0] - N.getX(i) * s, o[1] - N.getY(i) * s, o[2] - N.getZ(i) * s);
  }
  P.needsUpdate = true;
  const left: number[] = [];
  for (let i = 0; i < I.length; i += 3)
    if (!(deep[I[i]] && deep[I[i + 1]] && deep[I[i + 2]])) left.push(I[i], I[i + 1], I[i + 2]);
  console.log("unseen skin: triangles", I.length / 3, "->", left.length / 3);
  g.setIndex(left);
}
/** A leather bag with a flap, hung from the belt on two loops; `pair` hangs another across from it. */
export function satchel(ctx: any, o: any) {
  bag(ctx, o, "garment.strap.satchel");
  if (o.pair) bag(ctx, { ...o, turn: -o.turn }, "garment.strap.satchel.other");
}
function bag(ctx: any, o: any, name: string) {
  const s = new Sheet(),
    L = slope(ctx, o.turn, 0.06, 0.17),
    k = o.size ?? 1,
    W = 0.066 * k,
    H = 0.115 * k,
    D = 0.021 * k,
    t = L.t,
    O = L.n,
    S = unit(cross([0, 1, 0], L.d)),
    up = mul(L.down, -1),
    flare = ctx.meshes["garment.collar.peplum"],
    p = add(L.p(0.06), O, D + (flare ? 0.007 : 0.001)),
    sq = (a: number, e: number) => Math.sign(a) * Math.pow(Math.abs(a), e);
  const P = (q: number, h: number, w: number, d: number, lift = 0): V =>
    add(add(add(p, S, sq(Math.sin(q), 0.45) * w), O, sq(Math.cos(q), 0.55) * d + lift), up, -h);
  const row: [number, number, number][] = [
    [0, 0.02, 0.2],
    [0.001, 0.93, 0.86],
    [0.012, 0.98, 1],
    [0.06, 1.0, 1.12],
    [0.095, 0.99, 1.05],
    [0.11, 0.93, 0.9],
    [0.1149, 0.75, 0.6],
    [0.115, 0.02, 0.1],
  ];
  s.panel(
    32,
    row.length - 1,
    [0.02, 0.02, 0.96, 0.44],
    (u, v) => {
      const [h, w, d] = row[Math.round(v * (row.length - 1))];
      return P(u * TAU, h * k, w * W, d * D);
    },
    false,
    null,
    q => sub(q, add(p, [0, 1, 0], -H / 2)),
  );
  // The flap folds over from behind the top and ends in a curve.
  const fl = (u: number, v: number): V => {
    const x = u * 2 - 1,
      L = 0.078 * k * (1 - 0.28 * Math.pow(Math.abs(x), 3)),
      a = clamp(v / 0.3),
      h = v < 0.3 ? -0.006 * k * Math.sin((a * Math.PI) / 2) : mix(-0.006 * k, L, (v - 0.3) / 0.7),
      z = v < 0.3 ? mix(-D * 0.8, D * 0.75, a) : D * (1.05 + 0.12 * Math.sin(((v - 0.3) / 0.7) * 2.2)) + 0.005;
    return add(add(add(p, S, x * W * 1.06), O, z), up, -h);
  };
  s.panel(18, 14, [0.02, 0.5, 0.6, 0.46], fl, false, null, q => add(O, [0, 0.5, 0]));
  s.strip(
    Array.from({ length: 7 }, (_, i) => add(fl(0.5, 0.45 + (0.55 * i) / 6), O, 0.0015)).concat([
      add(add(fl(0.5, 1), up, -0.014 * k), O, -0.001),
    ]),
    Array.from({ length: 8 }, () => O),
    () => 0.016 * k,
    0.003,
    [0.66, 0.5, 0.14, 0.3],
  );
  buckle(s, add(fl(0.5, 1), O, 0.004), O, [0, 1, 0], 0.024 * k, 0.02 * k, 0.0024, [0.66, 0.84, 0.3, 0.1], false);
  // A flared hem is pressed flat behind it.
  if (flare) {
    const P2 = flare.geometry.attributes.position;
    for (let i = 0; i < P2.count; i++) {
      const q = sub([P2.getX(i), P2.getY(i), P2.getZ(i)], p);
      if (dot(q, L.d) < -0.1) continue;
      const h = dot(q, O) + D + 0.002,
        k = 1 - ease(1.0, 2.1, Math.abs(dot(q, S)) / W);
      if (h > 0 && k > 0) {
        const e = h * k;
        P2.setXYZ(i, P2.getX(i) - O[0] * e, P2.getY(i) - O[1] * e, P2.getZ(i) - O[2] * e);
      }
    }
    flare.geometry.computeVertexNormals();
  }
  // Two loops from its back up and over the strap.
  const { y0, axis, ring: taut, half } = ctx.cut,
    f = upright(axis),
    // a sash is thicker than a strap
    proud = ctx.meshes["garment.belt.sash"] ? 0.008 : 0;
  for (const e of [-1, 1]) {
    const b = add(add(p, S, e * W * 0.62), O, -D * 0.35),
      a = t + (e * W * 0.62) / taut(t),
      q = (h: number, o: number) => at(f, a, taut(a) + o, y0 + h),
      c = q(-half - 0.003, 0.0052 + proud),
      g = q(0, 0.0056 + proud),
      h = q(half + 0.001, 0.0048 + proud),
      z = q(half + 0.003, -0.002),
      N: V = [Math.sin(a), 0, Math.cos(a)];
    s.strip([b, mix3(b, c, 0.5), c, g, h, z], [N, N, N, N, add(N, [0, 0.8, 0]), [0, 1, 0]], () => 0.014 * k, 0.0026, [
      0.82 + 0.08 * (e > 0 ? 1 : 0),
      0.5,
      0.07,
      0.3,
    ]);
  }
  wear(ctx, name, s, L.on, o.color);
  carried(ctx, name, L.p(0.09));
}
const mix3 = (a: V, b: V, k: number): V => [mix(a[0], b[0], k), mix(a[1], b[1], k), mix(a[2], b[2], k)];
/** The short skirt of a jacket, flaring from under the belt. */
export function peplum(ctx: any, o: any) {
  const s = new Sheet(),
    { y0, axis, fold, ring, half } = ctx.cut,
    on = [...tops(ctx), ...lowers(ctx)].map(m => trunk(ctx, m)),
    f = upright(axis),
    L = o.drop ?? 0.11,
    out = reach(on.map(cloth), f, y0 - 1.4 * L - 0.02, y0 + 0.03, 0.34, 30, 72),
    gap = o.gap ?? 0.1;
  const P = (u: number, v: number, inn = 0): V => {
    const t = mix(gap * (1 + 1.6 * v), TAU - gap * (1 + 1.6 * v), u),
      // longest at the two corners in front
      d = L * v * (0.92 + 0.45 * Math.exp(-(((Math.abs(turn0(t)) - gap) / 0.3) ** 2))),
      F = fold(t * 1.0, d + 0.2);
    const dn = d - half * 0.4,
      free = ease(half, half + 0.022, dn);
    return at(
      f,
      t,
      mix(ring(t) + 0.0002, Math.max(ring(t) + 0.001, out(t, y0 - dn) + 0.0025) + 0.002 * v * (1 + F.h), free) -
        inn * free,
      y0 - dn,
    );
  };
  s.panel(
    110,
    14,
    [0.01, 0.01, 0.98, 0.7],
    (u, v) => P(u, v),
    false,
    null,
    p => [p[0], 0.2, p[2] - axis[2]],
  );
  s.panel(
    110,
    1,
    [0.01, 0.75, 0.98, 0.2],
    (u, v) => P(u, 1 - v * 0.2, v ? 0.012 : 0),
    false,
    null,
    p => [-p[0], -0.2, axis[2] - p[2]],
  );
  wear(ctx, "garment.collar.peplum", s, on, o.color);
}
/** A turned-down collar on an open neck, with the shirt beneath showing in the opening. */
export function lapel(ctx: any, o: any) {
  const t = tops(ctx)[0],
    from = o.from ?? 0.42;
  turned(ctx, "garment.collar.turned", t, {
    from,
    wing: 0.9,
    stand: a => mix(0.01, 0.026, ease(0.4, 1.5, a)),
    lean: 0.2,
    fall: a => 0.036 + 0.024 * Math.exp(-(((a - from) / 0.36) ** 2)),
    slope: a => mix(0.62, 0.86, ease(0.6, 2.2, a)),
    thick: 0.0028,
    gap: 0.0035,
    color: o.color,
    far: 0.16,
    low: -0.09,
  });
}
export function chemise(ctx: any, o: any) {
  const s = new Sheet(),
    neck = joint(ctx, "neck_01"),
    pel = joint(ctx, "pelvis"),
    t = cloth(tops(ctx)[0]).p,
    f = upright([0, 0, pel[2] + 0.018]);
  let v0 = 9;
  for (let i = 0; i < t.length; i += 3)
    if (Math.abs(t[i]) < 0.012 && t[i + 2] > 0.02 && t[i + 1] > neck[1] - 0.3 && t[i + 1] < neck[1])
      ((v0 = Math.min(v0, 9)), (v0 = v0));
  const bins = new Map<number, number>();
  for (let i = 0; i < t.length; i += 3)
    if (t[i + 2] > 0.02 && Math.abs(t[i]) < 0.012) {
      v0 = v0 === 9 ? t[i + 1] : Math.max(v0, t[i + 1]);
    }
  void bins;
  const top = v0 + (o.show ?? 0.042),
    out = reach([trunk(ctx, ctx.meshes["body.skin"])].map(cloth), f, v0 - 0.06, top + 0.03, 0.3, 18, 72);
  s.panel(
    28,
    8,
    [0.02, 0.02, 0.96, 0.96],
    (u, v) => {
      const a = mix(-0.55, 0.55, u),
        y = mix(v0 - 0.035, top + 0.016 * Math.pow(Math.abs(a) / 0.55, 2) + 0.0025 * Math.sin(a * 46), v);
      return at(f, a, out(a, y) + mix(-0.001, 0.0075, ease(0.12, 0.5, v)) + 0.0022 * Math.sin(a * 46) * v, y);
    },
    false,
    null,
    () => [0, 0, 1],
  );
  wear(ctx, "garment.collar.chemise", s, [ctx.meshes["body.skin"]], o.color);
}
export function studs(ctx: any, o: any) {
  const s = new Sheet(),
    p = cloth(tops(ctx)[0]).p,
    n = joint(ctx, "neck_01");
  let v0 = 0;
  for (let i = 0; i < p.length; i += 3) if (p[i + 2] > 0.02 && Math.abs(p[i]) < 0.012) v0 = Math.max(v0, p[i + 1]);
  const hit = (y: number) => {
      let z = 0;
      for (let i = 0; i < p.length; i += 3)
        if (Math.abs(p[i]) < 0.02 && Math.abs(p[i + 1] - y) < 0.014) z = Math.max(z, p[i + 2]);
      return z;
    },
    lo = ctx.cut.y0 + 0.05,
    c = o.count ?? 5;
  void n;
  for (let i = 0; i < c; i++) {
    const y = mix(v0 - 0.018, lo, i / (c - 1)),
      f = frame([0.004, y, hit(y) + 0.001], [0, 0.12, 1], [0, 1, 0]);
    s.lathe(
      f,
      10,
      [
        [0, 0.001, 0.001],
        [0, 0.0075, 0.0075],
        [0.0025, 0.0082, 0.0082],
        [0.0045, 0.006, 0.006],
        [0.004, 0.0008, 0.0008],
      ],
      [0.02 + 0.19 * i, 0.02, 0.17, 0.4],
    );
  }
  wear(ctx, "garment.strap.studs", s, [tops(ctx)[0]], o.color);
}
/** Every piece a recipe can name, in the order they are put on: what hangs over the belt comes after it. */
export const PIECES: any = {
  hose,
  chemise,
  lapel,
  peplum,
  studs,
  belt,
  sash,
  stays,
  tails,
  cuirass,
  straps,
  pauldrons,
  cuisses,
  cops,
  tassets,
  helm,
  sleevelets,
  bracers,
  gloves,
  slouch,
  fur,
  cuffs,
  ankles,
  wraps,
  cloak,
  mantle,
  hood,
  mane,
  pelt,
  crest,
  brooch,
  pendant,
  bones,
  fangs,
  tusks,
  staff,
  shield,
  pouch,
  dagger,
  satchel,
  plainShoes,
  laces,
  curls,
  beard,
};
