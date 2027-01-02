// What makes a head an orc's, moved on the face before anything is fitted to it. In the head's own millimetres, Y up, facing +Z.
import { type V, add, ease, mix, sub, unit } from "./shapes";
/** `bite` pushes the lower jaw forward and `jaw` widens it, `brow` hangs a bar of bone over both eyes, and `ears` draws each ear out
 * to a point that far beyond its own tip, along `lean` (out, up, ahead), once it is `lobe` times as large.
 * `nose` draws the nose back into the face. */
export function race(points: Float32Array, head: any, o: any) {
  const a = head.anatomy,
    of = (i: number): V => [points[3 * i], points[3 * i + 1], points[3 * i + 2]],
    middle = (l: number[]) => l.reduce((s, i) => add(s, of(i), 1 / l.length), [0, 0, 0] as V),
    mouth = middle(a.seal),
    eyes: V[] = a.eyes.map((e: any) => of(e.joint)),
    eye = (eyes[0][1] + eyes[1][1]) / 2,
    lean = o.lean ?? [0.85, 0.62, -0.5],
    lobe = o.lobe ?? 1,
    ears = a.earTips.map((tip: number, k: number) => {
      const r = of(a.earRoots[k]),
        t = add(r, sub(of(tip), r), lobe),
        side = Math.sign(t[0]);
      return { r, t, side, to: add(t, unit([side * lean[0], lean[1], lean[2]]), o.ears ?? 0) };
    });
  for (let i = 0; i < points.length / 3; i++) {
    let p = of(i);
    const wide = Math.abs(p[0]);
    if (o.ears && i >= head.offset && i < head.offset + head.count) {
      const w = a.earWeights[i - head.offset] / 255,
        e = ears.find((q: any) => q.side * p[0] > 0);
      if (w && e) {
        p = add(p, sub(p, e.r), w * (lobe - 1));
        const up = ease(-0.15, 1, (p[1] - e.r[1]) / (e.t[1] - e.r[1]));
        p = add(p, sub(e.to, p), w * up ** 2.4);
      }
    }
    // the lips part sharply, and the cheeks beside them swell slowly
    const soft = mix(5, 34, ease(20, 44, wide)),
      low = ease(mouth[1] + soft, mouth[1] - soft, p[1]) * ease(mouth[2] - 85, mouth[2] - 20, p[2]) * ease(mouth[1] - 95, mouth[1] - 45, p[1]);
    p[2] += (o.bite ?? 0) * low;
    p[0] *= 1 + (o.jaw ?? 0) * low * ease(8, 40, wide);
    const bar = Math.exp(-(((p[1] - eye - 21) / 11) ** 2)) * ease(eye + 8, eye + 17, p[1]) * ease(62, 34, wide) * ease(eyes[0][2] - 12, eyes[0][2] + 12, p[2]);
    p[2] += (o.brow ?? 0) * bar;
    p[1] -= 0.35 * (o.brow ?? 0) * bar * mix(1, 0.4, ease(0, 30, wide));
    if (o.nose) {
      const mid = eye * 0.42 + mouth[1] * 0.58;
      p[2] -= o.nose * Math.exp(-((wide / 15) ** 2) - ((p[1] - mid) / 15) ** 2) * ease(mouth[2] - 14, mouth[2] + 6, p[2]);
    }
    points.set(p, 3 * i);
  }
  return points;
}
