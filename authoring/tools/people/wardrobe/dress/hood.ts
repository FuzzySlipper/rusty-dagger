// Shoulder capes and hoods. Each is cut as a panel of cloth larger than the place it hangs in, and the Studio's cloth
// solver lets it fall over the head block and the shoulders: that is what lays the lower hood in wide, slack folds.
import { V, Sheet, add, clamp, cloth, cross, dice, dot, ease, joint, len, mix, mul, sub, unit, wear } from "./shapes";
const TAU = 2 * Math.PI,
  turn0 = (t: number) => ((((t + Math.PI) % TAU) + TAU) % TAU) - Math.PI,
  dir = (t: number, e: number): V => [Math.sin(t) * Math.cos(e), Math.sin(e), Math.cos(t) * Math.cos(e)];
export const tops = (ctx: any) =>
  Object.values(ctx.meshes).filter((m: any) => /^garment\.(shirt|tunic|top|robe)$/.test(m.name)) as any[];

const mix3 = (a: V, b: V, k: number): V => add(mul(a, 1 - k), b, k);

/** A panel of cloth, n steps across and m along. `same` names the point another one is sewn to. */
class Panel {
  p: V[] = [];
  pinned = new Set<number>();
  constructor(
    readonly n: number,
    readonly m: number,
    at: (u: number, v: number) => V,
    /** How much larger it is cut than it is laid out: [across, along]. */
    readonly spare: (u: number, v: number) => [number, number],
    readonly same: (i: number, j: number) => [number, number] = (i, j) => [i, j],
  ) {
    for (let j = 0; j <= m; j++) for (let i = 0; i <= n; i++) this.p.push(at(i / n, j / m));
  }
  id = (i: number, j: number) => j * (this.n + 1) + i;
  /** Any place on it, and which way its outer face looks there. */
  at(i: number, j: number): V {
    i = clamp(i, 0, this.n);
    j = clamp(j, 0, this.m);
    const a = Math.min(this.n - 1, Math.floor(i)),
      b = Math.min(this.m - 1, Math.floor(j)),
      q = (x: number, y: number) => this.p[this.id(x, y)],
      row = (y: number) => mix3(q(a, y), q(a + 1, y), i - a);
    return mix3(row(b), row(b + 1), j - b);
  }
  out = (i: number, j: number) =>
    unit(cross(sub(this.at(i, j + 1), this.at(i, j - 1)), sub(this.at(i + 1, j), this.at(i - 1, j))));
}

/** Let a panel fall on what the figure wears. `bend` is how stiff the cloth is. */
async function drape(ctx: any, c: Panel, ground: Ground, bend: number) {
  const start: number[] = [],
    tris: number[] = [],
    pinned: number[] = [],
    edges: number[] = [],
    across: number[] = [],
    along: number[] = [],
    to = new Int32Array(c.p.length);
  for (let j = 0; j <= c.m; j++)
    for (let i = 0; i <= c.n; i++) {
      const k = c.id(i, j);
      if (c.id(...c.same(i, j)) !== k) continue;
      to[k] = pinned.length;
      start.push(...c.p[k]);
      pinned.push(c.pinned.has(k) ? 1 : 0);
    }
  for (let j = 0; j <= c.m; j++) for (let i = 0; i <= c.n; i++) to[c.id(i, j)] = to[c.id(...c.same(i, j))];
  for (let j = 0; j < c.m; j++)
    for (let i = 0; i < c.n; i++) {
      const [a, b, d, e] = [c.id(i, j), c.id(i + 1, j), c.id(i, j + 1), c.id(i + 1, j + 1)],
        [x, y] = c.spare((i + 0.5) / c.n, (j + 0.5) / c.m),
        down = sub(add(c.p[d], c.p[e]), add(c.p[a], c.p[b]));
      for (const f of (i + j) % 2
        ? [
            [a, d, b],
            [b, d, e],
          ]
        : [
            [a, d, e],
            [a, e, b],
          ]) {
        const v = f.map(k => to[k]);
        if (new Set(v).size < 3) continue;
        const A = sub(c.p[f[1]], c.p[f[0]]),
          B = sub(c.p[f[2]], c.p[f[0]]),
          n = unit(cross(A, B)),
          s = unit(add(down, n, -dot(down, n))),
          w = cross(n, s);
        tris.push(...v);
        edges.push(dot(s, A), dot(w, A), dot(s, B), dot(w, B));
        along.push(1 + y);
        across.push(1 + x);
      }
    }
  const points: ArrayLike<number> = await ctx.settle({
    rest: Float32Array.from(start),
    start: Float32Array.from(start),
    tris: Uint32Array.from(tris),
    pinned: Uint8Array.from(pinned),
    springs: [],
    folds: [],
    tacks: [],
    spare: { edges: Float32Array.from(edges), along: Float32Array.from(along), around: Float32Array.from(across) },
    flat: false,
    body: { points: Float32Array.from(ground.p), tris: Uint32Array.from(ground.t) },
    plates: null,
    material: {
      density: 0.3,
      stretch: 30,
      area: 60,
      bend,
      bodyFriction: 0.65,
      clothFriction: 0.6,
    },
    steps: 440,
    ramp: 120,
    rate: 300,
    iterations: 5,
    damping: 2,
    strainDamping: 0,
    contactRadius: 0.0045,
    queryRadius: 0.012,
    filterRings: 2,
  });
  c.p.forEach((_, i) => (c.p[i] = [0, 1, 2].map(d => points[to[i] * 3 + d]) as V));
}
/** How far cloth and skin stand out from a point inside the chest, by direction. It is smoothed like heavy wool. */
function swell(list: any[], c: V, far: number, skip: (p: V) => boolean, rows = 40, turns = 96) {
  let g = Array.from({ length: rows + 1 }, () => new Float64Array(turns).fill(-1));
  for (const m of list) {
    const { p, t } = cloth(m);
    for (let i = 0; i < t.length; i += 3)
      for (const w of [
        [1, 0, 0],
        [0, 1, 0],
        [0, 0, 1],
        [0.34, 0.33, 0.33],
        [0.5, 0.5, 0],
        [0, 0.5, 0.5],
        [0.5, 0, 0.5],
      ]) {
        const q = [0, 1, 2].map(
          d => w[0] * p[t[i] * 3 + d] + w[1] * p[t[i + 1] * 3 + d] + w[2] * p[t[i + 2] * 3 + d],
        ) as V;
        if (skip(q)) continue;
        const d = sub(q, c),
          r = len(d);
        if (r > far) continue;
        const j = Math.round((Math.asin(d[1] / r) / Math.PI + 0.5) * rows),
          b = ((Math.round((Math.atan2(d[0], d[2]) / TAU) * turns) % turns) + turns) % turns;
        g[j][b] = Math.max(g[j][b], r);
      }
  }
  for (let k = 0; k < 120; k++) {
    const n = g.map(r => r.slice());
    let gap = false;
    for (let j = 0; j <= rows; j++)
      for (let b = 0; b < turns; b++)
        if (g[j][b] < 0) {
          gap = true;
          const s = [g[j][(b + 1) % turns], g[j][(b + turns - 1) % turns], g[j - 1]?.[b], g[j + 1]?.[b]].filter(
            x => x !== undefined && x >= 0,
          ) as number[];
          if (s.length) n[j][b] = s.reduce((x, y) => x + y, 0) / s.length;
        }
    g = n;
    if (!gap) break;
  }
  const wide = g.map((_, j) =>
    g[0].map((_, b) => {
      let m = 0;
      for (let dj = -1; dj <= 1; dj++)
        for (let db = -2; db <= 2; db++)
          m = Math.max(
            m,
            g[clamp(j + dj, 0, rows)][(b + db + turns) % turns] * (1 - 0.008 * (Math.abs(dj) + Math.abs(db))),
          );
      return m;
    }),
  );
  let s: any = wide;
  for (let k = 0; k < 3; k++)
    s = s.map((_: any, j: number) =>
      s[0].map((_: any, b: number) => {
        let m = 0,
          w = 0;
        for (let dj = -1; dj <= 1; dj++)
          for (let db = -2; db <= 2; db++) {
            const q = Math.exp(-dj * dj - (db * db) / 3);
            m += q * s[clamp(j + dj, 0, rows)][(b + db + turns) % turns];
            w += q;
          }
        return m / w;
      }),
    );
  return (t: number, e: number) => {
    const y = clamp((e / Math.PI + 0.5) * rows, 0, rows - 1e-6),
      x = ((((t / TAU) % 1) + 1) % 1) * turns,
      j = Math.floor(y),
      b = Math.floor(x) % turns,
      f = (q: number) => mix(s[q][b], s[q][(b + 1) % turns], x - Math.floor(x));
    return mix(f(j), f(Math.min(rows, j + 1)), y - j);
  };
}

/** The cape part, laid out ready to fall: from the neck down over the shoulders. How far it reaches is given in radians seen from the chest. */
function cape(ctx: any, o: any) {
  const list = Object.values(ctx.meshes).filter((m: any) =>
    /^body\.skin$|^garment\.(shirt|tunic|robe|top|collar\.cloak)$/.test(m.name),
  );
  const neck = joint(ctx, "neck_01"),
    head = joint(ctx, "head"),
    c: V = [0, neck[1] - 0.155, neck[2] + 0.028],
    far = o.far ?? 0.345,
    out = swell(list, c, far, p => p[1] > head[1] + 0.01),
    r = dice(o.seed ?? 3),
    w = [r() * 6, r() * 6, r() * 6],
    gap = o.gap ?? 0;
  const low = (t: number) =>
      mix(
        mix(o.front ?? -0.12, o.side ?? 0.02, Math.sin(t) ** 2),
        o.back ?? -0.1,
        ((1 - Math.cos(t)) / 2) * Math.cos(t) ** 2,
      ),
    high = (t: number) =>
      mix(mix(o.throat ?? 0.7, o.nape ?? 1.06, (1 - Math.cos(t)) / 2), o.neck ?? 1.0, Math.sin(t) ** 2),
    fold = (t: number, k: number) =>
      k *
      k *
      (0.0075 * Math.sin(7 * t + w[0] + k) +
        0.0055 * Math.sin(12 * t + w[1] - 2 * k) +
        0.003 * Math.sin(19 * t + w[2])),
    /** On top of the shoulders and the chest, by direction. */
    on = (t: number, e: number, lift: number): V => add(c, dir(t, e), out(t, e) + lift),
    point = (t: number, k: number): V => {
      const deep = o.points
        ? o.points.deep * Math.abs((((((t / TAU) * o.points.count) % 1) + 1) % 1) * 2 - 1) * ease(0.55, 1, k)
        : 0;
      return on(t, mix(high(t), low(t) - deep, k), 0.009 + fold(t, k) + 0.006 * k);
    },
    n = o.points ? 2 * o.points.count * Math.ceil(52 / o.points.count) : 110;
  const panel = new Panel(
    n,
    24,
    (u, v) => {
      const g = gap * (1 + 0.35 * v);
      return point(mix(g, TAU - g, u), v);
    },
    (_, v) => [(o.full ?? 0.1) * ease(0, 0.5, v), 0.03],
    gap ? undefined : (i, j) => [i % n, j],
  );
  for (let i = 0; i <= n; i++) panel.pinned.add(panel.id(i, 0));
  return { c, on, high, neck, head, panel };
}
/** What cloth can come to lie on: a net of points by direction, seen from inside. */
class Ground {
  p: number[] = [];
  t: number[] = [];
  /** Turns all the way round, from the lowest direction to the highest. */
  round(at: (t: number, e: number) => V, low: number, high: number, turns: number, rows: number) {
    this.net(turns, rows, (i, j) => at((i / turns) * TAU, mix(low, high, j / rows)));
  }
  net(n: number, m: number, at: (i: number, j: number) => V) {
    const from = this.p.length / 3;
    for (let j = 0; j <= m; j++) for (let i = 0; i <= n; i++) this.p.push(...at(i, j));
    for (let j = 0; j < m; j++)
      for (let i = 0; i < n; i++) {
        const a = from + j * (n + 1) + i,
          b = a + n + 1;
        this.t.push(a, a + 1, b + 1, a, b + 1, b);
      }
  }
}
/** A smooth line through points, by its share of the length. */
function curve(q: V[]) {
  const l: V[] = [],
    d = [0];
  for (let i = 0; i + 1 < q.length; i++) {
    const [a, b, c, e] = [q[Math.max(0, i - 1)], q[i], q[i + 1], q[Math.min(q.length - 1, i + 2)]];
    // tangents sized by the span, so uneven points do not overshoot
    const span = len(sub(c, b)),
      A = mul(sub(c, a), span / (len(sub(b, a)) + span || 1)),
      B = mul(sub(e, b), span / (len(sub(e, c)) + span || 1));
    for (let k = i ? 1 : 0; k <= 12; k++) {
      const t = k / 12,
        t2 = t * t,
        t3 = t2 * t;
      l.push(
        [0, 1, 2].map(
          x => (2 * t3 - 3 * t2 + 1) * b[x] + (t3 - 2 * t2 + t) * A[x] + (3 * t2 - 2 * t3) * c[x] + (t3 - t2) * B[x],
        ) as V,
      );
    }
  }
  for (let i = 1; i < l.length; i++) d.push(d[i - 1] + len(sub(l[i], l[i - 1])));
  return (s: number): V => {
    const x = s * d[d.length - 1];
    let i = 1;
    while (i < l.length - 1 && d[i] < x) i++;
    const k = clamp((x - d[i - 1]) / (d[i] - d[i - 1] || 1));
    return mix3(l[i - 1], l[i], k);
  };
}
/** A panel as it fell, with a lining where one is asked for, `deep` inside it towards its lower edge. */
function faces(s: Sheet, c: Panel, outer: number[], inner?: number[], deep = 0.005) {
  s.panel(c.n, c.m, outer, (u, v) => c.p[c.id(Math.round(u * c.n), Math.round(v * c.m))], true);
  if (!inner) return;
  s.panel(c.n, c.m, inner, (u, v) => {
    const i = Math.round(u * c.n),
      j = Math.round(v * c.m);
    // Inside is straight down at the crown seam, where the two sides meet.
    const side = Math.min(1, j / 3);
    return add(add(c.p[c.id(i, j)], c.out(i, j), -mix(0.005, deep, ease(0.5, 0.72, v)) * side), [0, 1, 0], -0.004 * (1 - side));
  });
}

/** A hood worn up, sewn to a cape. */
export async function hood(ctx: any, o: any) {
  const { c, on, high, neck, head, panel: flat } = cape(ctx, o),
    floor = new Ground(),
    // instead of a cape, `cowl` winds a scarf of slack cloth round the throat that sags this far down the chest
    panel = o.cowl
      ? rolls(on, high, [1.1, 3.9, 5.2], 0, t => {
          const front = ((1 + Math.cos(t)) / 2) ** 2;
          return { wide: o.cowl * mix(0.62, 1, front), full: mix(0.7, 1.25, front), stand: 0.012 };
        })
      : flat;
  floor.round((t, e) => on(t, e, 0), -0.7, 1.4, 96, 40);
  // The hood falls on the cape as that came to lie. One sewn straight to the neckline has none.
  const caped = o.cape !== false;
  if (caped) {
    await drape(ctx, panel, floor, 6e-4);
    floor.net(panel.n, panel.m, (i, j) => panel.p[panel.id(i, panel.m - j)]);
  }
  // The head it goes over, as a smooth block with room for hair.
  const skin = cloth(ctx.meshes["body.skin"]).p,
    lo = [9, 9, 9],
    hi = [-9, -9, -9];
  for (let i = 0; i < skin.length; i += 3)
    if (skin[i + 1] > head[1] + 0.03)
      for (let d = 0; d < 3; d++) {
        lo[d] = Math.min(lo[d], skin[i + d]);
        hi[d] = Math.max(hi[d], skin[i + d]);
      }
  const cy = hi[1] - 0.115,
    C: V = [0, cy, (lo[2] + hi[2]) / 2 - 0.012],
    rx = (hi[0] - lo[0]) / 2 + 0.012,
    rz = (hi[2] - lo[2]) / 2 + 0.01,
    ry = hi[1] - cy + 0.016,
    chin = head[1] - 0.015,
    wide = o.wide ?? 0.182,
    peak = o.peak ?? 0.03,
    gap = Math.max(0.01, o.gap ?? 0);
  /** Where the hood rests on the cape, this far out from the neck. */
  const rest = (a: number, x: number, zf: number, zb: number, lift: number): V => {
    const p: V = [x * Math.sin(a), 0, neck[2] + Math.cos(a) * (Math.cos(a) > 0 ? zf : zb)],
      t = Math.atan2(p[0], p[2] - c[2]),
      want = Math.hypot(p[0], p[2] - c[2]);
    let e = 1.2,
      q = on(t, e, lift);
    while (e > 0 && Math.hypot(q[0], q[2] - c[2]) < want) q = on(t, (e -= 0.01), lift);
    return [p[0], q[1], p[2]];
  };
  const ring = (a: number, x: number, y: number, zf: number, zb: number): V => [
    x * Math.sin(a),
    y,
    C[2] + Math.cos(a) * (Math.cos(a) > 0 ? zf : zb),
  ];
  const side = (q: number) => {
    // q 0 at the edge round the face, 1 down the middle of the back
    const a = (from: number) => mix(from, Math.PI, q),
      foot = rest(a(0.66), wide * 0.86, 0.12, 0.115, 0.032),
      up = rest(a(0.7), wide, 0.135, 0.135, 0.07),
      e = mix(0.8, 2.35, q),
      tail = ease(0.55, 1, q);
    return curve([
      [0, C[1] + (ry + 0.006) * Math.sin(e) + peak * 0.25 * tail, C[2] + (rz + 0.012) * Math.cos(e) - peak * tail],
      add(ring(a(0.5), rx * 0.86, cy + ry * 0.47, rz * 1.02, rz * 0.92), [0, 0, 1], -peak * 0.4 * tail),
      ring(a(0.8), rx + 0.01, cy - 0.01, rz + 0.026, rz + 0.02),
      ring(a(0.84), mix(rx, wide, 0.55), chin + 0.02, rz + 0.026, rz + 0.03),
      up,
      foot,
      on(mix(gap, Math.PI, q), high(mix(gap, Math.PI, q)) + 0.03, 0.017),
    ]);
  };
  const n = 64,
    m = 46,
    half = Array.from({ length: n / 2 + 1 }, (_, i) => side((2 * i) / n));
  const r = dice((o.seed ?? 3) + 20),
    w = [r() * 6, r() * 6, r() * 6];
  /** It is laid out in soft folds from the temples down, so that the slack has somewhere to go. */
  const fold = (u: number, v: number) =>
    0.009 *
    ease(0.25, 0.6, v) *
    (1 - ease(0.86, 0.97, v)) *
    (Math.sin(19 * u + w[0] + 2 * v) + 0.6 * Math.sin(33 * u + w[1] - 3 * v) + 0.4 * Math.sin(8 * u + 14 * v + w[2]));
  const shell = new Panel(
    n,
    m,
    (u, v) => {
      const i = Math.round(u * n);
      let p = half[Math.min(i, n - i)](v);
      if (i > n / 2) p = [-p[0], p[1], p[2]];
      p = add(p, unit([p[0], 0, p[2] - C[2]]), fold(u, v));
      const d: V = [(p[0] - C[0]) / rx, (p[1] - C[1]) / ry, (p[2] - C[2]) / rz],
        k = 1.09 / len(d);
      return k > 1 ? add(C, sub(p, C), k) : p;
    },
    (_, v) => {
      // none at the crown, which it hangs from, nor at the throat, where it is sewn on
      const k = ease(0.3, 0.65, v) * (1 - ease(0.8, 0.93, v));
      return [(o.slack ?? 0.2) * k, (o.long ?? 0.2) * k];
    },
    (i, j) => (j === 0 && i > n / 2 ? [n - i, 0] : [i, j]),
  );
  for (let i = 0; i <= n; i++) shell.pinned.add(shell.id(i, m));
  for (let i = n / 8; i < n / 2; i++) shell.pinned.add(shell.id(i, 0));
  floor.round(
    (t, e) => (d => [C[0] + d[0] * rx, C[1] + d[1] * ry, C[2] + d[2] * rz] as V)(dir(t, e)),
    -1.5,
    1.57,
    32,
    16,
  );
  await drape(ctx, shell, floor, 2e-3);
  // The bound edge does not crumple as the cloth behind it does, least of all where it turns in to the throat.
  for (let k = 0; k < 12; k++)
    for (let i = 0; i < 5; i++)
      for (let j = 1; j < m; j++)
        for (const x of [i, n - i]) {
          const beside = mul(add(shell.p[shell.id(x, j - 1)], shell.p[shell.id(x, j + 1)]), 0.5);
          shell.p[shell.id(x, j)] = mix3(shell.p[shell.id(x, j)], beside, 0.5 * (1 - i / 5));
        }
  const s = new Sheet();
  if (caped) faces(s, panel, [0.01, 0.01, 0.98, 0.42]);
  // on a cowl it folds sharply, and a lining close under it would come through
  faces(s, shell, [0.01, 0.44, 0.98, 0.35], [0.01, 0.8, 0.98, 0.15], o.cowl ? 0.012 : undefined);
  // The edge round the face, down one side and up the other: a rolled hem, or a band of another colour turned over it.
  // A band stops where the edge turns under at the shoulder.
  const end = o.rim ? Math.round(0.86 * m) : m,
    edge = (k: number): [number, (w: number) => number] => (k <= end ? [end - k, w => w] : [k - end, w => n - w]);
  // The peak runs out into an empty point that flops over to one side.
  const tail = new Sheet();
  if (o.tail) {
    const top = shell.p[shell.id(n / 2, 0)],
      to = o.lean ?? -0.4,
      bend = curve([
        add(top, [0, -0.045, 0.06]),
        add(top, [0, 0.004, -0.004]),
        add(top, [to * 0.25 * o.tail, 0.006, -0.42 * o.tail]),
        add(top, [to * 0.7 * o.tail, -0.34 * o.tail, -0.68 * o.tail]),
        add(top, [to * o.tail, -0.86 * o.tail, -0.72 * o.tail]),
      ]);
    tail.panel(
      16,
      20,
      [0.02, 0.02, 0.96, 0.96],
      (u, v) => {
        const a = unit(sub(bend(Math.min(1, v + 0.03)), bend(Math.max(0, v - 0.03)))),
          x = unit(cross([0, 1, 0.3], a)),
          y = cross(a, x),
          q = u * TAU,
          r = mix(0.056, 0.003, Math.pow(v, 0.75)) * (1 + 0.14 * Math.sin(3 * q + 9 * v) * Math.sin(Math.PI * v));
        return add(add(bend(v), x, Math.cos(q) * r * 0.72), y, Math.sin(q) * r);
      },
      true,
      null,
      (p, _, v) => sub(p, bend(v)),
    );
  }
  const band = o.rim ? new Sheet() : s,
    broad = o.rim ? 0.024 : 0.004,
    sides: [number, number][] = [
      [broad, -0.0065],
      [0, -0.0075],
      [-0.0035, -0.0025],
      [0, 0.003],
      [broad * 0.5, 0.0032],
      [broad, 0.0012],
    ];
  band.panel(sides.length - 1, 2 * end, o.rim ? [0.02, 0.02, 0.96, 0.96] : [0.01, 0.96, 0.98, 0.032], (u, v) => {
    const [j, col] = edge(Math.round(v * 2 * end)),
      [w, h] = sides[Math.round(u * (sides.length - 1))],
      p = shell.at(col(0), j),
      step = len(sub(shell.at(col(1), j), p)) || 0.01,
      i = col(Math.max(0, w) / step),
      q = shell.at(i, j);
    return add(add(q, unit(sub(shell.at(col(1), j), p)), Math.min(0, w)), shell.out(clamp(i, 0.6, n - 0.6), j), h);
  });
  tuck(ctx, C, rx, ry, rz, cy);
  const under = [ctx.meshes["body.skin"], ...tops(ctx)];
  wear(ctx, "garment.collar.hood", s, under, o.color);
  if (o.rim) wear(ctx, "garment.collar.rim", band, under, o.rim);
  if (o.tail) {
    wear(ctx, "garment.collar.tail", tail, under, o.color);
    turns(ctx, "garment.collar.tail", 0, neck, chin);
  }
  turns(ctx, "garment.collar.hood", caped ? panel.p.length : 0, neck, chin);
  if (o.rim) turns(ctx, "garment.collar.rim", 0, neck, chin);
}
/** Hair stays inside: strands behind the face are pressed under the cloth, and what lies at the back is left out. The scalp lies
 * close enough as it is, and pressed it would sink into the brow. */
function tuck(ctx: any, C: V, rx: number, ry: number, rz: number, cy: number) {
  const m = ctx.meshes["hair.main"];
  if (!m) return;
  const p = m.geometry.attributes.position,
    turn = (i: number) => Math.abs(turn0(Math.atan2(p.getX(i) - C[0], p.getZ(i) - C[2])));
  for (let i = 0; i < p.count; i++) {
    const q: V = [p.getX(i), p.getY(i), p.getZ(i)],
      t = Math.atan2(q[0] - C[0], q[2] - C[2]),
      k = clamp((q[1] - cy) / ry),
      round = q[1] > cy ? Math.pow(Math.max(0, 1 - k * k), 0.5) : 1,
      R = Math.hypot(Math.sin(t) * (rx - 0.02) * round, Math.cos(t) * (rz - 0.02) * round),
      h = Math.hypot(q[0] - C[0], q[2] - C[2]);
    if (h > R && !(turn(i) < 1.0 && q[1] < cy + 0.02)) {
      const g = Math.max(0.02, R / h);
      p.setXYZ(i, C[0] + (q[0] - C[0]) * g, Math.min(q[1], cy + ry - 0.022), C[2] + (q[2] - C[2]) * g);
    }
  }
  const I = m.geometry.index.array,
    keep: number[] = [];
  for (let i = 0; i < I.length; i += 3)
    if (![0, 1, 2].some(c => turn(I[i + c]) > 1.3)) keep.push(I[i], I[i + 1], I[i + 2]);
  m.geometry.setIndex(keep);
  p.needsUpdate = true;
  m.geometry.computeVertexNormals();
}
/** What goes round the head turns by height alone, from the chest through the neck to the head. Taking after the nearest skin
 * would part it between the jaw and the shoulder. */
function turns(ctx: any, name: string, from: number, neck: V, chin: number) {
  const { position, skinIndex, skinWeight } = ctx.meshes[name].geometry.attributes,
    k = skinIndex.itemSize,
    bones = ["spine_04", "neck_01", "head"].map(n => {
      const i = ctx.skin.skeleton.bones.findIndex((b: any) => b.name === n);
      if (i < 0) throw Error("no bone " + n);
      return i;
    });
  for (let i = from; i < position.count; i++) {
    const y = position.getY(i),
      up = ease(neck[1] - 0.01, neck[1] + 0.07, y),
      top = ease(neck[1] + 0.03, chin + 0.06, y);
    for (let c = 0; c < k; c++) {
      skinIndex.array[i * k + c] = bones[c] ?? 0;
      skinWeight.array[i * k + c] = [1 - up, up * (1 - top), up * top][c] ?? 0;
    }
  }
}

/** A loose band of cloth round the neck, sunk into three folds one below the other. It is pinned along both edges, so no edge
 * stands off. By turn: how far down it reaches in radians, how full its folds are, and how high it stands at the neck. */
function rolls(
  on: (t: number, e: number, lift: number) => V,
  high: (t: number) => number,
  w: number[],
  gap: number,
  shape: (t: number) => { wide: number; full: number; stand: number },
) {
  const n = 88,
    turn = (u: number) => mix(gap, TAU - gap, u),
    lines = Array.from({ length: n + 1 }, (_, i) => {
      const t = turn((i % n) / n + (gap && i === n ? 1 : 0)),
        { wide, full, stand } = shape(t),
        foot = on(t, high(t) + 0.02, 0.012),
        q: V[] = [foot, add(add(foot, dir(t, 0), 0.02), [0, 1, 0], stand)];
      for (let k = 1; k <= 3; k++) {
        const x = (k - 0.35 + 0.18 * Math.sin(2 * t + w[k - 1])) / 3.4;
        q.push(
          on(t, high(t) - wide * x, 0.012),
          on(t, high(t) - wide * (x + 0.15), 0.017 + full * (0.013 + 0.005 * Math.sin(3 * t + w[k - 1]))),
        );
      }
      return curve([...q, on(t, high(t) - wide * 1.08, 0.013)]);
    }),
    band = new Panel(
      n,
      28,
      (u, v) => lines[Math.round(u * n)](v),
      (_, v) => [0.02, 0.16 * ease(0, 0.2, v) * (1 - ease(0.85, 1, v))],
      gap ? undefined : (i, j) => [i % n, j],
    );
  for (let i = 0; i <= n; i++) for (const j of [0, band.m]) band.pinned.add(band.id(i, j));
  return band;
}

/** A cape with its hood thrown back: a wide loose band round the neck that has sunk into folds one behind the other. With
 * `scarf` the band is all there is. */
export async function mantle(ctx: any, o: any) {
  const { panel, on, high } = cape(ctx, o),
    floor = new Ground(),
    r = dice((o.seed ?? 3) + 8),
    w = [r() * 6, r() * 6, r() * 6];
  floor.round((t, e) => on(t, e, 0), -0.7, 1.4, 96, 40);
  await drape(ctx, panel, floor, 6e-4);
  floor.net(panel.n, panel.m, (i, j) => panel.p[panel.id(i, panel.m - j)]);
  const band = rolls(on, high, w, o.gap ? 0.12 : 0, t => {
    const near = ease(0, 0.5, Math.abs(turn0(t)));
    return { wide: (o.cowl ?? 1) * mix(0.2, 0.52, near), full: near, stand: mix(0.012, 0.042, near) + 0.006 * ((1 - Math.cos(t)) / 2) };
  });
  await drape(ctx, band, floor, 1.5e-3);
  const s = new Sheet();
  if (!o.scarf) faces(s, panel, [0.01, 0.01, 0.98, 0.52]);
  faces(s, band, [0.01, 0.54, 0.98, 0.45]);
  wear(ctx, "garment.collar.mantle", s, [ctx.meshes["body.skin"], ...tops(ctx)], o.color);
}
