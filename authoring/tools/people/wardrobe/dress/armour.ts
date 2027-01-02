// Plate armour hammered to whoever wears it: every plate is laid off the clothes and the body beneath, with its edges turned,
// and rides on the bones it is strapped to. All in rest-pose metres.
import {
  type Frame,
  type V,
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
  len,
  mix,
  mul,
  reach,
  round,
  sub,
  unit,
  upright,
  wear,
} from "./shapes";
import { armWeight, isTop } from "./cut";
import { lowers, trunk } from "./pieces";
import { tops } from "./hood";
import { crests, horn, spikes, through } from "./adorn";
const TAU = 2 * Math.PI,
  SIDES = ["l", "r"] as const,
  /** -pi..pi */
  near = (t: number) => Math.atan2(Math.sin(t), Math.cos(t)),
  bell = (x: number, wide: number) => Math.exp(-((x / wide) ** 2));
/** One plate over a part of a limb or the trunk: `r` is how far out its face stands, by turn and by share of its length. */
interface Plate {
  f: Frame;
  /** the turns it reaches between */
  from: number;
  to: number;
  /** metres along the axis of its two ends, by turn */
  lo: (t: number) => number;
  hi: (t: number) => number;
  r: (t: number, s: number, v: number) => number;
  /** how far its turned edge stands proud, and how thick it looks there */
  rim?: number;
  thick?: number;
  columns?: number;
  rows?: number;
  box: number[];
}
/** Each end of a plate goes over a rolled edge and back in, so it never looks like paper. */
export function plate(s: Sheet, p: Plate) {
  const columns = p.columns ?? 40,
    rows = p.rows ?? 16,
    rim = p.rim ?? 0.004,
    thick = p.thick ?? 0.012,
    whole = p.to - p.from > TAU - 1e-6,
    // rows and columns of the roll: share of the way in from the edge, and the height over the face
    roll: [number, number][] = [
      [0.012, -thick],
      [0, -0.001],
      [0.0005, rim],
      [0.007, rim],
      [0.011, 0],
    ],
    place = (i: number, n: number, size: number): [number, number] => {
      const k = roll.length,
        j = i < k ? i : i > n - k ? n - i : -1;
      if (j < 0) return [mix(0.014, size - 0.014, (i - k) / (n - 2 * k)), 0];
      const [d, h] = roll[j];
      return [i < k ? d : size - d, h];
    },
    R = rows + 2 * roll.length,
    C = whole ? columns : columns + 2 * roll.length;
  s.panel(
    C,
    R,
    p.box,
    (u, v) => {
      let t = mix(p.from, p.to, u),
        side = 0;
      if (!whole) {
        const wide = (p.to - p.from) * p.r((p.from + p.to) / 2, 0.5, 0.5),
          [d, h] = place(Math.round(u * C), C, wide);
        t = mix(p.from, p.to, d / wide);
        side = h;
      }
      const a = p.lo(t),
        b = p.hi(t),
        [d, h] = place(Math.round(v * R), R, b - a),
        q = d / (b - a);
      return at(p.f, t, p.r(t, a + d, q) + (side < 0 ? side : Math.max(side, h)) + (side < 0 ? 0 : Math.min(h, 0)), a + d);
    },
    false,
    null,
    round(p.f),
  );
}
/** Small domed rivets along a line. */
function rivets(s: Sheet, places: [V, V][], size = 0.0052) {
  places.forEach(([p, out], i) =>
    s.lathe(
      frame(p, out, Math.abs(out[1]) > 0.9 ? [0, 0, 1] : [0, 1, 0]),
      7,
      [
        [-0.002, size, size],
        [size * 0.35, size * 0.9, size * 0.9],
        [size * 0.75, size * 0.45, size * 0.45],
        [size * 0.85, 0.0004, 0.0004],
      ],
      [0.01 + 0.03 * (i % 32), 0.97, 0.025, 0.025],
    ),
  );
}
/** Straps a finished plate to bones: each point is given the shares they have of it. */
export function strapped(ctx: any, name: string, share: (p: V) => [string, number][]) {
  const g = ctx.meshes[name].geometry,
    { position: P, skinIndex: J, skinWeight: W } = g.attributes,
    k = J.itemSize,
    bones = ctx.skin.skeleton.bones.map((b: any) => b.name);
  for (let i = 0; i < P.count; i++) {
    const l = share([P.getX(i), P.getY(i), P.getZ(i)]),
      sum = l.reduce((s, q) => s + q[1], 0);
    for (let c = 0; c < k; c++) {
      const j = bones.indexOf(l[c]?.[0] ?? "pelvis");
      if (j < 0) throw Error("no bone " + l[c][0]);
      J.array[i * k + c] = j;
      W.array[i * k + c] = (l[c]?.[1] ?? 0) / sum;
    }
  }
}
const skinOf = (ctx: any) => ctx.meshes["body.skin"],
  /** the part of a mesh that `want` takes, by how much of each point is arm */
  part = (ctx: any, m: any, want: (arm: number, p: V) => boolean) => {
    const w = armWeight(ctx, m),
      { p, t } = cloth(m),
      q: number[] = [];
    for (let i = 0; i < t.length; i += 3)
      if ([t[i], t[i + 1], t[i + 2]].every(v => want(w[v], [p[v * 3], p[v * 3 + 1], p[v * 3 + 2]])))
        q.push(t[i], t[i + 1], t[i + 2]);
    return { p, t: q };
  };
/** Breast and back in one shell: a keel down the front, the chest beaten out over it, and a point over the belt, or `short` metres
 * above it. */
export function cuirass(ctx: any, o: any) {
  const s = new Sheet(),
    { axis, y0, half } = ctx.cut,
    f = upright(axis),
    neck = joint(ctx, "neck_01"),
    sh = joint(ctx, "upperarm_l"),
    low = y0 + half + 0.006 + (o.short ?? 0),
    chest = sh[1] - 0.075,
    out = reach(
      // the sides of the chest that go with the arms stand wide of the ribs
      [skinOf(ctx), ...tops(ctx)].map(m => part(ctx, m, a => a < 0.08)),
      f,
      low - 0.07,
      neck[1] + 0.03,
      0.3,
      40,
      72,
    ),
    // open at the neck and under the arms, highest beside the neck where the shoulder straps are
    top = (t: number) => {
      const a = Math.abs(near(t)),
        front = a < Math.PI / 2,
        b = front ? a : Math.PI - a,
        collar = mix(neck[1] - (front ? 0.022 : -0.012), sh[1] + 0.07, ease(0.15, 0.7, b)),
        pit = sh[1] - 0.085;
      return mix(collar, pit, ease(0.82, 1.22, b));
    },
    // it keeps inside the arms, however broad the chest in it
    broad = sh[0] * (o.wide ?? 0.9),
    bottom = (t: number) => low - 0.06 * bell(near(t), 0.24) + 0.006 * (1 - bell(near(t), 0.6)),
    r = (t: number, y: number) => {
      const a = Math.abs(near(t)),
        // a plate bridges the hollows
        base = Math.max(out(t, y), out(t, y - 0.03) - 0.004, out(t, y + 0.03) - 0.004, out(t - 0.12, y), out(t + 0.12, y)),
        up = ease(low, chest, y),
        front = bell(a, 1.0),
        pec = bell(a - 0.5, 0.34) * bell(y - chest + 0.005, 0.085),
        fold = bell(y - (chest - 0.095 - 0.03 * Math.cos(a * 2.6)), 0.012) * ease(1.3, 0.9, a),
        keel = Math.exp(-a / 0.13) * mix(0.012, 0.02, up) * ease(top(0) + 0.01, top(0) - 0.08, y),
        spine = Math.exp(-(Math.PI - a) / 0.1) * -0.005,
        flare = ease(low + 0.035, low - 0.02, y);
      const free = base + 0.011 + 0.012 * (1 - up) * (1 - front) + 0.006 * front + 0.013 * pec - 0.007 * fold + keel + spine,
        side = broad / Math.max(0.05, Math.abs(Math.sin(t)));
      return Math.pow(Math.pow(free, -14) + Math.pow(side, -14), -1 / 14) + 0.012 * flare;
    };
  plate(s, { f, from: 0, to: TAU, lo: bottom, hi: top, r, rim: 0.005, columns: 112, rows: 34, box: [0.01, 0.01, 0.98, 0.94] });
  // what is worn under it is pressed in by it
  const arms = ctx.skin.skeleton.bones.map((b: any) => /upperarm|lowerarm|bicep|elbow|forearm|armtop|delt/.test(b.name));
  for (const m of [skinOf(ctx), ...tops(ctx)]) {
    const g = m.geometry,
      P = g.attributes.position,
      I = g.attributes.skinIndex,
      W = g.attributes.skinWeight,
      n = I.itemSize;
    for (let i = 0; i < P.count; i++) {
      let arm = 0;
      for (let c = 0; c < n; c++) if (arms[I.array[i * n + c]]) arm += W.array[i * n + c];
      const x = P.getX(i) - axis[0],
        y = P.getY(i),
        z = P.getZ(i) - axis[2],
        turn = Math.atan2(x, z),
        d = Math.hypot(x, z),
        most = r(turn, y) - 0.007,
        k = ease(0.5, 0.25, arm) * ease(bottom(turn) - 0.005, bottom(turn) + 0.02, y) * ease(top(turn) + 0.01, top(turn) - 0.015, y);
      if (d <= most || !k) continue;
      const q = mix(1, most / d, k);
      P.setXYZ(i, axis[0] + x * q, y, axis[2] + z * q);
    }
    P.needsUpdate = true;
  }
  const studs: [V, V][] = [];
  for (const e of [-1, 1])
    for (const [a, y] of [
      [0.2, neck[1] - 0.043],
      [0.42, neck[1] - 0.03],
      [1.5, sh[1] - 0.12],
      [1.5, low + 0.05],
    ])
      studs.push([at(f, e * a, r(e * a, y) + 0.001, y), [Math.sin(e * a), 0, Math.cos(e * a)]]);
  rivets(s, studs);
  wear(ctx, "garment.plate.cuirass", s, [skinOf(ctx), ...tops(ctx)], o.color);
  const a = joint(ctx, "spine_02")[1],
    b = joint(ctx, "spine_04")[1];
  strapped(ctx, "garment.plate.cuirass", p => {
    const k = ease(a - 0.02, b + 0.02, p[1]);
    return [
      ["spine_02", 1 - k],
      ["spine_04", k],
    ];
  });
}
/** A dome over each shoulder, or the `only` one, with narrower plates riding under it, down the arm. */
export function pauldrons(ctx: any, o: any) {
  const s = new Sheet(),
    // `tips` gives the spikes a metal of their own
    tips = o.tips ? new Sheet() : s,
    size = o.size ?? 1,
    // along the arm from its joint; how far each stands off at its two ends; how much of the arm it goes round
    lames = [
      { from: -0.128, to: 0.062, near: 0.01, far: 0.034, wide: 1.8 },
      { from: 0.046, to: 0.108, near: 0.016, far: 0.028, wide: 1.6 },
      { from: 0.096, to: 0.15, near: 0.012, far: 0.024, wide: 1.45 },
    ].slice(0, 1 + (o.lames ?? 2)),
    list = [skinOf(ctx), ...Object.values(ctx.meshes).filter((m: any) => isTop(m.name) || /cuirass/.test(m.name))] as any[];
  SIDES.forEach((x, i) => {
    if (o.only && o.only[0] !== x) return;
    const side = x === "l" ? 1 : -1,
      a = joint(ctx, "upperarm_" + x),
      b = joint(ctx, "lowerarm_" + x),
      // tipped up a little from the arm, so that the dome caps the shoulder
      d = sub(b, a),
      f = frame(a, add(d, [side, 0, 0], 0.35 * len(d)), [0, 1, 0]),
      on = list.map(m => part(ctx, m, (w, p) => p[0] * side > 0.05 && (w > 0.08 || /cuirass/.test(m.name)))),
      out = reach(on, f, -0.14, 0.19, 0.15, 24, 40);
    lames.forEach((l, j) => {
      const base = (t: number, v: number) => {
        let m = 0;
        for (const q of [0, 0.25, 0.5, 0.75, 1]) for (const e of [-0.3, 0, 0.3]) m = Math.max(m, out(t + e, mix(l.from, l.to, q)) - 0.012 * Math.abs(q - v) - 0.006 * Math.abs(e));
        return Math.min(m, 0.118);
      };
      const r = (t: number, _: number, v: number) => {
        const dome = j ? 0 : 0.016 * Math.sin(Math.PI * clamp(v * 0.9 + 0.1)) - 0.02 * ease(0.25, 0, v);
        return (base(t, v) + mix(l.near, l.far, v * v) + dome + 0.004 * bell(t, 0.1)) * size;
      };
      plate(s, {
        f,
        from: -l.wide,
        to: l.wide,
        // the inner edge stands up towards the neck, and the outer one is cut to a shallow point
        lo: t => l.from + 0.026 * ease(0.5, 1.7, Math.abs(t)),
        hi: t => l.to + 0.012 * bell(t, 0.5) - 0.022 * ease(0.9, 1.7, Math.abs(t)),
        r,
        rim: 0.005,
        columns: 34,
        rows: 12,
        box: [0.01 + 0.5 * i, 0.01 + 0.32 * j, 0.48, 0.3],
      });
      rivets(
        s,
        [-1.35, -0.7, 0.7, 1.35].map(t => {
          const v = j ? 0.5 : 0.84,
            y = mix(l.from, l.to, v) - 0.012 * ease(0.6, 1.4, Math.abs(t));
          return [at(f, t, r(t, 0, v) + 0.001, y), sub(at(f, t, 1, 0), f.c)] as [V, V];
        }),
      );
      if (o.spikes && !j)
        spikes(
          tips,
          // a row round the point of the shoulder and one fewer under it
          Array.from({ length: 2 * o.spikes - 1 }, (_, k): [V, V] => {
            const low = k >= o.spikes ? 1 : 0,
              t = (k - low * o.spikes - (o.spikes - 1 - low) / 2) * 0.62,
              v = low ? 0.34 : 0.68;
            return [at(f, t, r(t, 0, v) - 0.002, mix(l.from, l.to, v)), add(sub(at(f, t, 1, 0), f.c), f.a, low ? 0.1 : 0.4)];
          }),
          o.long ?? 0.058,
          o.stout,
        );
    });
  });
  wear(ctx, "garment.plate.pauldrons", s, [skinOf(ctx), ...tops(ctx)], o.color);
  if (o.tips) wear(ctx, "garment.plate.spikes", tips, [skinOf(ctx), ...tops(ctx)], o.tips);
  for (const name of o.tips ? ["pauldrons", "spikes"] : ["pauldrons"]) strapped(ctx, "garment.plate." + name, p => {
    const x = p[0] > 0 ? "l" : "r",
      a = joint(ctx, "upperarm_" + x),
      b = joint(ctx, "lowerarm_" + x),
      d = sub(b, a),
      k = mix(0.45, 0.9, ease(0.02, 0.11, dot(sub(p, a), d) / len(d)));
    return [
      ["clavicle_" + x, 1 - k],
      ["upperarm_" + x, k],
    ];
  });
}
const leg = (ctx: any, x: string) => {
  const hip = joint(ctx, "thigh_" + x),
    knee = joint(ctx, "calf_" + x),
    foot = joint(ctx, "foot_" + x),
    side = x === "l" ? 1 : -1,
    on = Object.values(ctx.meshes)
      .filter((m: any) => /^body\.skin$|^garment\.(hose|trousers|breeches)$/.test(m.name))
      .map((m: any) => part(ctx, m, (_, p) => p[0] * side > 0.005));
  return { hip, knee, foot, on };
};
/** Plates over the front of each thigh. */
export function cuisses(ctx: any, o: any) {
  const s = new Sheet();
  SIDES.forEach((x, i) => {
    const { hip, knee, on } = leg(ctx, x),
      d = sub(knee, hip),
      L = len(d),
      f = frame(hip, d),
      a = L * (o.from ?? 0.42),
      b = L * 0.95,
      out = reach(on, f, a - 0.01, b + 0.01, 0.15, 20, 48);
    plate(s, {
      f,
      // no further round than the front, or a swinging thigh puts it through what hangs at the side
      from: -1.3,
      to: 1.3,
      lo: () => a,
      hi: () => b,
      // the top lies close to the leg, so a raised thigh slides it under the hem above
      r: (t, y) => out(t, y) + mix(0.002, 0.01, ease(a, a + 0.06, y)) + 0.006 * Math.exp(-Math.abs(t) / 0.12),
      columns: 32,
      rows: 14,
      box: [0.01 + 0.5 * i, 0.01, 0.48, 0.94],
    });
  });
  wear(ctx, "garment.plate.cuisses", s, leg(ctx, "l").on.length ? [skinOf(ctx)] : [], o.color);
  strapped(ctx, "garment.plate.cuisses", p => [["thigh_" + (p[0] > 0 ? "l" : "r"), 1]]);
}
/** A cop over each knee, domed, with the strap that holds it behind. */
export function cops(ctx: any, o: any) {
  const s = new Sheet(),
    straps = new Sheet();
  SIDES.forEach((x, i) => {
    const { hip, knee, foot, on } = leg(ctx, x),
      f = frame(knee, sub(foot, hip)),
      out = reach(on, f, -0.09, 0.11, 0.13, 16, 48),
      plates = (t: number, y: number) => out(t, y) + 0.016;
    plate(s, {
      f,
      from: -1.35,
      to: 1.35,
      lo: t => -0.068 + 0.022 * ease(0.3, 1.3, Math.abs(t)),
      hi: t => 0.088 - 0.045 * ease(0.1, 1.3, Math.abs(t)),
      r: (t, y) =>
        plates(t, y) + 0.026 * bell(y - 0.004, 0.045) * bell(t, 0.85) + 0.006 * Math.exp(-Math.abs(t) / 0.1),
      rim: 0.0045,
      columns: 28,
      rows: 16,
      box: [0.01 + 0.5 * i, 0.01, 0.48, 0.94],
    });
    for (const [j, y] of [
      [0, -0.03],
      [1, 0.03],
    ])
      straps.ring(
        f,
        36,
        [
          [-0.009, 0],
          [-0.008, 0.004],
          [0.008, 0.004],
          [0.009, 0],
        ].map(
          ([d, h]) =>
            (t: number): [number, number] => [y + d, out(t, y + d) + 0.003 + h],
        ),
        [0.01 + 0.5 * i, 0.01 + 0.5 * j, 0.48, 0.4],
      );
  });
  wear(ctx, "garment.plate.cops", s, [skinOf(ctx)], o.color);
  wear(ctx, "garment.strap.cops", straps, [skinOf(ctx)], "#5a3622");
  for (const n of ["garment.plate.cops", "garment.strap.cops"])
    strapped(ctx, n, p => {
      const x = p[0] > 0 ? "l" : "r";
      return [
        ["thigh_" + x, 0.5],
        ["calf_" + x, 0.5],
      ];
    });
}
/** A helm open at the face: arched over the brows, a nose guard, cheek plates down to the jaw, a flared nape and a comb. */
export function helm(ctx: any, o: any) {
  const s = new Sheet(),
    head = joint(ctx, "head"),
    neck = joint(ctx, "neck_01"),
    eye = joint(ctx, "eye.L"),
    skin = cloth(skinOf(ctx)).p,
    lo = [9, 9, 9],
    hi = [-9, -9, -9];
  let nose = -9,
    tip = 0;
  for (let i = 0; i < skin.length; i += 3) {
    // an orc's ears stand out further than the skull does, and come through the helm
    if (skin[i + 1] > eye[1] + (o.ears ? 0.056 : -0.01))
      for (let d = 0; d < 3; d++) {
        lo[d] = Math.min(lo[d], skin[i + d]);
        hi[d] = Math.max(hi[d], skin[i + d]);
      }
    if (Math.abs(skin[i]) < 0.01 && skin[i + 1] < eye[1] && skin[i + 1] > eye[1] - 0.06 && skin[i + 2] > nose) {
      nose = skin[i + 2];
      tip = skin[i + 1];
    }
  }
  const C: V = [0, eye[1] + 0.02, (lo[2] + hi[2]) / 2],
    f = upright(C),
    rx = (hi[0] - lo[0]) / 2 + 0.011,
    rz = (hi[2] - lo[2]) / 2 + 0.017,
    ry = hi[1] - C[1] + 0.06,
    chin = head[1] - 0.012,
    brow = eye[1] + 0.02 - C[1],
    opening = 0.66,
    oval = (t: number) => 1 / Math.hypot(Math.sin(t) / rx, Math.cos(t) / rz),
    foot = (t: number) => {
      const a = Math.abs(near(t)),
        arch = brow + 0.016 * bell(a - 0.36, 0.17) - 0.012 * bell(a, 0.12),
        cheek = mix(chin - 0.004, chin - 0.022, ease(opening, 1.25, a)) - C[1],
        nape = neck[1] + 0.05 - C[1];
      return mix(mix(arch, cheek, ease(opening - 0.02, opening + 0.03, a)), nape, ease(1.5, 2.2, a));
    },
    r = (t: number, y: number) => {
      const a = Math.abs(near(t)),
        k = clamp(y / ry),
        skull = y > 0 ? Math.pow(Math.max(0, 1 - Math.pow(k, 1.75)), 0.68) : 1,
        down = clamp(-y / 0.13),
        band = bell(y - 0.026, 0.008) * 0.004;
      return (
        oval(t) * skull +
        band +
        // the cheeks are drawn in to the jaw
        down * mix(-0.024, -0.004, ease(1.5, 2.2, a)) +
        // the nape sweeps out
        0.026 * ease(0.35, 1.1, down) * ease(1.8, 2.5, a) +
        0.006 * Math.exp(-a / 0.09) * (y > 0.026 ? 1 : 0)
      );
    };
  // The cheek plates come forward below the eyes, towards the mouth.
  const shut = (t: number, y: number) => t * (1 - 0.42 * ease(-0.012, -0.07, y) * ease(1.6, 0.6, Math.abs(t))),
    shell = (t: number, y: number, h: number) => at(f, shut(t, y), r(shut(t, y), y) + h, y);
  // Its columns crowd where the edge of the face opening drops.
  const turn = (u: number) => {
    const q = u * 2 - 1,
      a = Math.abs(q),
      e = [0, 0.3, 0.44, 1],
      to = [0, opening - 0.03, opening + 0.05, Math.PI],
      j = a < e[1] ? 0 : a < e[2] ? 1 : 2;
    return Math.sign(q) * mix(to[j], to[j + 1], (a - e[j]) / (e[j + 1] - e[j]));
  };
  const rows = 34,
    lip: [number, number][] = [
      [0.01, -0.01],
      [0, -0.003],
      [0, 0.0045],
      [0.006, 0.0045],
      [0.009, 0],
    ];
  s.panel(
    100,
    rows + lip.length,
    [0.01, 0.01, 0.98, 0.62],
    (u, v) => {
      const t = turn(u),
        j = Math.round(v * (rows + lip.length)),
        b = foot(t);
      if (j < lip.length) return shell(t, b + lip[j][0], lip[j][1]);
      const q = (j - lip.length) / rows,
        y = mix(b + 0.011, ry, Math.sin((q * Math.PI) / 2));
      return q === 1 ? at(f, t, 0, y) : shell(t, y, 0);
    },
    false,
    null,
    round(f),
  );
  // The nose guard widens from the brow band to its rounded end.
  const nz = nose - C[2] + 0.009,
    nb = tip - C[1] - 0.004,
    guard = (u: number, v: number, h: number): V => {
      const y = mix(brow + 0.03, nb, v),
        w = mix(0.004, 0.0165, ease(0, 0.45, v)) * Math.sqrt(Math.max(0.05, 1 - Math.pow(v, 9))),
        x = (u * 2 - 1) * w;
      return [x, C[1] + y, C[2] + mix(r(0, brow + 0.03) + 0.002, nz, ease(0, 0.75, v)) + h - 0.35 * Math.abs(x)];
    };
  s.panel(6, 14, [0.02, 0.66, 0.2, 0.28], (u, v) => guard(u, v, 0), false, null, () => [0, 0, 1]);
  s.panel(6, 14, [0.24, 0.66, 0.2, 0.28], (u, v) => guard(u, v, -0.005), false, null, () => [0, 0, -1]);
  for (const e of [0, 1])
    s.panel(1, 14, [0.46 + 0.05 * e, 0.66, 0.04, 0.28], (u, v) => guard(e, v, -0.005 * u), false, null, () => [
      e * 2 - 1,
      0,
      0,
    ]);
  // A low comb, notched like a saw towards the back.
  const comb = 46,
    crest = (q: number, h: number): V => {
      const t = mix(0.95, 2.75, q),
        d: V = [0, Math.sin(t), Math.cos(t)],
        y = Math.pow(Math.max(0, d[1]), 0.9) * ry,
        z = d[2] > 0 ? r(0, y) : -r(Math.PI, y);
      return [0, C[1] + y + d[1] * h, C[2] + z + d[2] * h];
    },
    tall = (i: number) => (0.011 + (o.saw === false ? 0 : 0.007 * (i % 4 === 0 ? 1 : (i % 4) / 5))) * Math.sin(Math.PI * clamp(i / comb, 0.06, 0.94));
  for (const e of [-1, 1])
    s.panel(
      3,
      comb,
      [0.58 + 0.2 * (e > 0 ? 1 : 0), 0.66, 0.18, 0.3],
      (u, v) => {
        const i = Math.round(v * comb),
          p = crest(v, mix(-0.004, tall(i), u));
        return [e * mix(0.006, 0.0008, u), p[1], p[2]];
      },
      false,
      null,
      () => [e, 0, 0],
    );
  rivets(
    s,
    [0.3, 0.9, 1.4, 1.9, 2.4].flatMap(a =>
      [-a, a].map(t => [at(f, t, r(t, 0.026) + 0.001, 0.026), [Math.sin(t), 0, Math.cos(t)]] as [V, V]),
    ),
    0.0042,
  );
  wear(ctx, "garment.plate.helm", s, [skinOf(ctx)], o.color);
  strapped(ctx, "garment.plate.helm", () => [["head", 1]]);
  for (const k of ["hair.main", "hair"]) delete ctx.meshes[k];
  if (o.crest) crests(ctx, o.crest, e => at(f, e * 1.45, r(e * 1.45, 0.05) - 0.002, 0.05));
}
/** Cloth or leather tied on under the belt: a broad ragged piece from hip to hip behind and a narrow one in front, or as many
 * `strips` all the way round. `stiff` leather hardly folds, and `studs` is the metal of the rivets down their edges. */
export function tails(ctx: any, o: any) {
  const s = new Sheet(),
    // `edge` binds them in a border of that colour, cut whole and to a point
    bound = new Sheet(),
    { axis, y0, ring, half } = ctx.cut,
    f = upright(axis),
    on = [...tops(ctx), ...lowers(ctx), ...(ctx.meshes["garment.hose"] ? [ctx.meshes["garment.hose"]] : [])],
    nails = new Sheet(),
    deep = o.strips ? 1.12 * o.strips.drop : Math.max(o.back.drop, o.front?.drop ?? 0),
    rows = 40,
    out = reach(
      on.map(m => trunk(ctx, m)).map(cloth),
      f,
      y0 - deep - 0.03,
      y0,
      0.4,
      rows,
      96,
    ),
    far: number[][] = [],
    r = dice((ctx.seed ?? 1) + 60),
    w = Array.from({ length: 6 }, () => r() * 6),
    rag = Array.from({ length: 64 }, () => r());
  // it hangs straight from whatever stands out furthest above
  for (let j = 0; j <= rows; j++)
    far.push(
      Array.from({ length: 97 }, (_, b) =>
        Math.max(out((b / 96) * TAU, y0 - (deep * j) / rows), j ? far[j - 1][b] - 0.0012 : 0),
      ),
    );
  const hangs = (t: number, dn: number) => {
    const x = ((((t / TAU) % 1) + 1) % 1) * 96,
      b = Math.floor(x),
      q = clamp(dn / deep) * rows,
      j = Math.min(rows - 1, Math.floor(q)),
      g = (k: number) => mix(far[k][b], far[k][b + 1], x - b);
    return mix(g(j), g(j + 1), q - j);
  };
  const piece = (mid: number, wide: number, spread: number, drop: number, folds: number, box: number[], inside: number[]) => {
    const P = (u: number, v: number, inn: number): V => {
      const k = u * 2 - 1,
        t = mid + k * mix(wide, wide * spread, v),
        c = u * folds * 2.3,
        i = Math.floor(c),
        tear = mix(rag[i % 64], rag[(i + 1) % 64], ease(0.2, 0.8, c - i)),
        dn = v * drop * (o.edge ? 1 - 0.13 * Math.abs(k) : 1 - 0.16 * tear * ease(0.7, 1, v) - 0.1 * Math.abs(k) ** 3),
        fold = (1 - (o.stiff ?? 0)) * (Math.sin(folds * Math.PI * u + w[0] + 0.8 * v) * 0.62 + Math.sin(folds * 1.7 * Math.PI * u + w[1] - v) * 0.38),
        free = ease(half * 0.8, half + 0.04, dn);
      return at(
        f,
        t,
        mix(ring(t) + 0.0012, hangs(t, dn) + 0.006 + (0.004 + 0.02 * v) * (fold + 0.75), free) - inn * ease(0, 0.1, v),
        y0 - dn,
      );
    };
    const over = o.strips ? 12 : 64;
    s.panel(over, 36, box, (u, v) => P(u, v, 0), false, null, p => [p[0], 0, p[2] - axis[2]]);
    s.panel(over, 36, inside, (u, v) => P(u, v, 0.004), false, null, p => [-p[0], 0, axis[2] - p[2]]);
    if (o.studs) {
      const broad = 2 * wide * 0.15,
        places: [V, V][] = [],
        nail = (u: number, v: number) => places.push([P(u, v, -0.0015), unit([Math.sin(mid + (u * 2 - 1) * wide), 0.1, Math.cos(mid + (u * 2 - 1) * wide)])]);
      for (let dn = half + 0.03; dn < drop * 0.8; dn += 0.046) for (const e of [-1, 1]) nail(0.5 + e * (0.5 - 0.016 / broad), dn / drop);
      if (!o.strips) for (let x = 0.05; x < broad - 0.04; x += 0.05) nail((x + 0.016) / broad, 0.82 * (1 - 0.1 * Math.abs((2 * x) / broad - 1) ** 3));
      rivets(nails, places, 0.0062);
    }
    if (!o.edge) return;
    const side = 0.016 / (2 * wide * 0.15),
      foot = 0.018 / drop,
      out = (p: V): V => [p[0], 0, p[2] - axis[2]];
    for (const [q, x] of [
      [(u: number) => u * side, 0.01],
      [(u: number) => 1 - side + u * side, 0.11],
    ] as const)
      bound.panel(3, 36, [x + (mid ? 0.2 : 0), 0.01, 0.08, 0.9], (u, v) => P(q(u), v, -0.002), false, null, out);
    bound.panel(64, 2, [0.41, mid ? 0.01 : 0.11, 0.58, 0.08], (u, v) => P(u, 1 - foot + v * foot, -0.0025), false, null, out);
  };
  if (o.strips) {
    const { count, drop } = o.strips;
    // every other one hangs under its neighbours
    for (let k = 0; k < count; k++)
      piece((k / count) * TAU, (Math.PI / count) * 0.97, 1, drop * mix(0.86, 1.1, r()), 1, [(k % 8) / 8 + 0.004, k < 8 ? 0.005 : 0.505, 0.117, 0.24], [(k % 8) / 8 + 0.004, k < 8 ? 0.255 : 0.755, 0.117, 0.24]);
  }
  if (!o.strips || o.back?.wide) piece(Math.PI, o.back.wide ?? 2.1, 1.02, o.back.drop, 13, [0.01, 0.01, 0.62, 0.58], [0.01, 0.61, 0.62, 0.38]);
  if (o.front) piece(o.front.turn ?? 0, o.front.wide ?? 0.42, 1.15, o.front.drop, 5, [0.65, 0.01, 0.34, 0.58], [0.65, 0.61, 0.34, 0.38]);
  wear(ctx, "garment.collar.tails", s, on, o.color);
  if (o.studs) wear(ctx, "garment.plate.nails", nails, on, o.studs);
  if (o.edge) wear(ctx, "garment.plate.binding", bound, on, o.edge);
}
/** A round shield of planks on the left forearm, its face to the back of the hand, with an iron rim, boss and star. */
export function shield(ctx: any, o: any) {
  const wood = new Sheet(),
    iron = new Sheet(),
    elbow = joint(ctx, "lowerarm_l"),
    wrist = joint(ctx, "hand_l"),
    along = unit(sub(wrist, elbow)),
    palm = cross(sub(joint(ctx, "index_01_l"), wrist), sub(joint(ctx, "pinky_01_l"), wrist)),
    // the palm's own way out is down or in at rest, never up
    back = mul(palm, palm[1] > 0 ? 1 : -1),
    face = unit(add(back, along, -dot(back, along))),
    R = o.size ?? 0.29,
    c = add(add(elbow, along, len(sub(wrist, elbow)) * (o.at ?? 0.62)), face, 0.062),
    f = frame(c, face, along),
    // it swells a little to the middle
    lift = (r: number) => 0.035 * (1 - (r / R) ** 2),
    disc = (s: Sheet, rows: [number, number][], box: number[], sides = 56) => s.lathe(f, sides, rows.map(([h, r]): [number, number, number] => [h, r, r]), box);
  // the planks' front and back lie flat on the sheet, so that the grain runs straight across
  for (const [side, x] of [
    [1, 0.01],
    [-1, 0.51],
  ] as const)
    wood.panel(40, 40, [x, 0.01, 0.48, 0.98], (u, v) => {
      const a = u * 2 - 1,
        b = v * 2 - 1,
        // a square's points drawn onto a disc
        X = a * Math.sqrt(1 - (b * b) / 2),
        Y = b * Math.sqrt(1 - (a * a) / 2),
        r = R * Math.hypot(X, Y);
      return add(add(add(c, f.u, X * R), f.v, Y * R), f.a, lift(r) + side * 0.006);
    }, false, null, () => mul(f.a, side));
  disc(iron, [[-0.012, R - 0.034], [-0.013, R], [-0.006, R + 0.011], [0.006, R + 0.011], [0.016, R], [0.019, R - 0.018], [0.016, R - 0.036]], [0.01, 0.01, 0.98, 0.2]);
  disc(iron, [[0.036, 0.09], [0.044, 0.086], [0.046, 0.07], [0.07, 0.058], [0.088, 0.036], [0.095, 0.001]], [0.01, 0.23, 0.98, 0.25], 28);
  for (const k of [0, 1, 2, 3]) {
    const q = (k * Math.PI) / 2,
      P = (s: number, w: number, h: number) => at(f, q + w / Math.max(s, 0.01), s, lift(s) + h);
    iron.panel(4, 8, [0.01 + 0.25 * k, 0.5, 0.23, 0.2], (u, v) => {
      const s = mix(0.07, R * 0.68, v),
        w = (u * 2 - 1) * 0.02 * (1 - v);
      return P(s, w, 0.008 + 0.009 * (1 - Math.abs(u * 2 - 1)) * (1 - 0.6 * v));
    }, false, null, () => f.a);
  }
  rivets(iron, Array.from({ length: 12 }, (_, k): [V, V] => [at(f, ((k + 0.5) / 12) * TAU, R - 0.012, 0.018), f.a]), 0.008);
  // two straps hold the arm
  for (const s of [-0.1, 0.07])
    iron.tube(Array.from({ length: 9 }, (_, i): V => {
      const a = (i / 8) * Math.PI;
      return add(add(add(c, f.u, s), f.v, Math.cos(a) * 0.055), f.a, 0.02 - 0.1 * Math.sin(a));
    }), 0.007, 6, [0.01 + (s > 0 ? 0.5 : 0), 0.72, 0.48, 0.12]);
  for (const [name, s, color] of [
    ["garment.strap.shield", wood, o.color],
    ["garment.plate.boss", iron, o.metal ?? "#6d7480"],
  ] as const) {
    s.rigid = Array.from({ length: s.p.length / 3 }, () => "lowerarm_l");
    wear(ctx, name, s, [skinOf(ctx)], color);
  }
}
/** A staff in the right fist, its head a ball in a cage of four ribs, or in `claws`. It is laid across the palm of the hand at rest; the clips
 * stand it upright (retarget.py). */
export function staff(ctx: any, o: any) {
  const wood = new Sheet(),
    metal = new Sheet(),
    h = joint(ctx, "hand_r"),
    knuckle = joint(ctx, "middle_01_r"),
    ahead = unit(sub(knuckle, h)),
    across = sub(joint(ctx, "index_01_r"), joint(ctx, "pinky_01_r")),
    up = unit(add(across, ahead, -dot(across, ahead))),
    // out of the palm
    out = cross(up, ahead),
    // where the closed fist holds it, as retarget.py's
    size = len(sub(knuckle, h)) / 0.095,
    c = add(add(knuckle, ahead, -0.004 * size), out, 0.026 * size),
    f: Frame = { c, a: up, u: ahead, v: cross(up, ahead) },
    low = -(o.below ?? 1.14),
    top = o.above ?? 0.5,
    r = o.thick ?? 0.0145,
    R = 0.062,
    mid = top + 0.155,
    knots = Array.from({ length: 30 }, (_, i): [number, number, number] => {
      const s = mix(low + 0.05, top, i / 29),
        k = r * (1 + 0.07 * Math.sin(i * 1.9) + 0.05 * Math.sin(i * 4.3));
      return [s, k, k];
    });
  const claws = o.head === "claws";
  if (claws)
    // a root, twisted as it grew
    wood.panel(
      18,
      90,
      [0.02, 0.02, 0.96, 0.96],
      (u, v) => {
        const q = u * TAU,
          s = mix(low + 0.05, top, v);
        return at(f, q, r * (1 + 0.16 * Math.sin(2 * q + 23 * s) + 0.1 * Math.sin(3 * q - 31 * s) + 0.22 * Math.max(0, Math.sin(17 * s + 1.1 * Math.sin(q))) ** 6), s);
      },
      false,
      null,
      round(f),
    );
  else wood.lathe(f, 12, knots, [0.02, 0.02, 0.96, 0.96]);
  // the iron foot, then the socket below the head
  const turned = (rows: [number, number][], box: number[]) =>
    metal.lathe(
      f,
      14,
      rows.map(([s, q]): [number, number, number] => [s, q, q]),
      box,
    );
  turned(
    [
      [low - 0.045, 0.0005],
      [low, 0.014],
      [low + 0.05, 0.019],
      [low + 0.056, 0.021],
      [low + 0.064, 0.019],
      [low + 0.066, r],
    ],
    [0.01, 0.01, 0.3, 0.2],
  );
  turned(
    [
      [top - 0.045, r],
      [top - 0.044, 0.021],
      [top - 0.034, 0.024],
      [top - 0.026, 0.0195],
      [top + 0.02, 0.0185],
      [top + 0.028, 0.025],
      [top + 0.038, 0.025],
      [top + 0.046, 0.018],
      [top + 0.075, 0.012],
    ],
    [0.01, 0.23, 0.3, 0.2],
  );
  // the ball is of the same metal unless it has a colour of its own; claws may close on nothing
  const ball = o.ball ? new Sheet() : metal;
  if (o.ball || !claws) ball.lathe(
    f,
    14,
    Array.from({ length: 13 }, (_, i): [number, number, number] => {
      const q = (i / 12 - 0.5) * Math.PI,
        r = Math.max(0.0004, 0.046 * Math.cos(q));
      return [mid + 0.046 * Math.sin(q), r, r];
    }),
    [0.33, 0.01, 0.34, 0.42],
  );
  if (claws)
    for (let k = 0; k < 5; k++) {
      const q = (k / 5) * TAU,
        high = 0.25 + 0.05 * Math.sin(k * 2.3);
      horn(metal, through([at(f, q, 0.008, top), at(f, q + 0.2, 0.05, top + 0.07), at(f, q + 0.35, 0.078, top + 0.15), at(f, q + 0.4, 0.062, top + 0.15 + 0.5 * (high - 0.1)), at(f, q + 0.5, 0.03, top + high)]), v => mix(0.014, 0.0012, v ** 1.2) * (1 + 0.08 * Math.sin(v * 40 + k)), [0.69, 0.01 + 0.09 * k, 0.3, 0.08], 22);
    }
  for (const k of claws ? [] : [0, 1, 2, 3])
    metal.tube(
      Array.from({ length: 17 }, (_, i) => {
        const q = mix(-1.35, 1.5, i / 16),
          s = i ? mid + R * Math.sin(q) : top + 0.03;
        return at(f, (k * Math.PI) / 2, i ? R * Math.cos(q) : 0.014, s);
      }),
      0.0072,
      7,
      [0.69, 0.01 + 0.11 * k, 0.3, 0.1],
    );
  if (!claws) metal.tube(
    Array.from({ length: 29 }, (_, i) => at(f, (i / 28) * TAU, R, mid)),
    0.0072,
    7,
    [0.01, 0.46, 0.98, 0.1],
    null,
    true,
  );
  for (const k of claws ? [] : [0, 1, 2, 3, 4]) {
    const d = k === 4 ? f.a : sub(at(f, (k * Math.PI) / 2, 1, 0), f.c),
      g = frame(add(add(f.c, f.a, mid), d, R), d, k === 4 ? f.u : f.a);
    metal.lathe(
      g,
      8,
      [
        [-0.004, 0.012, 0.012],
        [0.004, 0.0115, 0.0115],
        [0.012, 0.006, 0.006],
        [0.046, 0.0004, 0.0004],
      ],
      [0.01 + 0.19 * k, 0.6, 0.17, 0.2],
    );
  }
  for (const [name, s, color] of [
    ["garment.strap.staff", wood, o.color],
    ["garment.plate.orb", metal, o.metal ?? "#8a909c"],
    ...(o.ball ? [["garment.strap.ball", ball, o.ball] as const] : []),
  ] as const) {
    s.rigid = Array.from({ length: s.p.length / 3 }, () => "hand_r");
    wear(ctx, name, s, [skinOf(ctx)], color);
  }
}
