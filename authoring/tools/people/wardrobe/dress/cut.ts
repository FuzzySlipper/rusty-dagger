// The tailor's second fitting: takes settled clothes in to the body, gathers what hangs from the belt, and lays a painted
// ground of folds and light under the Studio's brushes. All in rest-pose metres.
import { refineGarment } from "@src/nedo";
import { BufferAttribute, Color, MeshStandardMaterial, SkinnedMesh } from "three";
import {
  V,
  add,
  Near,
  clamp,
  clear,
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
  unit,
  upright,
} from "./shapes";
const TAU = 2 * Math.PI,
  ARM = /arm|hand|index|middle|ring|pinky|thumb|bicep|elbow|delt|forearm/;
/** How much of each point belongs to an arm. */
export const armWeight = (ctx: any, m: any) => {
  const yes = ctx.skin.skeleton.bones.map((b: any) => ARM.test(b.name)),
    a = m.geometry.attributes,
    k = a.skinIndex.itemSize,
    n = a.position.count,
    o = new Float32Array(n);
  for (let i = 0; i < n; i++) {
    let s = 0,
      t = 0;
    for (let c = 0; c < k; c++) {
      const w = a.skinWeight.array[i * k + c];
      t += w;
      if (yes[a.skinIndex.array[i * k + c]]) s += w;
    }
    o[i] = s / (t || 1);
  }
  return o;
};
const part = (m: any, w: Float32Array, want: (x: number, i: number) => boolean) => {
  const { p, t } = cloth(m),
    q: number[] = [];
  for (let i = 0; i < t.length; i += 3)
    if ([0, 1, 2].every(c => want(w[t[i + c]], t[i + c]))) q.push(t[i], t[i + 1], t[i + 2]);
  return { p, t: q };
};
export const done = (m: any) => {
  m.geometry.attributes.position.needsUpdate = true;
  m.geometry.computeVertexNormals();
  smoothSeams(m.geometry);
};
/** Edges that share a place share their light. */
function smoothSeams(g: any) {
  const P = g.attributes.position,
    N = g.attributes.normal,
    seen = new Map<string, number[]>();
  for (let i = 0; i < P.count; i++) {
    const k = Math.round(P.getX(i) * 2e4) + "," + Math.round(P.getY(i) * 2e4) + "," + Math.round(P.getZ(i) * 2e4);
    const l = seen.get(k);
    l ? l.push(i) : seen.set(k, [i]);
  }
  for (const l of seen.values())
    if (l.length > 1) {
      let s: V = [0, 0, 0];
      for (const i of l) s = add(s, [N.getX(i), N.getY(i), N.getZ(i)]);
      if (len(s) < 0.4) continue;
      s = unit(s);
      for (const i of l) N.setXYZ(i, ...s);
    }
}
export const isTop = (n: string) => /^garment\.(shirt|tunic|top|robe)(\.lining)?$/.test(n),
  isLow = (n: string) => /^garment\.([a-z-]*skirt)(\.lining)?$/.test(n);
/** Trousers hang from the belt as a skirt does, and a shirt is tucked into either. */
const isLegs = (n: string) => /^garment\.(trousers|breeches)$/.test(n),
  waisted = (ctx: any) => Object.keys(ctx.meshes).some(n => isLow(n) || isLegs(n));
export function beltLine(ctx: any) {
  const m = ctx.meshes["garment.belt"];
  if (!m) return joint(ctx, "pelvis")[1] + 0.09;
  const p = cloth(m).p;
  let a = 0,
    n = 0;
  for (let i = 1; i < p.length; i += 3) {
    a += p[i];
    n++;
  }
  return a / n;
}
/** Folds round the figure below the belt: rounded ridges and narrow valleys, some shallow, some deep. */
function folds(seed: number, count: number) {
  const r = dice(seed),
    w = Array.from({ length: 8 }, () => r() * TAU);
  return (t: number, d: number) => {
    const f =
        count * t +
        1.5 * Math.sin(2 * t + w[0]) +
        1.1 * Math.sin(3 * t + w[1]) +
        0.8 * Math.sin(5 * t + w[2]) +
        0.5 * Math.sin(3 * t + w[3] + 7 * d),
      big = 0.72 + 0.28 * Math.sin(4 * t + w[4]) * Math.sin(7 * t + w[5]);
    const v = Math.sin(f / 2),
      soft = Math.sqrt(v * v + 0.012) / 1.006;
    return { h: (2 * soft - 1) * big, side: ((Math.cos(f / 2) * v) / soft) * big, big };
  };
}
/** A belt is a taut loop: it bridges every hollow of the waist. The cloth under it and the belt over it are both laid from this one line, so neither can stand off or come through. */
function loop(env: (t: number, s: number) => number, y0: number, half: number, gap: number) {
  const n = 144,
    r = Array.from({ length: n }, (_, i) =>
      Math.max(...[-1, -0.5, 0, 0.5, 1].map(k => env((i / n) * TAU, y0 + k * half))),
    ),
    P = r.map((q, i) => [Math.sin((i / n) * TAU) * q, Math.cos((i / n) * TAU) * q]),
    h = P.map((_, i) => i).sort((a, b) => P[a][0] - P[b][0] || P[a][1] - P[b][1]),
    turn = (a: number, b: number, c: number) =>
      (P[b][0] - P[a][0]) * (P[c][1] - P[a][1]) - (P[b][1] - P[a][1]) * (P[c][0] - P[a][0]);
  const chain = (l: number[]) => {
      const q: number[] = [];
      for (const i of l) {
        while (q.length > 1 && turn(q[q.length - 2], q[q.length - 1], i) <= 0) q.pop();
        q.push(i);
      }
      return q.slice(0, -1);
    },
    hull = [...chain(h), ...chain([...h].reverse())];
  let R = r.map((_, i) => {
    const d = [Math.sin((i / n) * TAU), Math.cos((i / n) * TAU)];
    let best = 0;
    for (let k = 0; k < hull.length; k++) {
      const a = P[hull[k]],
        b = P[hull[(k + 1) % hull.length]],
        e = [b[0] - a[0], b[1] - a[1]],
        D = d[0] * e[1] - d[1] * e[0];
      if (Math.abs(D) < 1e-12) continue;
      const x = (a[0] * e[1] - a[1] * e[0]) / D,
        u = (a[0] * d[1] - a[1] * d[0]) / D;
      if (x > 0 && u >= -1e-6 && u <= 1 + 1e-6) best = Math.max(best, x);
    }
    return best || r[i];
  });
  for (let k = 0; k < 6; k++)
    R = R.map((q, i) => Math.max(r[i], 0.5 * q + 0.25 * (R[(i + 1) % n] + R[(i + n - 1) % n])));
  return (t: number) => {
    const x = ((((t / TAU) % 1) + 1) % 1) * n,
      i = Math.floor(x) % n;
    return mix(R[i], R[(i + 1) % n], x - Math.floor(x)) + gap;
  };
}
export function cut(ctx: any, o: any) {
  const { meshes } = ctx,
    skin = meshes["body.skin"],
    pel = joint(ctx, "pelvis"),
    neck = joint(ctx, "neck_01"),
    sh = joint(ctx, "upperarm_l"),
    // `drop` wears the belt lower on the hips
    y0 = beltLine(ctx) - (o.drop ?? 0),
    axis: V = [0, 0, pel[2] + 0.018],
    f = upright(axis);
  const sw = armWeight(ctx, skin),
    trunk = part(skin, sw, x => x < 0.35),
    env = reach([trunk], f, y0 - 0.16, neck[1] + 0.02, 0.33, 44, 72);
  const arms = (["l", "r"] as const).map(x => {
    const a = joint(ctx, "upperarm_" + x),
      b = joint(ctx, "lowerarm_" + x),
      c = joint(ctx, "hand_" + x),
      side = x === "l" ? 1 : -1,
      own = (i: number) => skin.geometry.attributes.position.getX(i) * side > 0,
      only = part(skin, sw, (w, i) => w > 0.5 && own(i)),
      F1 = frame(a, sub(b, a)),
      F2 = frame(b, sub(c, b)),
      L1 = len(sub(b, a)),
      L2 = len(sub(c, b));
    return {
      side,
      F1,
      F2,
      L1,
      L2,
      up: reach([only], F1, 0.02, L1 + 0.03, 0.12, 24, 48),
      lo: reach([only], F2, -0.03, L2, 0.11, 24, 48),
    };
  });
  const seed = ctx.seed ?? 1,
    fold = folds(seed, o.folds ?? 18),
    gap = o.gap ?? 0.007,
    low = waisted(ctx),
    half = o.half ?? 0.021,
    ring = loop(env, y0, half, o.cinch ?? -0.002);
  for (const n of Object.keys(meshes)) {
    if (!isTop(n) && !isLow(n)) continue;
    const m = meshes[n];
    m.geometry = refineGarment(m.geometry, 1);
    const raw = ctx.flat?.[n] && refineGarment(ctx.flat[n], 1).attributes.position,
      plan = raw?.count === m.geometry.attributes.position.count ? raw : null;
    if (raw && !plan) console.log("no plan for", n);
    m.userData.links = isTop(n) ? links(m) : undefined;
    const w = armWeight(ctx, m),
      P = m.geometry.attributes.position,
      inn = /lining/.test(n) ? -0.0015 : 0;
    let lowest = 9;
    for (let i = 0; i < P.count; i++) lowest = Math.min(lowest, P.getY(i));
    const self = reach([part(m, w, x => x < 0.2)], f, lowest, y0 + 0.02, 0.62, 16, 72),
      even = isLow(n) || !low ? (o.even ?? 0.8) : 0;
    for (let i = 0; i < P.count; i++) {
      let p: V = [P.getX(i), P.getY(i), P.getZ(i)];
      const start = p;
      // What the settle left as odd great ripples is evened into a bell first; the hem keeps some of them.
      if (even && w[i] < 0.2 && p[1] < y0) {
        const d = sub(p, axis),
          r = Math.hypot(d[0], d[2]),
          go = even * ease(0, 0.1, y0 - p[1]),
          t1 = Math.atan2(d[0], d[2]);
        let t = t1;
        if (plan) {
          const t0 = Math.atan2(plan.getX(i) - axis[0], plan.getZ(i) - axis[2]);
          t = t1 + Math.atan2(Math.sin(t0 - t1), Math.cos(t0 - t1)) * ease(0, 0.1, y0 - p[1]);
        }
        let e = 0;
        for (let k = -4; k <= 4; k++) e += self(t + k * 0.13, p[1]) / 9;
        const q = mix(r, e - 0.004, plan ? ease(0, 0.1, y0 - p[1]) : go);
        p = [axis[0] + Math.sin(t) * q, p[1], axis[2] + Math.cos(t) * q];
      }
      // Trunk: how far the cloth may stand off grows from the waist to the chest and stops at the shoulder.
      {
        const d = sub(p, axis),
          r = Math.hypot(d[0], d[2]),
          t = Math.atan2(d[0], d[2]),
          e = env(t, p[1]) + gap + inn,
          over = 1 - ease(sh[1] - 0.1, sh[1] + 0.015, p[1]),
          up = ease(y0 - 0.01, y0 + 0.16, p[1]);
        let keep = isLow(n) ? 1 : mix(o.waist ?? 0.18, o.chest ?? 0.42, up);
        if (p[1] < y0) keep = mix(isLow(n) || low ? 0.12 : 0.25, 1, ease(0, 0.15, y0 - p[1]));
        const blouse = isTop(n) && p[1] > y0 ? (o.blouse ?? 0) * Math.exp(-(((p[1] - y0 - 0.045) / 0.035) ** 2)) : 0,
          to = Math.max(e, e + (r - e) * keep) + blouse,
          k = (1 - ease(0.15, 0.7, w[i])) * over;
        const q = mix(r, to, k) / (r || 1);
        p = [axis[0] + d[0] * q, p[1], axis[2] + d[2] * q];
      }
      // Sleeves: drawn in round the bone, less at the shoulder.
      if (isTop(n) && w[i] > 0.15) {
        const A = arms[start[0] > 0 ? 0 : 1],
          s = dot(sub(start, A.F1.c), A.F1.a),
          went = p,
          // round the elbow both bones have a say
          bent = ease(A.L1 - 0.05, A.L1 + 0.05, s);
        p = [0, 0, 0];
        for (const [lower, share] of [
          [false, 1 - bent],
          [true, bent],
        ] as const) {
          if (!share) continue;
          const F = lower ? A.F2 : A.F1,
            s2 = lower ? dot(sub(start, F.c), F.a) : s,
            d = add(sub(start, F.c), F.a, -s2),
            r = len(d);
          if (r >= 0.16 || r <= 1e-4) {
            p = add(p, went, share);
            continue;
          }
          const t = Math.atan2(dot(d, F.v), dot(d, F.u)),
            e = (lower ? A.lo : A.up)(t, s2) + (o.sleeveGap ?? 0.011) + inn,
            to = e + Math.max(0, r - e) * (o.sleeve ?? 0.4),
            k = ease(0.15, 0.7, w[i]) * ease(-0.03, 0.06, s);
          const along = lower ? 0.5 + (0.5 * s2) / A.L2 : (0.5 * s) / A.L1,
            puff = (o.puffs ?? []).reduce((sum: number, q: any) => {
              const u = clamp((along - q.from) / (q.to - q.from));
              return (
                sum + q.out * Math.pow(Math.sin(Math.PI * u), 0.6) * (1 + 0.16 * Math.sin(q.gathers * t) * (1 - u * u))
              );
            }, 0),
            flare = (o.sleeveFlare ?? 0) * ease(0.5, 1, s / A.L1) + puff,
            want = add(start, d, (to + flare) / r - 1);
          p = add(p, add(mul3(went, 1 - k), want, k), share);
        }
      }
      // Below the belt the cloth is gathered; just above it, it is caught in small tucks.
      if (w[i] < 0.2) {
        const d = sub(p, axis),
          r = Math.hypot(d[0], d[2]),
          t = Math.atan2(d[0], d[2]),
          dn = y0 - p[1];
        if (dn > -0.09 || o.wrap) {
          // `wrap` runs the folds aslant, as in cloth wound round the body
          const F = fold(t + (o.wrap ?? 0) * dn, dn),
            amp =
              dn > 0
                ? mix(0.0025, o.deep ?? 0.015, Math.pow(clamp(dn / (o.reach ?? 0.5)), 0.6))
                : o.wrap
                  ? 0.4 * (o.deep ?? 0.015) * ease(0, 0.06, -dn) * ease(0.26, 0.12, -dn)
                  : 0.0035 * (1 - clamp(-dn / 0.09)),
            q = (r + amp * (F.h + 0.55) + (o.flare ?? 0) * Math.max(0, dn - 0.12)) / r;
          p = [axis[0] + d[0] * q, p[1], axis[2] + d[2] * q];
        }
      }
      // Under the belt the cloth lies flat on the taut loop; it puffs a little over the strap and springs out in gathers below it.
      if (w[i] < 0.35) {
        const d = sub(p, axis),
          r = Math.hypot(d[0], d[2]),
          t = Math.atan2(d[0], d[2]),
          dn = y0 - p[1],
          a = Math.abs(dn),
          own = 1 - ease(0.15, 0.35, w[i]),
          k = (1 - ease(half + 0.001, half + (dn > 0 ? 0.034 : 0.055), a)) * own,
          to = ring(t) + inn - (isTop(n) && low ? 0.0035 : 0.0008),
          puff =
            dn < 0 && isTop(n)
              ? (o.puff ?? 0.009) *
                Math.exp(-(((-dn - half - 0.017) / 0.015) ** 2)) *
                (0.6 + 0.4 * fold(t * 1.0, 0).h) *
                own
              : 0,
          q = (mix(r, to, k) + puff) / (r || 1);
        p = [axis[0] + d[0] * q, p[1], axis[2] + d[2] * q];
      }
      P.setXYZ(i, ...p);
    }
    // A hem hangs level whatever the body under it: a belly or a seat would lift it on one side.
    if (isLow(n) || !low) {
      const B = 72,
        turn = (i: number) => (Math.atan2(P.getX(i) - axis[0], P.getZ(i) - axis[2]) / TAU) * B + B,
        ends = new Float64Array(B).fill(y0);
      for (let i = 0; i < P.count; i++) {
        const b = Math.round(turn(i)) % B;
        if (w[i] < 0.2) ends[b] = Math.min(ends[b], P.getY(i));
      }
      const soft = ends.map((_, b) => {
          let sum = 0;
          for (let k = -5; k <= 5; k++) sum += ends[(b + k + B) % B] / 11;
          return sum;
        }),
        foot = soft.reduce((sum, y) => sum + y, 0) / B,
        top = y0 - half;
      for (let i = 0; i < P.count; i++) {
        const y = P.getY(i);
        if (w[i] > 0.2 || y > top) continue;
        const t = turn(i),
          k = Math.floor(t),
          end = mix(soft[k % B], soft[(k + 1) % B], t - k);
        P.setY(i, top - (top - y) * mix(1, (top - foot) / Math.max(0.05, top - end), o.level ?? 0.75));
      }
    }
    // A shirt under a skirt is tucked: its tail reaches below the strap, the skirt's band stops inside it, and what neither shows is left out.
    if (low) {
      const B = 72,
        bin = (i: number) =>
          ((Math.round((Math.atan2(P.getX(i) - axis[0], P.getZ(i) - axis[2]) / TAU) * B) % B) + B) % B,
        I = m.geometry.index.array;
      if (isTop(n)) {
        const tail = new Float64Array(B).fill(9),
          foot = y0 - half * 0.55,
          from = y0 + half + 0.03;
        for (let i = 0; i < P.count; i++) if (w[i] < 0.2) tail[bin(i)] = Math.min(tail[bin(i)], P.getY(i));
        for (let i = 0; i < P.count; i++) {
          const y = P.getY(i);
          if (w[i] > 0.35 || y > from) continue;
          const b = bin(i),
            e = Math.min(tail[(b + 1) % B], tail[b], tail[(b + B - 1) % B]),
            lo = Math.max(e, -9),
            down = lo > foot ? (from - foot) / (from - lo) : 1;
          P.setY(i, Math.max(foot - 0.02, from - (from - y) * down));
        }
        const left: number[] = [];
        for (let i = 0; i < I.length; i += 3)
          if ([0, 1, 2].some(c => P.getY(I[i + c]) > foot - 0.012 || w[I[i + c]] > 0.3))
            left.push(I[i], I[i + 1], I[i + 2]);
        m.geometry.setIndex(left);
      } else for (let i = 0; i < P.count; i++) if (P.getY(i) > y0 + half * 0.45) P.setY(i, y0 + half * 0.45);
    }
    if (isTop(n))
      easeArmpit(m, w, (p: V) => {
        const A = arms[p[0] > 0 ? 0 : 1];
        return Math.exp(-((len(sub(p, add(A.F1.c, [A.side * -0.02, -0.075, 0]))) / 0.085) ** 2));
      });
    done(m);
    delete m.userData.links;
    // A close sleeve bends exactly as the arm in it.
    if (isTop(n)) {
      const SP = skin.geometry.attributes.position.array,
        armSkin: number[] = [];
      for (let i = 0; i < sw.length; i++) if (sw[i] > 0.45) armSkin.push(i);
      const near = new Near(Float32Array.from(armSkin.flatMap(i => [SP[i * 3], SP[i * 3 + 1], SP[i * 3 + 2]]))),
        S = skin.geometry.attributes,
        A = m.geometry.attributes,
        ks = S.skinIndex.itemSize,
        k = A.skinIndex.itemSize;
      for (let i = 0; i < P.count; i++) {
        const go = ease(0.25, 0.6, w[i]);
        if (go <= 0) continue;
        const hit = near.find([P.getX(i), P.getY(i), P.getZ(i)]);
        if (hit < 0) continue;
        const v = armSkin[hit];
        const b = new Map<number, number>();
        for (let c = 0; c < k; c++)
          b.set(
            A.skinIndex.array[i * k + c],
            (b.get(A.skinIndex.array[i * k + c]) ?? 0) + A.skinWeight.array[i * k + c] * (1 - go),
          );
        for (let c = 0; c < ks; c++)
          b.set(
            S.skinIndex.array[v * ks + c],
            (b.get(S.skinIndex.array[v * ks + c]) ?? 0) + S.skinWeight.array[v * ks + c] * go,
          );
        const l = [...b].sort((x, y) => y[1] - x[1]).slice(0, k),
          sum = l.reduce((s, q) => s + q[1], 0) || 1;
        for (let c = 0; c < k; c++) {
          A.skinIndex.array[i * k + c] = l[c]?.[0] ?? 0;
          A.skinWeight.array[i * k + c] = (l[c]?.[1] ?? 0) / sum;
        }
      }
      blendWeights(m, w);
    }
  }
  // The band of the trousers lies flat under the strap, and nothing of it stands over it.
  for (const n of Object.keys(meshes).filter(isLegs)) {
    const P = (meshes[n].geometry = refineGarment(meshes[n].geometry, 1)).attributes.position;
    for (let i = 0; i < P.count; i++) {
      const x = P.getX(i) - axis[0],
        z = P.getZ(i) - axis[2],
        r = Math.hypot(x, z),
        y = P.getY(i),
        k = ease(y0 - half - 0.07, y0 - half, y),
        q = mix(r, ring(Math.atan2(x, z)) - 0.002, k) / (r || 1);
      P.setXYZ(i, axis[0] + x * q, Math.min(y, y0 + half * 0.45), axis[2] + z * q);
    }
    // below the strap the hips stand out further than the belt's line, and the cloth goes over them
    const over = P.array.slice();
    clear({ p: over }, meshes["body.skin"], 0.004);
    for (let i = 0; i < over.length; i++)
      P.array[i] = mix(P.array[i], over[i], ease(y0 - half, y0 - half - 0.012, P.getY(Math.floor(i / 3))));
    done(meshes[n]);
  }
  ctx.cut = { y0, half, ring, axis, fold, env, arms, o };
  for (const n of Object.keys(meshes)) if (isTop(n) || isLow(n)) shears(ctx, meshes[n], o);
  // Drawers never hang out below a tunic, nor stand outside its belt.
  const sm = meshes["garment.shorts"],
    tn = meshes["garment.tunic"];
  if (sm && tn && !low) {
    const q = cloth(tn).p;
    let hem = 9;
    for (let i = 1; i < q.length; i += 3) hem = Math.min(hem, q[i]);
    const p = cloth(sm).p,
      t = sm.geometry.index.array,
      left: number[] = [];
    for (let i = 0; i < t.length; i += 3)
      if ([0, 1, 2].every(c => p[t[i + c] * 3 + 1] > hem + 0.03 && p[t[i + c] * 3 + 1] < y0 - half - 0.05))
        left.push(t[i], t[i + 1], t[i + 2]);
    sm.geometry.setIndex(left);
  }
}
/** Cuts a garment's finished edges: bare shoulders and arms on a top, a ragged, toothed or slanted hem on what hangs lowest. */
function shears(ctx: any, m: any, o: any) {
  const { arms, axis } = ctx.cut,
    neck = joint(ctx, "neck_01"),
    at = (i: number): V => {
      const P = m.geometry.attributes.position;
      return [P.getX(i), P.getY(i), P.getZ(i)];
    };
  // `bare` is the line the cloth stops at: from beside the neck down to the armpit, on one side or both.
  const b = o.bare;
  if (b && isTop(m.name))
    trim(m, i => {
      const [x, y] = at(i),
        side = b.side === "left" ? x : b.side === "right" ? -x : Math.abs(x),
        k = clamp((side - b.neck[0]) / (b.arm[0] - b.neck[0]), -0.2, 1.6);
      return mix(b.neck[1], b.arm[1], k) + neck[1] - y;
    });
  if (o.sleeveless !== undefined && isTop(m.name)) {
    const w = armWeight(ctx, m);
    trim(m, i => {
      const p = at(i),
        A = arms[p[0] > 0 ? 0 : 1];
      // Under the arm the cut runs close to the chest, or what is left of the sleeve stands out in shards when the arm moves.
      const near = mix(0.3, 0.1, ease(0.02, 0.07, A.F1.c[1] - p[1]));
      return Math.max(o.sleeveless - dot(sub(p, A.F1.c), A.F1.a), 0.1 * (near - w[i]));
    });
  }
  // A skirt wrapped round and open below, from `top` under the belt to `wide` either way at the hem, about `turn` from the front.
  const q = o.slit;
  if (q && isLow(m.name)) {
    let foot = 9;
    for (let i = 0; i < m.geometry.attributes.position.count; i++) foot = Math.min(foot, at(i)[1]);
    const from = ctx.cut.y0 - q.top;
    trim(m, i => {
      const [x, y, z] = at(i),
        t = Math.atan2(x - axis[0], z - axis[2]) - q.turn,
        arc = Math.abs(Math.atan2(Math.sin(t), Math.cos(t))) * Math.hypot(x - axis[0], z - axis[2]);
      return arc + 1e-4 - q.wide * Math.pow(clamp((from - y) / (from - foot)), 0.8);
    });
    if (q.lining) lined(ctx, m, q);
  }
  const h = o.hem,
    low = waisted(ctx);
  if (h && (isLow(m.name) || !low)) {
    const w = armWeight(ctx, m);
    let foot = 9;
    for (let i = 0; i < w.length; i++) if (w[i] < 0.2) foot = Math.min(foot, at(i)[1]);
    trim(m, i => {
      if (w[i] > 0.2) return 1;
      const [x, y, z] = at(i),
        t = Math.atan2(x - axis[0], z - axis[2]),
        c = (t / TAU) * h.count,
        jag = h.torn
          ? Math.pow(noise(c, 0.5, 0.5, 51), 1.5) + 0.35 * noise(c * 3.1, 0.5, 0.5, 52)
          : Math.abs((((c % 1) + 1) % 1) * 2 - 1),
        slant = (h.slant ?? 0) * ease(-0.5, 0.9, Math.sin(t + (h.turn ?? 0)));
      return y - foot - 0.004 - h.deep * jag - slant;
    });
  }
}
/** What shows of the inside of an open skirt: a sheet in its own colour, hung well clear of the pleats, on the far side of the body. */
function lined(ctx: any, m: any, q: any) {
  const { axis, y0 } = ctx.cut;
  const g = m.geometry.clone(),
    { position: P, normal: N } = g.attributes,
    I = g.index.array;
  for (let i = 0; i < P.count; i++) {
    const x = P.getX(i) - axis[0],
      z = P.getZ(i) - axis[2],
      k = 1 - 0.05 / Math.hypot(x, z);
    P.setXYZ(i, axis[0] + x * k, P.getY(i) + 0.012, axis[2] + z * k);
    N.setXYZ(i, -N.getX(i), -N.getY(i), -N.getZ(i));
  }
  for (let i = 0; i < I.length; i += 3) [I[i], I[i + 1]] = [I[i + 1], I[i]];
  const under = new SkinnedMesh(g, new MeshStandardMaterial({ color: q.lining, roughness: 0.9 }));
  under.name = "garment.under";
  ctx.meshes[under.name] = under;
  trim(under, i => {
    const t = Math.atan2(P.getX(i) - axis[0], P.getZ(i) - axis[2]) - q.turn;
    return Math.min(Math.abs(Math.atan2(Math.sin(t), Math.cos(t))) - 1.35, (y0 - q.top - P.getY(i)) * 5);
  });
}
/** Keeps the part of a mesh where `keep` is positive, cutting straight through the triangles on the line. */
function trim(m: any, keep: (i: number) => number) {
  const g = m.geometry,
    A = g.attributes,
    n = A.position.count,
    d = Float64Array.from({ length: n }, (_, i) => keep(i)),
    names = Object.keys(A),
    rows: Record<string, number[]> = Object.fromEntries(names.map(k => [k, Array.from(A[k].array) as number[]])),
    cuts = new Map<string, number>(),
    k4 = A.skinIndex.itemSize,
    out: number[] = [];
  let next = n;
  const between = (a: number, b: number) => {
    const id = a < b ? a + "," + b : b + "," + a;
    if (cuts.has(id)) return cuts.get(id)!;
    const t = d[a] / (d[a] - d[b]);
    for (const k of names) {
      if (k === "skinIndex" || k === "skinWeight") continue;
      const s = A[k].itemSize;
      for (let c = 0; c < s; c++) rows[k].push(mix(rows[k][a * s + c], rows[k][b * s + c], t));
    }
    const w = new Map<number, number>();
    for (const [v, q] of [
      [a, 1 - t],
      [b, t],
    ])
      for (let c = 0; c < k4; c++) {
        const j = rows.skinIndex[v * k4 + c];
        w.set(j, (w.get(j) ?? 0) + rows.skinWeight[v * k4 + c] * q);
      }
    const l = [...w].sort((x, y) => y[1] - x[1]).slice(0, k4),
      sum = l.reduce((x, y) => x + y[1], 0) || 1;
    for (let c = 0; c < k4; c++) {
      rows.skinIndex.push(l[c]?.[0] ?? 0);
      rows.skinWeight.push((l[c]?.[1] ?? 0) / sum);
    }
    cuts.set(id, next);
    return next++;
  };
  const I = g.index.array;
  for (let i = 0; i < I.length; i += 3) {
    const v = [I[i], I[i + 1], I[i + 2]],
      ring: number[] = [];
    for (let e = 0; e < 3; e++) {
      const a = v[e],
        b = v[(e + 1) % 3];
      if (d[a] > 0) ring.push(a);
      if (d[a] > 0 !== d[b] > 0) ring.push(between(a, b));
    }
    for (let e = 2; e < ring.length; e++) out.push(ring[0], ring[e - 1], ring[e]);
  }
  for (const k of names)
    g.setAttribute(k, new BufferAttribute(new A[k].array.constructor(rows[k]), A[k].itemSize, A[k].normalized));
  g.setIndex(out);
}
/** Close curls: the scalp's cap stood off the head and broken into knots. */
export function curls(ctx: any, o: any) {
  const cap = ctx.meshes["hair.scalp"];
  if (!cap) return;
  cap.geometry = refineGarment(cap.geometry, 2);
  smoothSeams(cap.geometry);
  const P = cap.geometry.attributes.position,
    N = cap.geometry.attributes.normal,
    I = cap.geometry.index.array,
    head = joint(ctx, "head");
  // Distance to the hairline, so the mass rolls in at its edge.
  const key = (i: number) => [P.getX(i), P.getY(i), P.getZ(i)].map(v => Math.round(v * 2e4)).join(),
    uses = new Map<string, [number, number, number]>();
  for (let i = 0; i < I.length; i += 3)
    for (let e = 0; e < 3; e++) {
      const a = I[i + e],
        b = I[i + ((e + 1) % 3)],
        k = [key(a), key(b)].sort().join("|"),
        u = uses.get(k);
      u ? u[2]++ : uses.set(k, [a, b, 1]);
    }
  const rim: V[] = [];
  for (const [a, b, n] of uses.values())
    if (n === 1) for (const i of [a, b]) rim.push([P.getX(i), P.getY(i), P.getZ(i)]);
  console.log("curls", P.count, "rim", rim.length);
  const next: number[] = [];
  for (let i = 0; i < P.count; i++) {
    const p: V = [P.getX(i), P.getY(i), P.getZ(i)],
      n: V = [N.getX(i), N.getY(i), N.getZ(i)];
    let d = 9;
    for (const q of rim) d = Math.min(d, Math.hypot(q[0] - p[0], q[1] - p[1], q[2] - p[2]));
    const k = Math.pow(Math.min(1, d / (o.roll ?? 0.028)), 0.55),
      f = o.knot ?? 85,
      b = noise(p[0] * f, p[1] * f, p[2] * f, 7) - 0.5,
      b2 = noise(p[0] * f * 0.4, p[1] * f * 0.4, p[2] * f * 0.4, 8) - 0.5,
      up = ease(head[1] + 0.04, head[1] + 0.17, p[1]);
    const h = 0.002 + (o.tall ?? 0.03) * k * (0.72 + 0.38 * up) + k * (0.011 * b + 0.009 * b2) * (o.rough ?? 1);
    next.push(p[0] + n[0] * h, p[1] + n[1] * h, p[2] + n[2] * h);
  }
  for (let i = 0; i < P.count; i++) P.setXYZ(i, next[i * 3], next[i * 3 + 1], next[i * 3 + 2]);
  done(cap);
  {
    const tint = new Color(ctx.params["style.hairColor"]),
      col = new Float32Array(P.count * 3);
    for (let i = 0; i < P.count; i++) {
      const f = o.knot ?? 85,
        b = noise(P.getX(i) * f, P.getY(i) * f, P.getZ(i) * f, 7),
        k = 0.75 + 0.9 * ease(0.35, 0.75, b);
      col.set([tint.r * k, tint.g * k, tint.b * k], i * 3);
    }
    cap.geometry.setAttribute("color", new BufferAttribute(col, 3));
    cap.material = new MeshStandardMaterial({ color: 0xffffff, vertexColors: true, roughness: 0.95 });
    cap.material.name = "hair.curls";
  }
  for (const k of ["hair.main", "hair"]) delete ctx.meshes[k];
}
/** Neighbours over the welded surface. */
function links(m: any) {
  const P = m.geometry.attributes.position,
    I = m.geometry.index.array,
    at = new Map<string, number>(),
    weld = new Int32Array(P.count);
  let n = 0;
  for (let i = 0; i < P.count; i++) {
    const k = Math.round(P.getX(i) * 2e4) + "," + Math.round(P.getY(i) * 2e4) + "," + Math.round(P.getZ(i) * 2e4);
    let q = at.get(k);
    if (q === undefined) at.set(k, (q = n++));
    weld[i] = q;
  }
  const nb = Array.from({ length: n }, () => new Set<number>());
  for (let i = 0; i < I.length; i += 3)
    for (let e = 0; e < 3; e++) {
      const a = weld[I[i + e]],
        b = weld[I[i + ((e + 1) % 3)]];
      if (a !== b) {
        nb[a].add(b);
        nb[b].add(a);
      }
    }
  return { weld, n, nb };
}
let welded: any = null;
/** Cloth crowded into the armpit is let out into one soft hollow. */
function easeArmpit(m: any, w: Float32Array, near: (p: V) => number) {
  const P = m.geometry.attributes.position,
    L = (welded = ctxLinks(m)),
    x = new Float32Array(L.n * 3),
    k = new Float32Array(L.n);
  for (let i = 0; i < P.count; i++) {
    const q = L.weld[i];
    x.set([P.getX(i), P.getY(i), P.getZ(i)], q * 3);
    k[q] = near([P.getX(i), P.getY(i), P.getZ(i)]);
  }
  for (let r = 0; r < 30; r++) {
    const y = x.slice();
    for (let q = 0; q < L.n; q++) {
      if (k[q] < 0.02 || !L.nb[q].size) continue;
      for (let d = 0; d < 3; d++) {
        let s = 0;
        for (const o of L.nb[q]) s += y[o * 3 + d];
        x[q * 3 + d] = mix(y[q * 3 + d], s / L.nb[q].size, 0.6 * k[q]);
      }
    }
  }
  for (let i = 0; i < P.count; i++) {
    const q = L.weld[i];
    P.setXYZ(i, x[q * 3], x[q * 3 + 1], x[q * 3 + 2]);
  }
}
const ctxLinks = (m: any) => m.userData.links ?? links(m);
/** Joint weights run evenly from the trunk into the sleeve. */
function blendWeights(m: any, w: Float32Array) {
  const L = welded,
    A = m.geometry.attributes,
    k = A.skinIndex.itemSize;
  let W: Map<number, number>[] = Array.from({ length: L.n }, () => new Map()),
    go = new Float32Array(L.n);
  const n = new Float32Array(L.n);
  for (let i = 0; i < w.length; i++) {
    const q = L.weld[i];
    n[q]++;
    go[q] = Math.max(go[q], w[i]);
    for (let c = 0; c < k; c++) {
      const b = A.skinIndex.array[i * k + c],
        v = A.skinWeight.array[i * k + c];
      if (v) W[q].set(b, (W[q].get(b) ?? 0) + v);
    }
  }
  W.forEach((m, q) => m.forEach((v, b) => m.set(b, v / n[q])));
  for (let r = 0; r < 10; r++)
    W = W.map((m, q) => {
      if (go[q] < 0.03 || !L.nb[q].size) return m;
      const o = new Map<number, number>();
      m.forEach((v, b) => o.set(b, v * 0.4));
      const s = 0.6 / L.nb[q].size;
      for (const e of L.nb[q]) W[e].forEach((v, b) => o.set(b, (o.get(b) ?? 0) + v * s));
      return o;
    });
  for (let i = 0; i < w.length; i++) {
    const q = L.weld[i];
    if (go[q] < 0.03) continue;
    const l = [...W[q]].sort((x, y) => y[1] - x[1]).slice(0, k),
      sum = l.reduce((s, e) => s + e[1], 0) || 1;
    for (let c = 0; c < k; c++) {
      A.skinIndex.array[i * k + c] = l[c]?.[0] ?? 0;
      A.skinWeight.array[i * k + c] = (l[c]?.[1] ?? 0) / sum;
    }
  }
}
const mul3 = (a: V, k: number): V => [a[0] * k, a[1] * k, a[2] * k];

/** Texture-space position and normal of a mesh, with a rim so brushes never touch bare ground. */
export function chart(m: any, size: number, extra?: Float32Array) {
  const g = m.geometry,
    P = g.attributes.position.array,
    N = g.attributes.normal.array,
    U = g.attributes.uv.array,
    T = g.index.array,
    pos = new Float32Array(size * size * 3),
    nrm = new Float32Array(size * size * 3),
    own = new Float32Array(size * size),
    has = new Uint8Array(size * size);
  for (let i = 0; i < T.length; i += 3) {
    const v = [T[i], T[i + 1], T[i + 2]],
      x = v.map(k => U[k * 2] * size - 0.5),
      y = v.map(k => U[k * 2 + 1] * size - 0.5),
      D = (x[1] - x[0]) * (y[2] - y[0]) - (x[2] - x[0]) * (y[1] - y[0]);
    if (Math.abs(D) < 1e-9) continue;
    const x0 = clamp(Math.floor(Math.min(...x)) - 1, 0, size - 1),
      x1 = clamp(Math.ceil(Math.max(...x)) + 1, 0, size - 1),
      ya = clamp(Math.floor(Math.min(...y)) - 1, 0, size - 1),
      yb = clamp(Math.ceil(Math.max(...y)) + 1, 0, size - 1);
    for (let Y = ya; Y <= yb; Y++)
      for (let X = x0; X <= x1; X++) {
        const b = ((X - x[0]) * (y[2] - y[0]) - (x[2] - x[0]) * (Y - y[0])) / D,
          c = ((x[1] - x[0]) * (Y - y[0]) - (X - x[0]) * (y[1] - y[0])) / D,
          a = 1 - b - c,
          e = -0.02;
        const k = Y * size + X,
          inside = a >= e && b >= e && c >= e;
        if (!inside) continue;
        for (let d = 0; d < 3; d++) {
          pos[k * 3 + d] = a * P[v[0] * 3 + d] + b * P[v[1] * 3 + d] + c * P[v[2] * 3 + d];
          nrm[k * 3 + d] = a * N[v[0] * 3 + d] + b * N[v[1] * 3 + d] + c * N[v[2] * 3 + d];
        }
        if (extra) own[k] = a * extra[v[0]] + b * extra[v[1]] + c * extra[v[2]];
        has[k] = 1;
      }
  }
  for (let pass = 0; pass < 6; pass++) {
    const add: number[] = [];
    for (let k = 0; k < has.length; k++)
      if (!has[k]) {
        const X = k % size;
        for (const j of [X ? k - 1 : -1, X < size - 1 ? k + 1 : -1, k - size, k + size])
          if (j >= 0 && j < has.length && has[j]) {
            add.push(k, j);
            break;
          }
      }
    for (let i = 0; i < add.length; i += 2) {
      const [k, j] = [add[i], add[i + 1]];
      for (let d = 0; d < 3; d++) {
        pos[k * 3 + d] = pos[j * 3 + d];
        nrm[k * 3 + d] = nrm[j * 3 + d];
      }
      own[k] = own[j];
    }
    for (let i = 0; i < add.length; i += 2) has[add[i]] = 1;
  }
  return { pos, nrm, own, has, size };
}
const hash = (x: number, y: number, z: number, s: number) => {
  let h = Math.imul(x, 374761393) ^ Math.imul(y, 668265263) ^ Math.imul(z, 2147483647) ^ Math.imul(s, 1274126177);
  h = Math.imul(h ^ (h >>> 13), 1103515245);
  return ((h ^ (h >>> 16)) >>> 0) / 4294967296;
};
export const noise = (x: number, y: number, z: number, s = 0) => {
  const X = Math.floor(x),
    Y = Math.floor(y),
    Z = Math.floor(z),
    q = (t: number) => t * t * (3 - 2 * t),
    a = q(x - X),
    b = q(y - Y),
    c = q(z - Z);
  let v = 0;
  for (let i = 0; i < 8; i++) {
    const dx = i & 1,
      dy = (i >> 1) & 1,
      dz = i >> 2;
    v += hash(X + dx, Y + dy, Z + dz, s) * (dx ? a : 1 - a) * (dy ? b : 1 - b) * (dz ? c : 1 - c);
  }
  return v;
};
/** The garment's colour under the painter's brushes, plain or patterned, a little uneven and darker where it faces the ground. */
export function ground(
  ctx: any,
  m: any,
  plain: number[],
  size: number,
  print?: (p: V, arm: number, v: number) => number[] | null,
) {
  const C = chart(m, size, print && armWeight(ctx, m)),
    out = new Uint8ClampedArray(size * size * 4),
    seed = ctx.seed ?? 1;
  for (let k = 0; k < C.has.length; k++) {
    let v = 0,
      rgb = plain;
    if (C.has[k]) {
      const [x, y, z] = [C.pos[k * 3], C.pos[k * 3 + 1], C.pos[k * 3 + 2]],
        n = unit([C.nrm[k * 3], C.nrm[k * 3 + 1], C.nrm[k * 3 + 2]]);
      v = 0.05 * (noise(x * 30, y * 9, z * 30, seed + 9) - 0.5) - 0.1 * Math.max(0, -n[1]);
      rgb = print?.([x, y, z], C.own[k], (Math.floor(k / size) + 0.5) / size) ?? plain;
    }
    for (let c = 0; c < 3; c++) {
      const b = rgb[c],
        dark = b * (1 + v * 1.35) * (1 - 0.1 * Math.max(0, -v) * (c === 0 ? 1.2 : c === 2 ? -0.6 : 0.6)),
        lite = b + (1 - b) * v * (0.3 + 0.34 * b) * (c === 2 ? 0.9 : 1);
      out[k * 4 + c] = 255 * clamp(v < 0 ? dark : lite);
    }
    out[k * 4 + 3] = 255;
  }
  return { width: size, height: size, data: out };
}

/** Round the mouth and down the throat no stroke falls darker than a share of the skin's own tone: up close it reads as dirt. */
export function cleanSkin(ctx: any, m: any, size: number, px: any, tone: number[], f: any) {
  const C = chart(m, size),
    neck = joint(ctx, "neck_01"),
    T = 0.3 * tone[0] + 0.59 * tone[1] + 0.11 * tone[2];
  let n = 0;
  for (let k = 0; k < C.has.length; k++) {
    if (!C.has[k]) continue;
    const x = C.pos[k * 3],
      y = C.pos[k * 3 + 1],
      z = C.pos[k * 3 + 2];
    let go = 0;
    {
      const dx = Math.abs(x) / 0.045,
        dy = (y - f.mouthY) / 0.027,
        r = Math.hypot(dx, dy),
        lip = Math.max(Math.abs(x) / 0.0245, Math.abs(y - f.mouthY) / 0.0105);
      if (z > neck[2] + 0.05) go = (1 - ease(0.75, 1.1, r)) * ease(0.92, 1.12, lip);
    }
    if (y < f.chinY - 0.012 && y > neck[1] - 0.13 && z > neck[2] - 0.01 && Math.abs(x) < 0.12)
      go = Math.max(go, ease(f.chinY - 0.012, f.chinY - 0.03, y));
    if (go <= 0) continue;
    const l = 0.3 * px[k * 4] + 0.59 * px[k * 4 + 1] + 0.11 * px[k * 4 + 2],
      lo = T * (y > f.chinY - 0.012 ? 0.8 : 0.74);
    if (l >= lo) continue;
    n++;
    const want = lo - (lo - l) * 0.22;
    for (let c = 0; c < 3; c++) {
      const v = mix((px[k * 4 + c] * want) / (l || 1), (tone[c] * want) / T, 0.5);
      px[k * 4 + c] = mix(px[k * 4 + c], v, go);
    }
  }
  console.log("cleaned skin pixels", n, "mouth", f.mouthY.toFixed(3), "chin", f.chinY.toFixed(3));
}
