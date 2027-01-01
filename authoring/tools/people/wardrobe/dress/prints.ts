// Patterned cloth. A pattern is laid in the figure's own measure (round the body, up from the hem, along the sleeve or the
// leg), so it meets itself behind and stays true on any body and any cut.
import { type V, clamp, cloth, dot, ease, joint, mix, sub } from "./shapes";
import { noise } from "./cut";
const TAU = 2 * Math.PI,
  turnOf = (x: number, z: number) => Math.atan2(x, z),
  /** 0 at the foot of each tooth, 1 at its tip */
  tooth = (t: number, count: number) => 1 - Math.abs((((((t / TAU) * count) % 1) + 1) % 1) * 2 - 1),
  odd = (x: number) => (Math.floor(x) & 1) === 1;
/** Where a place on the cloth is: its turn round the body or limb, metres above the hem and the belt, share of the sleeve. */
interface Place {
  p: V;
  t: number;
  up: number;
  rise: number;
  sleeve: boolean;
  along: number;
  v: number;
}
type Ink = "color" | "second" | null;
/** Each pattern says which of its two dyes a place takes, or neither; scales also how light they are there. */
const KINDS: Record<string, (q: Place, o: any, ctx: any) => Ink | [Ink, number]> = {
  plain: () => "color",
  stripes: (q, o) => (odd((q.t / TAU) * o.count * 2 + 40.5) ? "color" : o.second ? "second" : null),
  hoops: (q, o) => (odd(q.p[1] / o.size) ? "color" : o.second ? "second" : null),
  checks: (q, o) =>
    odd((q.t / TAU) * o.count * 2 + 40) !== odd(q.up / o.size + 40) ? "color" : o.second ? "second" : null,
  plaid: (q, o) => {
    const x = (((q.t / TAU) * o.count) % 1) + 1,
      y = q.up / o.size + 1,
      line = (f: number) => {
        const k = f % 1;
        return Math.abs(k - 0.5) < 0.05 || Math.abs(k - 0.64) < 0.02 || Math.abs(k - 0.36) < 0.02;
      },
      band = (f: number) => (f + 0.25) % 1 < 0.42;
    if (line(x) || line(y)) return "color";
    return o.second && band(x) && band(y) ? "second" : null;
  },
  /** rows of overlapping pointed scales in the second dye, each dark at its root under the row above and bright at its lip */
  scales: (q, o, ctx) => {
    const wide = TAU / o.count,
      y = q.p[1] / o.size + 400,
      row = Math.floor(y),
      x = q.t / wide + (row & 1 ? 0.5 : 0) + 400,
      dx = (x - Math.floor(x)) * 2 - 1,
      // how far down this scale its pointed end comes here
      end = Math.pow(Math.abs(dx), 1.35),
      h = y - row - 0.62 * end,
      worn = 0.85 + 0.3 * noise(Math.floor(x) * 3.1, row * 2.7, 0.5, 8);
    if (h < 0 || Math.abs(dx) > 0.93) return null;
    return ["second", worn * (h < 0.13 ? 1.3 : mix(0.95, 0.3, ease(0.1, 0.85, h)) * (1 + 0.35 * Math.exp(-(((dx + 0.25) / 0.22) ** 2))))];
  },
  /** rivets in rows all over, `size` apart, each with the shadow it throws in the second dye */
  studs: (q, o) => {
    const wide = TAU / o.count,
      y = q.p[1] / o.size + 400,
      x = q.t / wide + 400.5,
      dx = (x - Math.floor(x) - 0.5) * wide * 0.16,
      dy = (y - Math.floor(y) - 0.5) * o.size;
    if (Math.hypot(dx, dy) < 0.0062) return ["color", 1 + 0.5 * clamp((dy - 0.5 * dx) / 0.005, -1, 1)];
    return Math.hypot(dx, dy + 0.0035) < 0.0078 ? "second" : null;
  },
  /** teeth standing on the hem */
  points: (q, o) => (q.up < (o.at ?? 0) + o.deep * tooth(q.t, o.count) ? "color" : null),
  zigzag: (q, o) => (Math.abs(q.up - o.at - o.deep * tooth(q.t, o.count)) < o.wide / 2 ? "color" : null),
  /** tongues of fire that lean and curl as they rise from the hem */
  flames: (q, o) => {
    const h = (q.up - o.at) / o.deep;
    if (h < 0) return "color";
    const s = (q.t / TAU) * o.count + 0.2 * Math.sin(3.6 * h) + 0.06 * Math.sin(3 * q.t),
      n = Math.floor(s),
      tall = 0.62 + 0.38 * noise(n * 3.7 + 9, 0.5, 0.5, 4),
      k = h / tall;
    return k < 1 && Math.abs(s - n - 0.5) < 0.5 * Math.pow(1 - k, 0.8) * (1 - 0.35 * Math.sin(Math.PI * k))
      ? "color"
      : null;
  },
  /** below a line that rises from the front to both sides: an overskirt cut to a point */
  vee: (q, o) => (q.up < Math.min(o.most, o.at + (o.slope * Math.abs(q.t)) / Math.PI) ? "color" : null),
  /** a bodice over a shirt: scooped in front, on two shoulder straps, with a panel down its middle in the second dye */
  bodice: (q, o, ctx) => {
    if (q.sleeve) return null;
    const x = Math.abs(q.p[0]),
      sh = joint(ctx, "upperarm_l"),
      front = q.p[2] > sh[2],
      top = sh[1] - (front ? (o.scoop ?? 0.085) - 0.05 * ease(0.04, 0.12, x) : 0.03),
      strap = x > (o.strap ?? 0.088) && x < (o.strap ?? 0.088) + 0.05;
    if (q.p[1] > top && !strap) return null;
    return o.second && front && x < (o.panel ?? 0.05) * (0.75 + 0.5 * ease(0, 0.2, q.rise)) ? "second" : "color";
  },
  /** `count` seams a side that stand close at the belt and spread over the chest and the hips */
  seams: (q, o) => {
    if (q.sleeve) return null;
    const t = Math.min(Math.abs(q.t), Math.PI - Math.abs(q.t)),
      far = 0.55 + 1.5 * Math.max(0, q.rise) + 0.9 * Math.max(0, -q.rise);
    for (let k = 1; k <= o.count; k++) if (Math.abs(t - o.step * k * far) * 0.14 < o.wide / 2) return "color";
    return null;
  },
  /** the outer edge of a hood's or mantle's cape: a strip of its texture, over body and sleeves alike */
  edge: (q, o) => (q.v > o.strip[0] && q.v < o.strip[1] ? "color" : null),
};
/** The dye at a place on a patterned garment, or nothing where the plain cloth shows. Later layers lie over earlier ones. */
export function pattern(ctx: any, m: any, layers: any[], rgb: (dye: string) => number[]) {
  const { axis, y0, arms } = ctx.cut,
    legs = ["l", "r"].map(s => ["thigh_", "calf_", "foot_"].map(b => joint(ctx, b + s))),
    hose = m.name === "garment.hose",
    y = Array.from(cloth(m).p).filter((_, i) => i % 3 === 1);
  let hem = 9;
  for (const q of y) hem = Math.min(hem, q);
  for (const l of layers) if (!KINDS[l.kind]) throw Error("no pattern " + l.kind);
  const inks = layers.map(l => ({ color: rgb(l.color), second: l.second && rgb(l.second) }));
  const where = (p: V, arm: number, v: number): Place => {
    const q: Place = {
      p,
      t: turnOf(p[0] - axis[0], p[2] - axis[2]),
      up: p[1] - hem,
      rise: p[1] - y0,
      sleeve: arm > 0.5,
      along: 0,
      v,
    };
    if (hose) {
      const [hip, knee, foot] = legs[p[0] > 0 ? 0 : 1],
        [a, b] = p[1] > knee[1] ? [hip, knee] : [knee, foot],
        k = clamp((a[1] - p[1]) / (a[1] - b[1]));
      q.t = turnOf(p[0] - a[0] - (b[0] - a[0]) * k, p[2] - a[2] - (b[2] - a[2]) * k);
    } else if (q.sleeve) {
      const A = arms[p[0] > 0 ? 0 : 1],
        s = dot(sub(p, A.F1.c), A.F1.a),
        F = s > A.L1 ? A.F2 : A.F1,
        d = sub(p, F.c);
      q.t = Math.atan2(dot(d, F.v), dot(d, F.u));
      q.along = s > A.L1 ? 0.5 + (0.5 * dot(d, F.a)) / A.L2 : (0.5 * s) / A.L1;
    }
    return q;
  };
  return (p: V, arm: number, v: number): number[] | null => {
    // a hand laid it: its lines waver by a millimetre or two
    const k = 0.004,
      w: V = [0, 1, 2].map(d => p[d] + k * (noise(p[0] * 60, p[1] * 60, p[2] * 60, 30 + d) - 0.5)) as V,
      q = where(w, arm, v);
    let out: number[] | null = null;
    layers.forEach((o, i) => {
      if (o.on && (o.on === "sleeves") !== q.sleeve) return;
      if (o.side && (o.side === "left") !== q.p[0] > 0) return;
      // what is measured from the belt is about the body, what is measured along the arm about the sleeves
      const belted = o.above !== undefined || o.below !== undefined;
      if (
        q.sleeve
          ? belted || q.along < (o.from ?? -9) || q.along > (o.to ?? 9)
          : q.rise < (o.above ?? -9) || q.rise > (o.below ?? 9)
      )
        return;
      const ink = KINDS[o.kind](q, o, ctx),
        [dye, k] = Array.isArray(ink) ? ink : [ink, 1];
      if (dye) out = (inks[i][dye] as number[]).map(c => Math.min(1, c * k));
    });
    return out;
  };
}
