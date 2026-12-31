// The parts of a costume that are sewn on: a turned-down collar, a buckle, a laced opening, and the painted eye.
import { Color } from "three";
import {
  V,
  Sheet,
  add,
  clear,
  cloth,
  cross,
  ease,
  joint,
  mix,
  mul,
  neckline,
  sub,
  unit,
  upright,
  wear,
} from "./shapes";
const TAU = 2 * Math.PI;
/** A turned-down collar on a stand. `fall` and `out` give the flap by angle from the front. */
export function collar(
  ctx: any,
  name: string,
  on: any,
  o: {
    from: number;
    stand: (a: number) => number;
    lean: number;
    fall: (a: number) => number;
    slope: (a: number) => number;
    thick: number;
    gap: number;
    color: string;
    far?: number;
    low?: number;
    inset?: number;
    wing?: number;
  },
) {
  const n = joint(ctx, "neck_01"),
    f = upright([0, n[1], n[2] + 0.012]),
    edge = neckline(on, f, o.far ?? 0.14, 72, o.low ?? -0.2),
    s = new Sheet(),
    N = 60;
  const turn = (u: number) => mix(o.from, TAU - o.from, u),
    off = (t: number) => Math.min(t, TAU - t);
  const point = (u: number, k: number): V => {
    const t = turn(u),
      a = off(t),
      e = edge(t),
      d: V = [Math.sin(t), 0, Math.cos(t)],
      h = o.stand(a),
      open = (o.wing ?? 0) * Math.exp(-(((a - o.from) / 0.55) ** 2)),
      wa = mix(a, 1.5, open),
      sd = t > Math.PI ? -1 : 1,
      fd: V = [sd * Math.sin(wa), 0, Math.cos(wa)],
      fold = add(add(e, [0, 1, 0], h), d, o.lean * h - (o.inset ?? 0));
    if (k <= 1) return add(add(e, d, -0.002 - (o.inset ?? 0)), sub(fold, add(e, d, -(o.inset ?? 0))), k);
    const q = k - 1,
      sl = o.slope(a),
      L = o.fall(a),
      bend = 0.006 * Math.sin((Math.PI * Math.min(1, q * 4)) / 2);
    return add(
      add(
        add(fold, fd, L * q * Math.cos(sl) + bend),
        [0, -1, 0],
        L * q * Math.sin(sl) - 0.0016 * Math.sin(Math.PI * Math.min(1, q * 5)),
      ),
      d,
      0.003 * Math.sin(3 * t) * q,
    );
  };
  const ks = [0, 0.35, 0.7, 0.93, 1, 1.08, 1.2, 1.4, 1.65, 1.88, 2];
  s.panel(
    N,
    ks.length - 1,
    [0.01, 0.01, 0.98, 0.6],
    (u, v) => point(u, ks[Math.round(v * (ks.length - 1))]),
    false,
    null,
    (p, u, v) => (v > 0.5 ? [Math.sin(turn(u)) * 0.6, 1, Math.cos(turn(u)) * 0.6] : null),
  );
  const flapFrom = s.p.length;
  s.panel(
    N,
    6,
    [0.01, 0.63, 0.98, 0.35],
    (u, v) => {
      const k = 2 - v * 1;
      const p = point(u, k),
        d: V = [Math.sin(turn(u)), 0, Math.cos(turn(u))];
      return add(p, [d[0] * -0.35, -1, d[2] * -0.35], v === 0 ? 0 : o.thick);
    },
    false,
    null,
    (p, u, v) => [-Math.sin(turn(u)) * 0.6, -1, -Math.cos(turn(u)) * 0.6],
  );
  clear(s, on, o.gap, 0.05, 3);
  wear(ctx, name, s, [on], o.color);
  void flapFrom;
}

export function buckle(s: Sheet, p: V, out: V, up: V, w: number, h: number, r: number, box: number[], pin = true) {
  const side = unit(cross(up, out)),
    pts: V[] = [];
  for (let i = 0; i <= 24; i++) {
    const a = (i / 24) * TAU,
      x = Math.cos(a),
      y = Math.sin(a),
      k = 1 / Math.pow(Math.abs(x) ** 5 + Math.abs(y) ** 5, 1 / 5);
    pts.push(add(add(add(p, side, (x * k * w) / 2), up, (y * k * h) / 2), out, 0.003));
  }
  s.tube(pts, r, 6, box, null, true);
  if (pin)
    s.tube(
      [add(add(p, side, -w / 2), out, 0.004), add(p, out, 0.007), add(add(p, side, w / 2 + 0.003), out, 0.0045)],
      r * 0.7,
      5,
      [box[0], box[1] + box[3] * 1.05, box[2], box[3] * 0.4],
    );
}

/** Leather thong laced across an open neck, tied, with two loose ends. */
export function lacing(ctx: any, shirt: any, ys: number[]) {
  const s = new Sheet(),
    { p } = cloth(shirt),
    n = ys.length;
  const edge = (y: number, side: number): V => {
    let b: V = [side * 0.05, y, 0],
      best = Infinity;
    for (let i = 0; i < p.length; i += 3) {
      if (Math.abs(p[i + 1] - y) > 0.006 || p[i] * side < 0.0 || p[i + 2] < 0.02) continue;
      if (Math.abs(p[i]) < best) {
        best = Math.abs(p[i]);
        b = [p[i], p[i + 1], p[i + 2]];
      }
    }
    return add(b, [side * 0.006, 0, 0.004]);
  };
  const L = ys.map(y => edge(y, 1)),
    R = ys.map(y => edge(y, -1));
  let c = 0;
  const box = () => [0.02 + (c % 5) * 0.196, 0.02 + Math.floor(c++ / 5) * 0.24, 0.18, 0.22];
  const line = (a: V, b: V, sag = 0.004) =>
    s.tube(
      Array.from({ length: 7 }, (_, i) => {
        const t = i / 6;
        return add(add(mul(a, 1 - t), b, t), [0, -sag * 4 * t * (1 - t), 0.004 + 0.006 * 4 * t * (1 - t)]);
      }),
      0.0021,
      5,
      box(),
    );
  for (let i = 0; i < n; i++) {
    if (i + 1 < n) {
      line(L[i], R[i + 1]);
      line(R[i], L[i + 1]);
    } else line(L[i], R[i], 0.002);
  }
  const k = add(mul(add(L[n - 1], R[n - 1]), 0.5), [0, -0.004, 0.01]);
  for (const [dx, l] of [
    [-0.01, 0.11],
    [0.013, 0.085],
  ])
    s.tube(
      Array.from({ length: 10 }, (_, i) => {
        const t = i / 9;
        return add(k, [dx * Math.sin(t * 2.2) + 0.004 * Math.sin(9 * t), -l * t, 0.004 + 0.006 * Math.sin(3 * t)]);
      }),
      0.0019,
      5,
      box(),
    );
  for (const sd of [1, -1])
    s.tube(
      Array.from({ length: 13 }, (_, i) => {
        const a = (i / 12) * TAU;
        return add(k, [
          sd * 0.0145 * (1 - Math.cos(a)),
          -0.007 * (1 - Math.cos(a)) + 0.0095 * Math.sin(a),
          0.004 + 0.003 * Math.sin(a / 2),
        ]);
      }),
      0.0021,
      5,
      box(),
    );
  clear(s, shirt, 0.0025, 0.012, 2);
  wear(ctx, "garment.strap.laces", s, [shirt], "#80563f");
}

/** Give the eyes the splat's colours: a dark iris under a heavy lid, a dull white. */
export function paintEyes(skin: any, iris: string, white: string) {
  const i = new Color(iris),
    w = new Color(white);
  skin.traverse((m: any) => {
    if (!/^eye(Left|Right)/.test(m.name)) return;
    const p = m.geometry.attributes.position,
      col = m.geometry.attributes.color,
      n = p.count;
    let c: V = [0, 0, 0];
    const lo = [9, 9, 9],
      hi = [-9, -9, -9];
    for (let k = 0; k < n; k++)
      [p.getX(k), p.getY(k), p.getZ(k)].forEach((v, d) => {
        lo[d] = Math.min(lo[d], v);
        hi[d] = Math.max(hi[d], v);
      });
    c = [(lo[0] + hi[0]) / 2, (lo[1] + hi[1]) / 2, (lo[2] + hi[2]) / 2];
    const R = (hi[1] - lo[1]) / 2;
    for (let k = 0; k < n; k++) {
      const d = sub([p.getX(k), p.getY(k), p.getZ(k)], c),
        off = Math.hypot(d[0], d[1]) / R,
        front = d[2] > 0,
        up = d[1] / R,
        shade = (1 - 0.55 * ease(0.12, 0.42, up)) * (1 - 0.35 * ease(0.45, 0.85, Math.abs(d[0]) / R));
      const q = !front
        ? w.clone()
        : off < 0.17
          ? new Color(0.006, 0.005, 0.005)
          : off < 0.4
            ? i.clone().multiplyScalar(off > 0.34 ? 0.4 : 0.75 + 0.9 * ease(0.2, -0.25, up))
            : w.clone();
      col.setXYZ(k, q.r * shade, q.g * shade, q.b * shade);
    }
    col.needsUpdate = true;
  });
}
