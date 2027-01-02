"""Fur for any figure with a skeleton. A coat is a list of patches, the first over all of it and each later one laid over those before it;
a patch says where it is and what the hair is like there. The hair lies along the limbs, away from the head, unless a patch says `way`:
[out to the side, up, ahead]. What is short is painted
on the skin as strokes, and what is long grows from it besides as solid tufts of a few triangles each, with no cut-out pictures.

What a patch may say of its hair: `long` (metres), `color` (by the skin) and `tip`, `wide` (of a tuft, metres), `lift` (how far it stands
off, as a share of its length), `dense` (tufts beside one another, 1 to cover the skin), `loose` (how freely it strays) and `bare` (1 for
skin that grows none).
Where it is, all of these together: `on` (the joints it goes with, as a pattern), `facing` ([x, y, z] and the least and full share of the
surface's own way that must lie along it), `between` (two joints, or one pair for each side without its _l or _r, and the stretch from the
first to the second, 0 to 1), `near` (a joint, a place from it, and the radius within which it is full and beyond which it ends; on both
sides alike), and `rough` (how ragged its edge is)."""

import re

import numpy as np
from scipy.sparse import coo_matrix, diags
from scipy.spatial import cKDTree

from light import ease, line, noise, srgb, strokes, unit

OWN = dict(long=0.03, wide=0.014, lift=0.28, dense=1.0, loose=0.16, bare=0.0, color="#4a2f1c", tip="#7a5232")
# hair no longer than this is only painted
SHORT = 0.015
# joints that only help the skin along go as the one they hang from does
HELPERS = re.compile("^h_|twist|^eye|breast")


def linear(c):
    c = np.array([int(c[i : i + 2], 16) for i in (1, 3, 5)]) / 255
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


class Coat:
    def __init__(s, patches, names, at, parent, seed):
        s.patches, s.names, s.at, s.seed = patches, names, at, seed
        s.ways = np.array([s._way(n, parent) for n in names])

    def _way(s, n, parent):
        """the way hair lies by a joint: along its bone, and away from the head"""
        while HELPERS.search(n):
            n = parent[n]
        up = ["head"]
        while up[-1] in parent:
            up.append(parent[up[-1]])
        if n in up:
            k = up.index(n)
            a, b = (up[k - 1], n) if k else (n, up[1])
            return unit(s.at[b] - s.at[a] + 1e-9)
        ends = [s.at[c] for c in s.names if parent.get(c) == n and not HELPERS.search(c)]
        return unit((np.mean(ends, 0) - s.at[n] if ends else s.at[n] - s.at[parent[n]]) + 1e-9)

    def flow(s, q, nose=None, turns=12):
        """the way the hair lies at each point of a surface; on a head it parts at the nose"""
        d = np.einsum("vk,vkc->vc", q["W"], s.ways[q["J"]]) + [0, -0.25, 0]
        if nose is not None:
            head = (q["W"] * (q["J"] == s.names.index("head"))).sum(1)[:, None]
            d = d * (1 - head) + head * (unit(q["P"] - nose) + [0, -0.1, -0.5])
        d = s.led(d, q)
        flat = lambda d: unit(d - (d * q["N"]).sum(1, keepdims=True) * q["N"] + 1e-9)
        n = len(d)
        _, k = np.unique(q["P"].round(5), axis=0, return_inverse=True)
        k = k.ravel()
        I = k[q["I"]]
        a, b = I[:, [0, 1, 2, 1, 2, 0]].ravel(), I[:, [1, 2, 0, 0, 1, 2]].ravel()
        m = k.max() + 1
        L = coo_matrix((np.ones(len(a)), (a, b)), (m, m)).tocsr()
        L = diags(1 / np.maximum(np.asarray(L.sum(1)).ravel(), 1)) @ L
        gather = coo_matrix((np.ones(n), (k, np.arange(n))), (m, n)).tocsr()
        gather = diags(1 / np.asarray(gather.sum(1)).ravel()) @ gather
        d = flat(d)
        for _ in range(turns):
            d = flat(0.3 * d + 0.7 * (L @ (gather @ d))[k])
        return d

    def led(s, d, q):
        """ways for the hair at each point of a surface, turned to where the patches there say it lies"""
        for k, o in enumerate(s.patches):
            if "way" in o:
                m = s._where(o, k, q["P"], q["N"], s.share(q))[:, None]
                side = np.where(q["P"][:, :1] < 0, -1, 1) * [1, 0, 0] + [0, 1, 1]
                d = d * (1 - m) + unit(np.array(o["way"], float)) * side * m
        return d

    def _where(s, o, k, p, n, share):
        m = np.ones(len(p))
        if "on" in o:
            m = m * share(o["on"])
        if "facing" in o:
            way, lo, hi = o["facing"]
            m = m * ease(lo, hi, n @ unit(np.array(way, float)))
        if "between" in o:
            a, b, lo, hi = o["between"]
            pairs = [(a, b)] if a in s.at else [(f"{a}_{e}", f"{b}_{e}") for e in "lr"]
            on = 0
            for a, b in pairs:
                w = s.at[b] - s.at[a]
                t = (p - s.at[a]) @ w / (w @ w)
                side = 1 if len(pairs) == 1 else (p[:, 0] * np.sign(s.at[a][0]) > 0)
                on = np.maximum(on, ease(lo - 0.08, lo + 0.08, t) * ease(hi + 0.08, hi - 0.08, t) * side)
            m = m * on
        if "near" in o:
            j, c, r0, r1 = o["near"]
            v = p - s.at[j]
            v = np.linalg.norm(np.stack([np.abs(v[:, 0]), v[:, 1], v[:, 2]], 1) - [abs(c[0]), *c[1:]], axis=1)
            m = m * ease(r1, r0, v)
        rag = 0.7 * noise(p * 16, s.seed + 31 * k) + 0.5 * noise(p * 48, s.seed + 31 * k + 1)
        return ease(0.25, 0.75, m + o.get("rough", 0.35) * rag * (m > 0.02) * (m < 0.98))

    def look(s, p, n, share, own=OWN):
        """what the hair is like at each place, `share` telling how much of it goes with the joints of a pattern"""
        out = {}
        for k, o in enumerate(s.patches):
            o = own | o if k == 0 else o
            m = s._where(o, k, p, n, share)
            for c in own:
                if c in o:
                    v = linear(o[c])[None] if c in ("color", "tip") else float(o[c])
                    w = m[:, None] if c in ("color", "tip") else m
                    out[c] = np.broadcast_to(v, (len(p), 3) if c in ("color", "tip") else len(p)) if k == 0 else out[c] * (1 - w) + v * w
        return out

    def share(s, q, take=lambda v: v):
        """how much of a surface goes with the joints of a pattern, at its points or wherever `take` takes that"""
        return lambda on: take((q["W"] * np.array([bool(re.search(on, x)) for x in s.names])[q["J"]]).sum(1))


def undercoat(p, n, way, o, seed):
    """the skin's own colours under the hair: short fur as strokes, and the shade between tufts where it is long"""
    who, edge, across = strokes(p, n, way, 0.021, 0.0021, np.random.default_rng(seed), 0.0036, stray=0.24)
    each = np.random.default_rng(seed + 1).random(len(p))[who]
    up = np.clip(0.5 * each + 0.5 * edge + 0.22 * across - 0.14, 0, 1)
    # between tufts there is only their shade
    under = ease(SHORT * 0.9, SHORT * 1.2, o["long"] * np.minimum(o["dense"], 1)) * (1 - o["bare"])
    under = under * (0.35 + 0.65 * ease(0.022, 0.060, o["long"]))
    up = up * (1 - 0.65 * under)
    c = srgb(o["color"]) * (1 - up[:, None]) + srgb(o["tip"]) * up[:, None]
    c = c * (0.80 + 0.34 * each * edge + 0.12 * noise(p * 11, seed + 2))[:, None] * (1 - 0.40 * under[:, None])
    hide = srgb(o["color"]) * (1 + 0.16 * noise(p * 30, seed + 3) + 0.12 * noise(p * 95, seed + 4))[:, None]
    hide = hide * (1 - 0.45 * ease(0.05, 0.0, np.abs(noise(p * [60, 42, 60], seed + 5))))[:, None]
    b = o["bare"][:, None]
    return c * (1 - b) + hide * b


def planted(P, N, I, room, seed):
    """places over a surface, each as far from the rest as `room`, given at its points, says: triangles and weights in them"""
    r = np.random.default_rng(seed)
    gap = room[I].mean(1)
    A = np.linalg.norm(np.cross(P[I[:, 1]] - P[I[:, 0]], P[I[:, 2]] - P[I[:, 0]]), axis=1) / 2
    want = np.where(np.isfinite(gap), A / gap**2, 0)
    many = int(want.sum() * 5)
    if not many:
        return np.zeros(0, int), np.zeros((0, 3))
    t = r.choice(len(I), many, p=want / want.sum())
    w = r.dirichlet([1, 1, 1], len(t))
    p = np.einsum("tk,tkc->tc", w, P[I[t]])
    n = np.einsum("tk,tkc->tc", w, N[I[t]])
    g = gap[t]
    free = np.ones(len(t), bool)
    near = cKDTree(p).query_ball_point(p, g, workers=4)
    keep = []
    for i in range(len(t)):
        if free[i]:
            keep.append(i)
            k = np.array(near[i])
            free[k[n[k] @ n[i] > 0.2]] = False
    return t[keep], w[keep]


def tufts(q, way, o, seed):
    """solid tufts over a surface whose points have a way for the hair and a look; each is a strip that comes to a point and follows
    the skin. Gives a part whose points carry their own colours, to go under the picture `strands` draws, and the triangle each grows
    `from`, or None where no hair is long enough."""
    P, N, I = q["P"], q["N"], q["I"]
    with np.errstate(divide="ignore"):
        room = o["wide"] * 0.84 / np.sqrt(o["dense"] * np.maximum(1 - o["bare"], 0) * (o["long"] > SHORT))
    t, w = planted(P, N, I, room, seed)
    if not len(t):
        return None
    r = np.random.default_rng(seed + 1)
    at = lambda v: np.einsum("tk,tk...->t...", w, v[I[t]])
    p, n, d = at(P), unit(at(N)), unit(at(way))
    long, wide, lift, loose = (at(o[k]) for k in ("long", "wide", "lift", "loose"))
    m = len(p)
    long = long * r.uniform(0.7, 1.3, m)
    wide = wide * r.uniform(0.8, 1.25, m)
    a = r.normal(0, 1, m) * loose
    side = np.cross(n, d)
    d, side = d * np.cos(a)[:, None] + side * np.sin(a)[:, None], side * np.cos(a)[:, None] - d * np.sin(a)[:, None]
    lift = lift * r.uniform(0.5, 1.5, m)
    curl = r.normal(0, 1, m) * (0.10 + loose * 0.5)
    shade = np.exp(r.normal(0, 0.16, m))[:, None] * (1 + r.normal(0, 0.035, (m, 3)))
    root, tip = at(o["color"]), at(o["tip"])
    # short fur is one coat, and long fur locks that part
    deep = ease(0.022, 0.060, long)[:, None]
    root = root + (tip - root) * 0.45 * (1 - deep)
    tree = cKDTree(P)
    rows = np.clip(np.ceil(long / 0.038).astype(int), 2, 5)
    strip = r.integers(0, 8, m)
    out = {k: [] for k in ("P", "N", "uv", "C", "J", "W", "I", "from")}
    first = 0
    for R in np.unique(rows):
        s = np.flatnonzero(rows == R)
        u = np.linspace(0, 1, R + 1)
        ridge = long[s] > 0.055
        mid, nn = np.zeros((len(s), R + 1, 3)), np.zeros((len(s), R + 1, 3))
        for k, v in enumerate(u):
            L = long[s] * v
            c = p[s] + d[s] * L[:, None] + side[s] * (curl[s] * long[s] * v * v)[:, None]
            # laid over the skin as it finds it there, and a little loose of it
            _, i = tree.query(c, workers=4)
            own = (N[i] * n[s]).sum(1) > 0
            ns = np.where(own[:, None], N[i], n[s])
            high = ((c - P[i]) * ns).sum(1)
            want = long[s] * lift[s] * (1.5 * v - 0.75 * v * v) + 0.0015 - (0.004 if k == 0 else 0)
            follow = np.clip(1.25 - long[s] / 0.16, 0.35, 0.95) * own
            over = want - np.where(own, high, 0)
            mid[:, k] = c + ns * np.where(over > 0, over, over * follow)[:, None]
            nn[:, k] = ns
        for _ in range(2):
            mid[:, 1:-1] = 0.5 * mid[:, 1:-1] + 0.25 * (mid[:, :-2] + mid[:, 2:])
        half = np.interp(u, [0, 0.3, 0.65, 1], [0.40, 0.5, 0.34, 0.0]) if R > 2 else np.array([0.42, 0.46, 0.0])
        for cols, pick in ((2, ~ridge), (3, ridge)):
            z = np.flatnonzero(pick)
            if not len(z):
                continue
            x = np.linspace(-1, 1, cols)
            M, Q, S = mid[z], nn[z], s[z]
            along = unit(np.gradient(M, axis=1))
            across = unit(np.cross(Q, along))
            face = unit(np.cross(along, across))
            # rows of points, then the one at the tip
            V = M[:, :-1, None] + across[:, :-1, None] * (half[:-1, None] * x)[None, :, :, None] * wide[S][:, None, None, None]
            V = V + face[:, :-1, None] * ((1 - np.abs(x)) * (cols > 2) * 0.22 * half[:-1, None])[None, :, :, None] * wide[S][:, None, None, None]
            NN = unit(0.75 * Q[:, :-1, None] + 0.45 * face[:, :-1, None] + across[:, :-1, None] * (x * 0.55)[None, None, :, None])
            V = np.concatenate([V.reshape(len(z), -1, 3), M[:, -1:]], 1)
            NN = np.concatenate([NN.reshape(len(z), -1, 3), unit(0.75 * Q[:, -1:] + 0.45 * face[:, -1:])], 1)
            lane = np.r_[np.tile((x + 1) / 2, R), 0.5]
            far = np.r_[np.repeat(u[:-1], cols), 1.0]
            uv = np.stack([(strip[S][:, None] + 0.08 + 0.84 * lane) / 8, np.broadcast_to(0.02 + 0.96 * far, (len(z), len(far)))], -1)
            k = ease(0.05, 0.95, far)[None, :, None]
            C = (root[S][:, None] * (1 - k) + tip[S][:, None] * k) * shade[S][:, None] * (1 - (0.14 + 0.24 * deep[S]) * (1 - ease(0, 0.45, far))[None])[..., None]
            g = np.arange(R * cols).reshape(R, cols)
            f = [(g[i, c], g[i + 1, c], g[i, c + 1]) for i in range(R - 1) for c in range(cols - 1)]
            f += [(g[i, c + 1], g[i + 1, c], g[i + 1, c + 1]) for i in range(R - 1) for c in range(cols - 1)]
            f += [(g[-1, c], R * cols, g[-1, c + 1]) for c in range(cols - 1)]
            n_ = V.shape[1]
            # a tuft goes with the skin at its root
            best = I[t[S], w[S].argmax(1)]
            out["P"].append(V.reshape(-1, 3))
            out["N"].append(NN.reshape(-1, 3))
            out["uv"].append(uv.reshape(-1, 2))
            out["C"].append(np.clip(C, 0, 1).reshape(-1, 3))
            out["from"].append(np.repeat(t[S], n_))
            out["J"].append(np.repeat(q["J"][best], n_, 0))
            out["W"].append(np.repeat(q["W"][best], n_, 0))
            out["I"].append((np.array(f)[None] + (first + np.arange(len(z)) * n_)[:, None, None]).reshape(-1, 3))
            first += n_ * len(z)
    out = {k: np.concatenate(v) for k, v in out.items()}
    print("   fur:", m, "tufts", len(out["I"]), "triangles")
    return out


def strands(size=512, seed=0):
    """the picture every tuft wears: eight of them side by side, root at the top, streaked with hair; near white, for the colours are
    the tufts' own"""
    y, x = np.mgrid[0:size, 0:size] / size
    lane = x * 8
    own = np.floor(lane)
    u = lane - own - 0.5
    # strands draw together toward the tip
    v = u / (1 - 0.55 * y) * 0.62
    f = lambda k, s: line((v * k + own * 37 + 0.35 * np.sin(y * 3 + own)).ravel(), (y * 1.6 + own * 11).ravel(), s).reshape(size, size)
    c = 0.78 + 0.20 * f(7, seed + 1) + 0.18 * f(17, seed + 2) + 0.10 * f(34, seed + 3)
    gap = ease(0.14, 0.0, np.abs(f(9, seed + 4))) * ease(0.1, 0.5, y)
    c = c * (1 - 0.55 * gap) * (1 - 0.30 * ease(0.34, 0.5, np.abs(u)))
    return np.repeat(np.clip(c, 0, 1)[..., None], 3, -1)
