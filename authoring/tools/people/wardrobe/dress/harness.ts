// What an orc wears on bare skin: straps crossed over the chest, and bones on a cord. All in rest-pose metres.
import { type Frame, type V, Near, Sheet, add, at, clamp, cloth, cross, ease, frame, joint, mix, reach, sub, unit, upright, wear } from "./shapes";
import { horn, through } from "./adorn";
import { tops } from "./hood";
import { trunk } from "./pieces";
const TAU = 2 * Math.PI,
  skinOf = (ctx: any) => ctx.meshes["body.skin"];
/** Lays the shirt the dresser needs on the skin itself, so that whatever goes over it lies there too. dress.ts takes it off at the end. */
export function bared(ctx: any) {
  const { position: P, normal: N } = skinOf(ctx).geometry.attributes,
    near = new Near(P.array);
  for (const m of tops(ctx)) {
    const q = m.geometry.attributes.position;
    for (let i = 0; i < q.count; i++) {
      const v = near.find([q.getX(i), q.getY(i), q.getZ(i)]);
      q.setXYZ(i, P.getX(v) + 0.001 * N.getX(v), P.getY(v) + 0.001 * N.getY(v), P.getZ(v) + 0.001 * N.getZ(v));
    }
    m.geometry.computeVertexNormals();
  }
}
/** Two straps crossed from each shoulder to the other hip, with an iron boss where they meet in front, or the `only` one. */
export function straps(ctx: any, o: any) {
  const s = new Sheet(),
    iron = new Sheet(),
    { axis, y0, half } = ctx.cut,
    on = [skinOf(ctx), ...tops(ctx)],
    body = on.map(m => cloth(trunk(ctx, m))),
    arm = joint(ctx, "upperarm_l"),
    wide = (o.wide ?? 0.036) / 2,
    thick = 0.0045;
  let meet: V = [0, 0, -9];
  for (const e of o.only ? [o.only === "left" ? 1 : -1] : [-1, 1]) {
    const top: V = [e * 0.62 * arm[0], arm[1] + 0.03, axis[2]],
      low: V = [-e * 0.15, y0 + half, axis[2]],
      c = add(low, sub(top, low), 0.5),
      f = frame(c, cross(sub(top, low), [0, 0, e])),
      out = reach(body, f, -wide - 0.006, wide + 0.006, 0.42, 6, 96),
      // drawn taut: it bridges every hollow
      taut = [-wide, 0, wide].map(d => {
        const r = Array.from({ length: 96 }, (_, b) => out((b / 96) * TAU, d)),
          far = Array.from({ length: 96 }, (_, a) => Math.max(...r.map((x, b) => x * Math.cos(((a - b) / 96) * TAU))));
        return (t: number) => Math.min(...far.map((h, a) => [h, Math.cos(t - (a / 96) * TAU)]).filter(q => q[1] > 0.3).map(q => q[0] / q[1]));
      }),
      lies = (t: number, q: number) => (q < 0 ? mix(taut[1](t), taut[0](t), -q) : mix(taut[1](t), taut[2](t), q)) + 0.001 + (e > 0 ? 0.0035 * Math.exp(-((Math.abs(at(f, t, 0.15, 0)[0]) / 0.05) ** 2)) : 0),
      row =
        (q: number, h: number) =>
        (t: number): [number, number] => [q * wide, lies(t, q) + h * thick];
    s.ring(f, 120, [row(-1, -0.6), row(-1, 0.5), row(-0.88, 1), row(0, 1), row(0.88, 1), row(1, 0.5), row(1, -0.6)], [0.01, e > 0 ? 0.01 : 0.5, 0.98, 0.46], true);
    for (let t = -1.4; t < 1.4; t += 0.01) {
      const p = at(f, t, lies(t, 0) + thick, 0);
      if (Math.abs(p[0]) < 0.004 && p[2] > meet[2]) meet = p;
    }
  }
  wear(ctx, "garment.strap.harness", s, on, o.color);
  if (o.only) return;
  const size = o.boss ?? 0.03;
  iron.lathe(frame(meet, [0, 0.12, 1], [0, 1, 0]), 22, [[-0.006, size, size], [0.002, size, size], [0.005, size * 0.94, size * 0.94], [0.005, size * 0.72, size * 0.72], [0.013, size * 0.5, size * 0.5], [0.017, size * 0.2, size * 0.2], [0.0175, 0.0004, 0.0004]], [0.01, 0.01, 0.98, 0.98]);
  wear(ctx, "garment.plate.boss", iron, on, o.metal ?? "#484a51");
}
/** A beast's skull, `size` metres high, hung by its crown at `p` and facing `out`. Its eyes are holes of the dark sheet. */
function skull(bone: Sheet, dark: Sheet, p: V, out: V, size: number, box: number[]) {
  const f: Frame = frame(p, [0, -1, 0], out),
    k = size,
    [x, y, w, h] = box;
  // a broad brow, wide cheekbones under the eyes, then drawn in to a muzzle
  const surface = (q: number, v: number, off = 0): V => {
    const front = Math.max(0, Math.cos(q)),
      r = k * (mix(0.36, 0.17, ease(0.42, 0.8, v)) + 0.03 * Math.sin(q) ** 2 * Math.exp(-(((v - 0.58) / 0.07) ** 2))) * Math.sqrt(Math.max(0.0004, 1 - (2 * clamp(v, 0, 0.5) - 1) ** 4)) * Math.sqrt(Math.max(0.0004, 1 - clamp((v - 0.86) / 0.14) ** 2)),
      brow = 0.035 * k * front * Math.exp(-(((v - 0.33) / 0.09) ** 2));
    return add(add(add(p, f.a, k * v), f.u, Math.cos(q) * (r * mix(0.72, 1.25, ease(0.3, 0.8, v)) + off) + brow + 0.2 * k), f.v, Math.sin(q) * (r + off));
  };
  bone.panel(
    28,
    26,
    [x, y, w, h * 0.7],
    (u, v) => surface(u * TAU, v),
    false,
    null,
    (c, _, v) => sub(c, add(add(p, f.a, k * v), f.u, 0.2 * k)),
  );
  for (const e of [-1, 1]) {
    for (const [q, v, long, wide, lean, j] of [[0.6, 0.5, 0.105, 0.115, 0.5, 0], [0.26, 0.74, 0.06, 0.034, -0.3, 1]])
      dark.lathe(frame(surface(e * q, v), unit(sub(surface(e * q, v, 0.01), surface(e * q, v))), add(f.a, f.v, e * lean)), 12, [[-0.05 * k, long * k, wide * k], [0.012 * k, long * k, wide * k], [0.016 * k, 0.0003, 0.0003]], [e > 0 ? 0.51 : 0.01, 0.01 + 0.5 * j, 0.48, 0.48]);
    for (const i of [0, 1]) {
      const q = e * (0.28 + 0.62 * i);
      horn(bone, through([surface(q, 0.9), surface(q, 0.99, 0.02 * k), add(surface(q, 1, 0.03 * k), f.a, 0.1 * k)]), v => 0.03 * k * (1 - 0.8 * v), [x + w * 0.5 * i, y + h * 0.985, w * 0.4, h * 0.012], 8);
    }
    // and a tusk either side of the muzzle
    const root = add(add(add(p, f.a, 0.82 * k), f.v, e * 0.13 * k), f.u, 0.3 * k);
    horn(
      bone,
      through([root, add(add(root, f.v, e * 0.1 * k), f.a, 0.12 * k), add(add(add(root, f.v, e * 0.17 * k), f.a, 0.24 * k), f.u, 0.06 * k), add(add(add(root, f.v, e * 0.11 * k), f.a, 0.36 * k), f.u, 0.13 * k)]),
      v => 0.055 * k * Math.pow(Math.max(0.01, 1 - v), 0.7),
      [x + (e > 0 ? w * 0.5 : 0), y + h * 0.72, w * 0.48, h * 0.26],
      12,
    );
  }
}
/** Teeth on a cord round the neck with a small skull among them, and a greater skull at the `belt`, that many metres high. */
export function bones(ctx: any, o: any) {
  const ivory = new Sheet(),
    cord = new Sheet(),
    dark = new Sheet(),
    on = [skinOf(ctx), ...tops(ctx)],
    neck = joint(ctx, "neck_01"),
    { axis, y0 } = ctx.cut,
    f = upright([0, 0, neck[2]]),
    drop = o.drop ?? 0.17,
    out = reach(on.map(m => cloth(trunk(ctx, m))), f, neck[1] - drop - 0.12, neck[1] + 0.06, 0.34, 30, 72),
    y = (t: number) => neck[1] + 0.022 - drop * ((1 + Math.cos(t)) / 2) ** 2.2,
    lies = (t: number, h = 0.004) => at(f, t, out(t, y(t)) + h, y(t));
  cord.tube(Array.from({ length: 73 }, (_, i) => lies((i / 72) * TAU)), 0.0032, 7, [0.01, 0.01, 0.98, 0.3], null, true);
  const n = o.teeth ?? 4;
  for (const e of [-1, 1])
    for (let i = 0; i < n; i++) {
      const t = e * (0.24 + 0.2 * i),
        long = mix(0.075, 0.04, i / Math.max(1, n - 1)),
        p = lies(t, 0.006),
        down = (d: number, a: number): V => at(f, t + a, out(t + a, p[1] - d) + 0.007, p[1] - d);
      horn(ivory, through([add(p, [0, 1, 0], 0.006), down(0.3 * long, 0.03 * e), down(0.7 * long, 0.02 * e), down(long, -0.06 * e)]), v => mix(0.0078, 0.0006, v ** 1.3), [0.01 + 0.12 * (i + (e > 0 ? 4 : 0)), 0.72, 0.1, 0.26], 12);
      cord.lathe(frame(add(p, [0, 1, 0], -0.001), [0, 1, 0]), 8, [[-0.006, 0.0066, 0.0066], [0.006, 0.0066, 0.0066]], [0.01 + 0.12 * (i + (e > 0 ? 4 : 0)), 0.4, 0.1, 0.2]);
    }
  const p = lies(0, 0.002);
  skull(ivory, dark, add(p, [0, 1, 0], 0.004), [0, 0.1, 1], o.size ?? 0.062, [0.01, 0.01, 0.47, 0.68]);
  if (o.belt) {
    const g = upright(axis),
      r = reach([...on, ...Object.values(ctx.meshes).filter((m: any) => /belt|tails/.test(m.name))].map((m: any) => cloth(trunk(ctx, m))), g, y0 - o.belt, y0 + 0.03, 0.4, 16, 72);
    skull(ivory, dark, [0, y0 + 0.018, axis[2] + r(0, y0) - 0.1 * o.belt], [0, 0.05, 1], o.belt, [0.51, 0.01, 0.48, 0.68]);
  }
  const under = [...on, ...Object.values(ctx.meshes).filter((m: any) => /belt\.strap/.test(m.name))] as any[];
  wear(ctx, "garment.strap.bones", ivory, under, o.color);
  wear(ctx, "garment.strap.cord", cord, on, o.cord ?? "#4a1a12");
  wear(ctx, "garment.strap.sockets", dark, under, "#140c08");
}
