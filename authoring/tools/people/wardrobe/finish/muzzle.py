"""An animal's head in place of a person's: a wolf's or a boar's, each built up of round forms that run into one another, its mouth cut
open, with eyes, ears, teeth and tusks. Its hair is the coat's (fur.py), and what is bare it paints itself. Places are metres in the
head's own frame: x is out to either side, y up, z ahead, from the middle of the skull."""

import numpy as np

from fur import linear
from light import ease, noise, srgb, unit

TAU = 2 * np.pi
V = lambda *a: np.array(a, float)


def both(p):
    return np.stack([np.abs(p[:, 0]), p[:, 1], p[:, 2]], 1)


def egg(p, c, r):
    """about how far outside an egg-shaped form a place is"""
    q = (p - c) / r
    k = np.linalg.norm(q, axis=1)
    return k * (k - 1) / np.maximum(np.linalg.norm(q / r, axis=1), 1e-6)


def rod(p, a, b, ra, rb=None):
    """a round bar from a to b, as thick as ra there and rb here"""
    a, b = np.array(a, float), np.array(b, float)
    t = np.clip((p - a) @ (b - a) / ((b - a) @ (b - a)), 0, 1)
    return np.linalg.norm(p - a - t[:, None] * (b - a), axis=1) - (ra + ((ra if rb is None else rb) - ra) * t)


def join(a, b, k):
    """two forms run into one, smoothly over k"""
    h = np.clip(0.5 + 0.5 * (b - a) / k, 0, 1)
    return b * (1 - h) + a * h - k * h * (1 - h)


def less(a, b, k):
    """a form with another taken out of it"""
    return -join(-a, b, k)


def skinned(f, lo, hi, step):
    """the surface where f is nothing, as points and triangles: one point in each cell it passes through"""
    n = np.ceil((hi - lo) / step).astype(int) + 1
    ax = [lo[c] + step * np.arange(n[c]) for c in range(3)]
    G = np.stack(np.meshgrid(*ax, indexing="ij"), -1).reshape(-1, 3)
    d = np.concatenate([f(g) for g in np.array_split(G, 1 + len(G) // 400000)]).reshape(n)
    s = d < 0
    sides = [(i, j, k) for i in (0, 1) for j in (0, 1) for k in (0, 1)]
    at = lambda v, c: v[tuple(slice(o, m - 1 + o) for o, m in zip(c, n))]
    count = sum(at(s, c).astype(int) for c in sides)
    cell = np.argwhere((count > 0) & (count < 8))
    num = np.full(n - 1, -1)
    num[tuple(cell.T)] = np.arange(len(cell))
    total, many = np.zeros((len(cell), 3)), np.zeros(len(cell))
    for a in sides:
        for c in range(3):
            if a[c]:
                continue
            b = tuple(1 if i == c else v for i, v in enumerate(a))
            x, y = d[tuple((cell + a).T)], d[tuple((cell + b).T)]
            cut = (x < 0) != (y < 0)
            t = np.where(cut, x / np.where(cut, x - y, 1), 0)
            total += cut[:, None] * (np.array(a) + t[:, None] * np.eye(3)[c])
            many += cut
    P = lo + (cell + total / many[:, None]) * step
    F = []
    for c in range(3):
        e, g = (c + 1) % 3, (c + 2) % 3
        a = np.moveaxis(s, (c, e, g), (0, 1, 2))
        m = np.moveaxis(num, (c, e, g), (0, 1, 2))
        for way in (1, 0):
            q = np.argwhere((a[:-1, 1:-1, 1:-1] == bool(way)) & (a[1:, 1:-1, 1:-1] != bool(way)))
            i, j, k = q[:, 0], q[:, 1] + 1, q[:, 2] + 1
            o = np.stack([m[i, j - 1, k - 1], m[i, j, k - 1], m[i, j, k], m[i, j - 1, k]], 1)
            o = o if way else o[:, ::-1]
            F += [o[:, [0, 1, 2]], o[:, [0, 2, 3]]]
    return P, np.concatenate(F)


class Beast:
    """what both kinds share; a kind gives its forms, its mouth's corner and lips, and where its eyes and ears are"""

    eye, cheek = 0.0125, 0.047

    def __init__(s, neck):
        s.neck = neck
        s.lids = None
        # the eye lies as deep as the face is there
        z = np.linspace(0.15, 0, 301)
        x, y = s.look_at
        d = s.whole(np.stack([0 * z + x, 0 * z + y, z], 1))
        s.lids = V(x, y, z[np.argmax(d < 0)] - s.eye * 0.55)

    def lips(s, p):
        """how deep in the open mouth a place is: under the upper lip, over the lower one and within the cheeks"""
        c = V(0, *s.corner)
        up, low = V(0, *s.upper) - c, V(0, *s.lower) - c
        nu = unit(V(0, -up[2], up[1]) * -1)
        nl = unit(V(0, -low[2], low[1]) * -1)
        return np.minimum.reduce([-(p - c) @ nu, (p - c) @ nl, s.cheek - p[:, 0]])

    def form(s, p):
        """how far outside the head a place is"""
        q = both(p)
        d = s.whole(q)
        d = less(d, -s.lips(q), 0.005)
        d = less(d, s.hollow(q), 0.006)
        d = join(d, s.tongue(q), 0.003)
        E = s.lids
        v = q - E
        d = join(d, np.linalg.norm(v, axis=1) - s.eye - 0.0042, 0.007)
        # the opening between the lids, higher at its outer end
        t = s.slant
        u = np.stack([v[:, 0] * np.cos(t) + v[:, 1] * np.sin(t), v[:, 1] * np.cos(t) - v[:, 0] * np.sin(t), v[:, 2]], 1)
        d = less(d, egg(u, V(0.001, -0.0005, s.eye + 0.002), V(0.0125, s.open, 0.0125)), 0.0015)
        return less(d, np.linalg.norm(v, axis=1) - s.eye + 0.0012, 0.001)

    def rim(s, z, upper):
        """where the lip is at so far ahead: a point on its edge, on the side of +x"""
        x = np.linspace(0, 0.09, 200)
        c, e = V(0, *s.corner), V(0, *(s.upper if upper else s.lower))
        y = c[1] + (e[1] - c[1]) * (z - c[2]) / (e[2] - c[2]) + (0.004 if upper else -0.004)
        d = s.whole(np.stack([x, 0 * x + y, 0 * x + z], 1))
        return V(x[np.argmax(d > 0)], y, z)

    def teeth(s):
        """root, way, bend, length and thickness of each, on both sides; the last says what it is made of"""
        out = []
        for upper, row in ((True, s.above), (False, s.below)):
            for z, inward, long, thick, lean in row:
                p = s.rim(z, upper)
                e = -1 if upper else 1
                # a front tooth is given by how far out it stands instead
                root = V(-inward if inward < 0 else max(p[0] - inward, 0.002), p[1] - e * 0.004, p[2])
                out.append((root, V(lean, e, 0.10), V(0, 0, -1), long, thick, "tooth"))
        for root, way, bend, long, thick in s.tusks:
            out.append((V(*root), V(*way), V(*bend), long, thick, "tusk"))
        return [(r * m, w * m, b * m, *q) for r, w, b, *q in out for m in (V(1, 1, 1), V(-1, 1, 1))]

    def wet(s, p):
        """how much of a place is mouth, lip, tongue and nose: what grows no hair"""
        q = both(p)
        inside = ease(-0.0035, 0.001, s.lips(q)) * ease(s.corner[1] - 0.016, s.corner[1] - 0.006, q[:, 2])
        tongue = ease(0.003, 0.0, s.tongue(q))
        nose = ease(0.0045, 0.0015, s.nose(q))
        return np.maximum.reduce([inside, tongue, ease(0.002, 0.0, s.hollow(q))]), tongue, nose

    def rims(s, p):
        """how near the edge of an eye a place is"""
        v = both(p) - s.lids
        return ease(s.eye + 0.008, s.eye + 0.001, np.linalg.norm(v, axis=1)) * ease(-0.004, 0.004, v[:, 2])

    def bald(s, p):
        inside, _, nose = s.wet(p)
        return np.maximum.reduce([inside, nose, s.rims(p)])

    def paint(s, p, n, c, seed):
        """the head's colours over what the coat painted"""
        mix = lambda a, b, k: a * (1 - k[:, None]) + b * k[:, None]
        inside, tongue, nose = s.wet(p)
        q = both(p)
        c = mix(c, srgb(linear(s.rim_color)), 0.9 * s.rims(p))
        deep = s.lips(q)
        gum = srgb(linear("#a8483f")) * (1 + 0.2 * noise(p * 160, seed))[:, None]
        wall = mix(gum, srgb(linear("#2a0c0c"))[None], ease(0.008, 0.03, deep) * 0.9)
        wall = mix(wall, srgb(linear("#170607"))[None], ease(s.corner[1] + 0.055, s.corner[1] + 0.005, p[:, 2]))
        lip = mix(srgb(linear(s.lip_color))[None], wall, ease(-0.0002, 0.0022, deep))
        c = mix(c, lip, inside)
        t = srgb(linear("#b4443c")) * (1 - 0.35 * ease(0.004, 0.0, q[:, 0]) + 0.15 * noise(p * 300, seed + 1))[:, None]
        c = mix(c, t, tongue)
        pad = srgb(linear(s.nose_color)) * (1 + 0.16 * noise(p * 420, seed + 2) + 0.14 * noise(p * 60, seed + 3))[:, None]
        pad = mix(pad, srgb(linear("#120809"))[None], ease(0.004, -0.001, s.nostrils(q)))
        return mix(c, pad, nose)


class Wolf(Beast):
    look_at, slant, open = (0.036, 0.027), 0.58, 0.0048
    corner, upper, lower = (-0.040, 0.030), (-0.030, 0.170), (-0.098, 0.140)
    nose_color, lip_color, rim_color = "#1b1718", "#2a1614", "#1c0f0a"
    # how far ahead, how far in from the lip (or out from the middle, less than nothing), how long, how thick, how far out it leans
    above = [(0.166, -0.0035, 0.008, 0.0026, 0), (0.163, -0.010, 0.010, 0.003, 0.1), (0.152, 0.004, 0.032, 0.0062, 0.12), (0.134, 0.004, 0.011, 0.0045, 0), (0.118, 0.004, 0.012, 0.005, 0), (0.101, 0.005, 0.014, 0.006, 0), (0.083, 0.006, 0.013, 0.006, 0), (0.066, 0.008, 0.010, 0.0055, 0)]
    below = [(0.143, -0.003, 0.007, 0.0024, 0), (0.141, -0.0085, 0.008, 0.0026, 0), (0.134, 0.0035, 0.025, 0.0056, 0.12), (0.116, 0.004, 0.009, 0.0042, 0), (0.101, 0.004, 0.010, 0.0046, 0), (0.084, 0.005, 0.011, 0.0052, 0), (0.067, 0.006, 0.010, 0.0052, 0)]
    tusks = ()
    # foot, tip, how wide, and the way its hollow faces
    ear = (V(0.052, 0.070, -0.030), V(0.090, 0.188, -0.062), 0.034, V(0.62, 0.10, 0.78))

    def whole(s, q):
        d = egg(q, V(0, 0.030, -0.030), V(0.074, 0.066, 0.090))
        d = join(d, egg(q, V(0.046, -0.016, 0.004), V(0.036, 0.048, 0.056)), 0.030)
        muzzle = join(rod(q, (0, 0.010, 0.050), (0, 0.000, 0.156), 0.042, 0.0255), rod(q, (0.020, -0.020, 0.060), (0.014, -0.016, 0.152), 0.022, 0.0185), 0.016)
        d = join(d, muzzle, 0.030)
        d = join(d, rod(q, (0.013, 0.036, 0.072), (0.049, 0.050, 0.041), 0.0125, 0.009), 0.018)
        # the snarl bunches the skin beside the nose
        folds = 0.0016 * np.sin(q[:, 2] * 420 + q[:, 0] * 260 - q[:, 1] * 300) * ease(0.060, 0.085, q[:, 2]) * ease(0.155, 0.125, q[:, 2]) * ease(-0.020, 0.0, q[:, 1])
        d = d + folds
        d = join(d, s.nose(q), 0.005)
        jaw = join(rod(q, (0.040, -0.040, -0.005), (0.011, -0.108, 0.128), 0.028, 0.0155), egg(q, V(0, -0.112, 0.132), V(0.019, 0.017, 0.018)), 0.014)
        jaw = join(jaw, egg(q, V(0, -0.085, 0.055), V(0.034, 0.022, 0.075)), 0.016)
        d = join(d, jaw, 0.010)
        return join(d, rod(q, V(0, -0.02, -0.055), s.neck, 0.062, 0.070), 0.045)

    def hollow(s, q):
        return join(egg(q, V(0, -0.066, 0.075), V(0.026, 0.030, 0.072)), egg(q, V(0, -0.092, 0.118), V(0.0115, 0.011, 0.024)), 0.01)

    def tongue(s, q):
        return rod(q * [0.62, 1, 1], (0, -0.078, 0.040), (0, -0.096, 0.122), 0.0105, 0.0075)

    def nose(s, q):
        d = join(egg(q, V(0, 0.006, 0.177), V(0.0185, 0.0125, 0.0135)), egg(q, V(0.009, 0.001, 0.177), V(0.0115, 0.0105, 0.012)), 0.005)
        return less(d, s.nostrils(q), 0.003)

    def nostrils(s, q):
        return egg(q, V(0.0095, 0.0005, 0.190), V(0.0042, 0.0045, 0.010))


class Boar(Beast):
    look_at, slant, open = (0.041, 0.028), 0.62, 0.0043
    corner, upper, lower = (-0.050, 0.040), (-0.052, 0.177), (-0.098, 0.130)
    nose_color, lip_color, rim_color = "#96484c", "#5e2e2a", "#2a120c"
    cheek = 0.041
    above = [(0.149, -0.005, 0.007, 0.003, 0), (0.147, -0.014, 0.009, 0.0035, 0), (0.118, 0.005, 0.010, 0.005, 0), (0.100, 0.005, 0.011, 0.0055, 0), (0.082, 0.006, 0.011, 0.006, 0)]
    below = [(0.136, -0.004, 0.011, 0.0034, 0), (0.133, -0.0115, 0.012, 0.0036, 0.05), (0.094, 0.005, 0.010, 0.0052, 0), (0.078, 0.006, 0.010, 0.0055, 0)]
    # the great ones of the lower jaw turn up beside the snout, and a short one rides above each
    tusks = [((0.021, -0.088, 0.112), (1.0, 0.42, 0.10), (-0.35, 1.7, -0.15), 0.082, 0.0098), ((0.030, -0.040, 0.118), (1.0, 0.25, 0.1), (-0.3, 1.5, 0), 0.036, 0.0075)]
    ear = (V(0.058, 0.066, -0.030), V(0.100, 0.176, -0.048), 0.032, V(0.70, 0.0, 0.72))

    def whole(s, q):
        d = egg(q, V(0, 0.032, -0.032), V(0.077, 0.068, 0.092))
        d = join(d, egg(q, V(0.052, -0.024, 0.000), V(0.040, 0.056, 0.060)), 0.032)
        d = join(d, rod(q, (0, 0.008, 0.045), (0, -0.018, 0.143), 0.053, 0.036), 0.030)
        d = join(d, rod(q, (0.012, 0.036, 0.076), (0.055, 0.052, 0.042), 0.0155, 0.0105), 0.016)
        # rings of skin over the snout
        d = d + 0.0013 * np.sin(q[:, 2] * 520 - q[:, 1] * 150) * ease(0.075, 0.095, q[:, 2]) * ease(0.160, 0.143, q[:, 2]) * ease(-0.03, 0.0, q[:, 1])
        d = join(d, s.nose(q), 0.006)
        jaw = join(rod(q, (0.042, -0.046, -0.005), (0.013, -0.108, 0.114), 0.032, 0.0185), egg(q, V(0, -0.110, 0.118), V(0.023, 0.018, 0.020)), 0.014)
        jaw = join(jaw, egg(q, V(0, -0.088, 0.050), V(0.038, 0.024, 0.072)), 0.016)
        d = join(d, jaw, 0.012)
        # the gum that holds the tusk
        d = join(d, egg(q, V(0.022, -0.088, 0.110), V(0.013, 0.012, 0.016)), 0.008)
        return join(d, rod(q, V(0, -0.02, -0.055), s.neck, 0.068, 0.078), 0.05)

    def hollow(s, q):
        return join(egg(q, V(0, -0.072, 0.080), V(0.028, 0.026, 0.066)), egg(q, V(0, -0.094, 0.112), V(0.013, 0.010, 0.018)), 0.01)

    def tongue(s, q):
        return rod(q * [0.60, 1, 1], (0, -0.080, 0.040), (0, -0.097, 0.108), 0.011, 0.0075)

    def nose(s, q):
        v = q - V(0, -0.020, 0.177)
        # a flat round plate, leaning back at its top
        u = np.stack([v[:, 0], v[:, 1] * 0.985 + v[:, 2] * 0.17, v[:, 2] * 0.985 - v[:, 1] * 0.17], 1)
        r = np.sqrt((u[:, 0] / 1.12) ** 2 + u[:, 1] ** 2)
        d = np.hypot(np.maximum(r - 0.031, 0), np.maximum(np.abs(u[:, 2]) - 0.004, 0)) - 0.0055
        return less(d, s.nostrils(q), 0.003)

    def nostrils(s, q):
        return egg(q, V(0.0145, -0.017, 0.190), V(0.0075, 0.0100, 0.016))


KINDS = {"wolf": Wolf, "boar": Boar}


def ear(beast, e):
    """one ear as a cupped leaf with two faces: points, triangles, flat places and, for each, how far up, across, and which face"""
    foot, tip, wide, out = beast.ear
    m = V(e, 1, 1)
    up = np.linspace(0, 1, 15)
    x = np.linspace(-1, 1, 11)
    way = unit(tip - foot)
    out = unit(out - way * (out @ way))
    side = np.cross(way, out)
    long = np.linalg.norm(tip - foot)
    w = wide * (1 - up) ** 0.62 * (0.80 + 0.75 * np.sin(np.pi * np.clip(up * 1.25, 0, 1)) * 0.6)
    w[-1] = 0.0004
    curl = 1.25 * (1 - 0.45 * up)
    c = foot + way * (long * up)[:, None] - out * (0.014 * np.sin(np.pi * up))[:, None]
    P, flat, uv, kind, I = [], [], [], [], []
    for k, off in ((0, 0.0016), (1, -0.0016)):
        a = x[None] * curl[:, None]
        r = (w / np.sin(np.minimum(curl, 1.5)))[:, None]
        q = c[:, None] + side * (r * np.sin(a))[..., None] - out * (r * (np.cos(a) - np.cos(curl)[:, None]) * 0.9)[..., None]
        q = q + out * off
        g = np.arange(q.shape[0] * q.shape[1]).reshape(q.shape[:2]) + sum(len(z) for z in P)
        i, j, l, n = (z.ravel() for z in (g[:-1, :-1], g[:-1, 1:], g[1:, :-1], g[1:, 1:]))
        t = np.concatenate([np.stack([i, j, l], 1), np.stack([j, n, l], 1)])
        P.append((q * m).reshape(-1, 3))
        I.append(t if (k == 0) == (e < 0) else t[:, ::-1])
        flat.append(np.stack([np.broadcast_to(x, q.shape[:2]) * w[:, None] + k * wide * 4, np.repeat(up[:, None] * long, len(x), 1)], -1).reshape(-1, 2))
        uv.append(np.stack([np.repeat(up[:, None], len(x), 1), np.broadcast_to(x, q.shape[:2])], -1).reshape(-1, 2))
        kind.append(np.full(len(t), k))
    return np.concatenate(P), np.concatenate(I), flat, np.concatenate(uv), np.concatenate(kind)


def eyeball(beast, e, colour):
    """one eye: points, ways, colours and triangles of the ball, and of the ring round its pupil"""
    r, c = beast.eye, beast.lids * [e, 1, 1]
    rings = np.radians([0, 7, 13, 14, 24, 36, 37, 46, 60, 80, 105])
    hue = [0, 0, 0, 2, 1, 2, 3, 3, 3, 3, 3]
    dye = np.array([linear("#050303"), linear(colour), linear(colour) * 0.45, linear("#5a2c18")])
    t = np.linspace(0, TAU, 21)
    look = unit(V(0.10 * e, 0.0, 1))
    u = unit(np.cross(V(0, 1, 0), look))
    v = np.cross(look, u)
    # a beast's pupil stands a little upright
    n = np.array([[look * np.cos(a) + (u * np.cos(b) * (0.75 if a < 0.3 else 1) + v * np.sin(b)) * np.sin(a) for b in t] for a in rings])
    n = unit(n)
    g = np.arange(n.shape[0] * n.shape[1]).reshape(n.shape[:2])

    def band(a, b):
        i, j, k, l = (z.ravel() for z in (g[a:b, :-1], g[a:b, 1:], g[a + 1 : b + 1, :-1], g[a + 1 : b + 1, 1:]))
        return np.concatenate([np.stack([i, k, j], 1), np.stack([j, k, l], 1)])

    C = np.repeat(dye[hue], len(t), 0)
    N = n.reshape(-1, 3)
    return dict(P=c + r * N, N=N, C=C), np.concatenate([band(0, 3), band(5, 10)]), band(3, 5)
