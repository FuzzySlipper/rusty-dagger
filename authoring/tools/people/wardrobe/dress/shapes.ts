// Small pieces laid over settled clothes. All in rest-pose metres, Y up, facing +Z, the figure's left at +X.
import { BufferAttribute, BufferGeometry, MeshStandardMaterial, SkinnedMesh } from "three";
export type V = [number, number, number];
export const add = (a: V, b: V, k = 1): V => [a[0] + b[0] * k, a[1] + b[1] * k, a[2] + b[2] * k],
  sub = (a: V, b: V): V => [a[0] - b[0], a[1] - b[1], a[2] - b[2]],
  mul = (a: V, k: number): V => [a[0] * k, a[1] * k, a[2] * k];
export const dot = (a: V, b: V) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2],
  cross = (a: V, b: V): V => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]],
  len = (a: V) => Math.hypot(...a),
  unit = (a: V): V => mul(a, 1 / (len(a) || 1));
export const mix = (a: number, b: number, t: number) => a + (b - a) * t,
  clamp = (x: number, a = 0, b = 1) => Math.min(b, Math.max(a, x)),
  ease = (a: number, b: number, x: number) => {
    const t = clamp((x - a) / (b - a));
    return t * t * (3 - 2 * t);
  };
export const dice = (seed: number) => () => {
  seed = (seed + 0x6d2b79f5) | 0;
  let t = Math.imul(seed ^ (seed >>> 15), 1 | seed);
  t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
  return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
};
const TAU = 2 * Math.PI;
export interface Cloth {
  p: ArrayLike<number>;
  t: ArrayLike<number>;
}
export const cloth = (m: any): Cloth => ({ p: m.geometry.attributes.position.array, t: m.geometry.index.array });
export interface Frame {
  c: V;
  a: V;
  u: V;
  v: V;
}
/** An axis from c along a. Angle 0 looks along u, a quarter turn along v. */
export const frame = (c: V, a: V, front: V = [0, 0, 1]): Frame => {
  a = unit(a);
  const u = unit(add(front, a, -dot(front, a)));
  return { c, a, u, v: cross(a, u) };
};
export const upright = (c: V): Frame => ({ c, a: [0, 1, 0], u: [0, 0, 1], v: [1, 0, 0] });
export const at = (f: Frame, turn: number, r: number, s: number): V =>
  add(add(add(f.c, f.u, Math.cos(turn) * r), f.v, Math.sin(turn) * r), f.a, s);
/** How far out the clothes stand round an axis, by height and angle. */
export function reach(
  list: Cloth[],
  f: Frame,
  s0: number,
  s1: number,
  far: number,
  rows = 24,
  turns = 72,
  skip?: (p: V) => boolean,
) {
  const out = Array.from({ length: rows + 1 }, () => new Float64Array(turns).fill(-1));
  const put = (p: V) => {
    const d = sub(p, f.c),
      s = dot(d, f.a);
    if (s < s0 - 0.004 || s > s1 + 0.004 || skip?.(p)) return;
    const x = dot(d, f.u),
      y = dot(d, f.v),
      r = Math.hypot(x, y);
    if (r > far) return;
    const j = clamp(Math.round(((s - s0) / (s1 - s0)) * rows), 0, rows),
      b = ((Math.round((Math.atan2(y, x) / TAU) * turns) % turns) + turns) % turns;
    out[j][b] = Math.max(out[j][b], r);
  };
  for (const { p, t } of list)
    for (let i = 0; i < t.length; i += 3) {
      const q = [0, 1, 2].map(k => [p[t[i + k] * 3], p[t[i + k] * 3 + 1], p[t[i + k] * 3 + 2]] as V);
      if (q.every(x => Math.abs(dot(sub(x, f.c), f.a) - (s0 + s1) / 2) > (s1 - s0) / 2 + 0.03)) continue;
      for (const [a, b, c] of [
        [1, 0, 0],
        [0, 1, 0],
        [0, 0, 1],
        [0.5, 0.5, 0],
        [0, 0.5, 0.5],
        [0.5, 0, 0.5],
        [0.34, 0.33, 0.33],
      ])
        put([0, 1, 2].map(d => q[0][d] * a + q[1][d] * b + q[2][d] * c) as V);
    }
  // Gaps take the mean of the filled cells beside them, working outwards.
  for (let pass = 0; pass < turns; pass++) {
    const add: [number, number, number][] = [];
    for (let j = 0; j <= rows; j++)
      for (let b = 0; b < turns; b++)
        if (out[j][b] < 0) {
          const n = [out[j][(b + 1) % turns], out[j][(b + turns - 1) % turns], out[j - 1]?.[b], out[j + 1]?.[b]].filter(
            x => x !== undefined && x >= 0,
          );
          if (n.length) add.push([j, b, n.reduce((x, y) => x + y, 0) / n.length]);
        }
    if (!add.length) break;
    for (const [j, b, x] of add) out[j][b] = x;
  }
  const smooth = out.map((row, j) =>
    row.map((_, b) => {
      let m = 0;
      for (let d = -2; d <= 2; d++)
        for (const k of [-1, 0, 1])
          m = Math.max(m, out[clamp(j + k, 0, rows)][(b + d + turns) % turns] * (1 - 0.012 * Math.abs(d)));
      return m;
    }),
  );
  const soft = smooth.map((row, j) =>
    row.map((_, b) => {
      let m = 0,
        w = 0;
      for (let d = -3; d <= 3; d++)
        for (const k of [-1, 0, 1]) {
          const q = Math.exp((-d * d) / 5 - k * k);
          m += q * smooth[clamp(j + k, 0, rows)][(b + d + turns) % turns];
          w += q;
        }
      return m / w;
    }),
  );
  return (turn: number, s: number) => {
    const y = clamp((s - s0) / (s1 - s0)) * rows,
      x = ((((turn / TAU) % 1) + 1) % 1) * turns,
      j = Math.min(rows - 1, Math.floor(y)),
      b = Math.floor(x) % turns,
      g = (q: number) => mix(soft[q][b], soft[q][(b + 1) % turns], x - Math.floor(x));
    return mix(g(j), g(j + 1), y - j);
  };
}
export const round =
  (f: Frame) =>
  (p: V): V => {
    const d = sub(p, f.c);
    return add(d, f.a, -dot(d, f.a));
  };
/** Collects panels into one mesh. Each panel gets its own box in the texture. */
export class Sheet {
  p: number[] = [];
  uv: number[] = [];
  t: number[] = [];
  rigid: (string | null)[] = [];
  /** at(u,v) for u across and v along. Faces look towards (dv x du) unless flipped. */
  panel(
    nu: number,
    nv: number,
    [x, y, w, h]: number[],
    at: (u: number, v: number) => V,
    flip = false,
    bone: string | null = null,
    out?: (p: V, u: number, v: number) => V | null,
  ) {
    const from = this.p.length / 3,
      first = this.t.length;
    for (let j = 0; j <= nv; j++)
      for (let i = 0; i <= nu; i++) {
        this.p.push(...at(i / nu, j / nv));
        this.uv.push(x + (w * i) / nu, y + (h * j) / nv);
        this.rigid.push(bone);
      }
    for (let j = 0; j < nv; j++)
      for (let i = 0; i < nu; i++) {
        const a = from + j * (nu + 1) + i,
          b = a + 1,
          c = a + nu + 1,
          d = c + 1;
        this.t.push(...(flip ? [a, c, b, b, c, d] : [a, b, c, b, d, c]));
      }
    // Turn the whole panel if it faces the wrong way.
    if (out) {
      let sum = 0;
      const P = (i: number): V => [this.p[i * 3], this.p[i * 3 + 1], this.p[i * 3 + 2]];
      for (let i = first; i < this.t.length; i += 3) {
        const [a, b, c] = [this.t[i], this.t[i + 1], this.t[i + 2]].map(P),
          m = mul(add(add(a, b), c), 1 / 3),
          k = this.t[i] - from,
          o = out(m, (k % (nu + 1)) / nu, Math.floor(k / (nu + 1)) / nv);
        if (o) sum += dot(cross(sub(b, a), sub(c, a)), o);
      }
      if (sum < 0)
        for (let i = first; i < this.t.length; i += 3) [this.t[i + 1], this.t[i + 2]] = [this.t[i + 2], this.t[i + 1]];
    }
  }
  /** A band all the way round: rows of [how far along the axis, how far out], from one face over the edge to the other. */
  ring(
    f: Frame,
    turns: number,
    rows: ((turn: number) => [number, number])[],
    box: number[],
    flip = false,
    bone: string | null = null,
  ) {
    this.panel(
      turns,
      rows.length - 1,
      box,
      (u, v) => {
        const turn = u * TAU,
          [s, r] = rows[Math.round(v * (rows.length - 1))](turn);
        return at(f, turn, r, s);
      },
      flip,
      bone,
      round(f),
    );
  }
  /** A flat strip of leather along a path. */
  strip(path: V[], out: V[], width: (t: number) => number, thick: number, box: number[], bone: string | null = null) {
    const n = path.length - 1,
      side = [
        [-1, 0],
        [-0.92, 1],
        [0, 1.12],
        [0.92, 1],
        [1, 0],
        [0, -0.1],
        [-1, 0],
      ];
    this.panel(
      6,
      n,
      box,
      (u, v) => {
        const i = Math.round(v * n),
          d = unit(sub(path[Math.min(n, i + 1)], path[Math.max(0, i - 1)])),
          o = unit(out[i]),
          b = unit(cross(o, d)),
          [x, y] = side[Math.round(u * 6)];
        return add(add(path[i], b, (x * width(v)) / 2), o, y * thick);
      },
      true,
      bone,
      (p, _, v) => sub(p, add(path[Math.round(v * n)], unit(out[Math.round(v * n)]), thick * 0.4)),
    );
  }
  /** Turned on a lathe along an axis: [along, half width, half depth]. */
  lathe(f: Frame, sides: number, rows: [number, number, number][], box: number[], bone: string | null = null) {
    this.panel(
      sides,
      rows.length - 1,
      box,
      (u, v) => {
        const [s, x, y] = rows[Math.round(v * (rows.length - 1))],
          q = u * TAU;
        return add(add(add(f.c, f.a, s), f.u, Math.cos(q) * x), f.v, Math.sin(q) * y);
      },
      false,
      bone,
      round(f),
    );
  }
  /** A bar with a round cross-section through points. */
  tube(path: V[], r: number, sides: number, box: number[], bone: string | null = null, closed = false) {
    const n = path.length - 1;
    let up: V = [0, 0, 1];
    this.panel(
      sides,
      n,
      box,
      (u, v) => {
        const i = Math.round(v * n),
          d = unit(
            sub(path[closed ? (i + 1) % n : Math.min(n, i + 1)], path[closed ? (i + n - 1) % n : Math.max(0, i - 1)]),
          ),
          b = unit(cross(Math.abs(d[2]) > 0.9 ? [0, 1, 0] : up, d)),
          o = cross(d, b),
          q = u * TAU;
        return add(add(path[i], b, Math.cos(q) * r), o, Math.sin(q) * r);
      },
      true,
      bone,
      (p, _, v) => sub(p, path[Math.round(v * n)]),
    );
  }
  geometry() {
    const g = new BufferGeometry();
    g.setAttribute("position", new BufferAttribute(Float32Array.from(this.p), 3));
    g.setAttribute("uv", new BufferAttribute(Float32Array.from(this.uv), 2));
    g.setIndex(this.t);
    g.computeVertexNormals();
    // Seams of a ring or tube share their light.
    const n = g.attributes.normal,
      p = this.p,
      seen = new Map<string, number[]>();
    for (let i = 0; i < p.length / 3; i++) {
      const k = [0, 1, 2].map(d => Math.round(p[i * 3 + d] * 2e4)).join();
      (seen.get(k) ?? seen.set(k, []).get(k)!).push(i);
    }
    for (const l of seen.values())
      if (l.length > 1) {
        let s: V = [0, 0, 0];
        for (const i of l) s = add(s, [n.getX(i), n.getY(i), n.getZ(i)]);
        if (len(s) < 0.4) continue;
        s = unit(s);
        for (const i of l) n.setXYZ(i, ...s);
      }
    return g;
  }
}
/** Nearest point of a garment, for weights and for clearance. */
export class Near {
  cells = new Map<string, number[]>();
  constructor(
    readonly p: ArrayLike<number>,
    readonly size = 0.02,
  ) {
    for (let i = 0; i < p.length / 3; i++) {
      const k = this.key(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);
      (this.cells.get(k) ?? this.cells.set(k, []).get(k)!).push(i);
    }
  }
  key = (x: number, y: number, z: number) => [x, y, z].map(q => Math.floor(q / this.size)).join();
  find([x, y, z]: V, most = 14) {
    let best = -1,
      d = Infinity;
    const g = [x, y, z].map(q => Math.floor(q / this.size));
    for (let r = 0; r < most; r++) {
      for (let i = -r; i <= r; i++)
        for (let j = -r; j <= r; j++)
          for (let k = -r; k <= r; k++) {
            if (Math.max(Math.abs(i), Math.abs(j), Math.abs(k)) !== r) continue;
            for (const v of this.cells.get([g[0] + i, g[1] + j, g[2] + k].join()) ?? []) {
              const e = (this.p[v * 3] - x) ** 2 + (this.p[v * 3 + 1] - y) ** 2 + (this.p[v * 3 + 2] - z) ** 2;
              if (e < d) {
                d = e;
                best = v;
              }
            }
          }
      if (best >= 0 && Math.sqrt(d) <= r * this.size) break;
    }
    return best;
  }
}
/** Keep a piece this far off what it is laid over. */
export function clear(s: { p: { [i: number]: number; length: number } }, m: any, gap: number, most = 0.05, passes = 2) {
  const p = m.geometry.attributes.position.array,
    n = m.geometry.attributes.normal.array,
    near = new Near(p);
  for (let k = 0; k < passes; k++)
    for (let i = 0; i < s.p.length; i += 3) {
      const q: V = [s.p[i], s.p[i + 1], s.p[i + 2]],
        v = near.find(q, 4);
      if (v < 0) continue;
      const d = sub(q, [p[v * 3], p[v * 3 + 1], p[v * 3 + 2]]),
        o: V = [n[v * 3], n[v * 3 + 1], n[v * 3 + 2]],
        h = dot(d, o);
      if (h < gap && len(d) < most) for (let e = 0; e < 3; e++) s.p[i + e] += o[e] * (gap - h);
    }
}
/** Hang a finished sheet on the skeleton: weights of the nearest cloth, or one bone. */
export function wear(ctx: any, name: string, sheet: Sheet, on: any[], color = "#5a3a28") {
  const g = sheet.geometry(),
    n = sheet.p.length / 3,
    first = on[0].geometry.attributes,
    k = first.skinIndex.itemSize,
    si = new Uint16Array(n * k),
    sw = new Float32Array(n * k),
    list = on.map(m => ({ m, near: new Near(m.geometry.attributes.position.array) }));
  const bones = ctx.skin.skeleton.bones.map((b: any) => b.name);
  for (let i = 0; i < n; i++) {
    const b = sheet.rigid[i];
    if (b) {
      si[i * k] = bones.indexOf(b);
      sw[i * k] = 1;
      continue;
    }
    const q: V = [sheet.p[i * 3], sheet.p[i * 3 + 1], sheet.p[i * 3 + 2]];
    let best: any = null,
      d = Infinity;
    for (const { m, near } of list) {
      const v = near.find(q);
      if (v < 0) continue;
      const p = m.geometry.attributes.position.array,
        e = Math.hypot(p[v * 3] - q[0], p[v * 3 + 1] - q[1], p[v * 3 + 2] - q[2]);
      if (e < d) {
        d = e;
        best = { m, v };
      }
    }
    if (!best) throw Error(name + " has a point far from its clothes: " + q.map(x => x.toFixed(3)));
    const a = best.m.geometry.attributes;
    for (let c = 0; c < k; c++) {
      si[i * k + c] = a.skinIndex.array[best.v * k + c];
      sw[i * k + c] = a.skinWeight.array[best.v * k + c];
    }
  }
  g.setAttribute("skinIndex", new BufferAttribute(si, k));
  g.setAttribute("skinWeight", new BufferAttribute(sw, k));
  const mesh = new SkinnedMesh(g, new MeshStandardMaterial({ color, roughness: 0.7, side: 2 }));
  mesh.name = name;
  ctx.meshes[name] = mesh;
  return mesh;
}
export const joint = (ctx: any, name: string): V => {
  const i = ctx.skin.skeleton.bones.findIndex((b: any) => b.name === name),
    m = ctx.skin.skeleton.boneInverses[i].clone().invert().elements;
  return [m[12], m[13], m[14]];
};
/** The upper edge of a garment round the neck. */
export function neckline(m: any, f: Frame, far: number, turns = 72, low = -0.2) {
  const { p } = cloth(m),
    best = Array.from({ length: turns }, () => null as V | null);
  for (let i = 0; i < p.length; i += 3) {
    const q: V = [p[i], p[i + 1], p[i + 2]],
      d = sub(q, f.c),
      x = dot(d, f.u),
      y = dot(d, f.v),
      r = Math.hypot(x, y);
    if (r > far || d[1] < low) continue;
    const b = ((Math.round((Math.atan2(y, x) / TAU) * turns) % turns) + turns) % turns;
    if (!best[b] || q[1] > best[b]![1]) best[b] = q;
  }
  for (let pass = 0; pass < turns; pass++)
    for (let b = 0; b < turns; b++) if (!best[b]) best[b] = best[(b + 1) % turns] ?? best[(b + turns - 1) % turns];
  let l = best as V[];
  for (let k = 0; k < 10; k++)
    l = l.map((q, b) => add(add(mul(q, 0.5), l[(b + 1) % turns], 0.25), l[(b + turns - 1) % turns], 0.25));
  return (turn: number): V => {
    const x = ((((turn / TAU) % 1) + 1) % 1) * turns,
      b = Math.floor(x) % turns,
      t = x - Math.floor(x);
    return add(mul(l[b], 1 - t), l[(b + 1) % turns], t);
  };
}
