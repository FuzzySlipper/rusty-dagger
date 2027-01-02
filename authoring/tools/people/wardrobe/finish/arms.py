"""Weapons that none of the bodies the clips were made on holds, grown in a figure's right fist: a sword on fire, a great spiked ball
on a shaft or on a chain, a club and a spear."""

import numpy as np
from scipy.spatial.transform import Rotation as Ro

import retarget
from glb import append
from light import ease, line, noise, srgb, unit
from remains import linear

UP = np.array([0, 1.0, 0])
TAU = 2 * np.pi
# the way a blade points from a fist, in the hand's own frame
POINTS = [0.47, 0.12, 0.87]


def iron(colour, seed):
    """worn black iron, pitted and rusted, bright where it is struck"""
    dark, rust = srgb(linear(colour)), srgb(linear("#5a3420"))

    def paint(p, kind, t, n):
        k = ease(0.15, 0.6, noise(p * 22, seed) + 0.5 * noise(p * 70, seed + 1))[:, None] * 0.45
        c = dark * (1 - k) + rust * k
        pit = ease(0.35, 0.6, noise(p * 120, seed + 2))[:, None]
        return c * (1 - 0.5 * pit) * np.where(kind == 1, 1.5 + 0.9 * t[:, 0], 1)[:, None]

    return paint


def wood(colour, seed):
    """a length of wood, its grain along it; `kind` 1 is iron, and 2 where it was sawn or split"""
    bark, metal = srgb(linear(colour)), iron("#6a6e76", seed + 7)

    def paint(p, kind, t, n):
        grain = line(t[:, 1] * 40 + 1.5 * noise(p * 14, seed), t[:, 0] * 5, seed + 1)
        c = bark * (1 + 0.38 * grain + 0.25 * noise(p * 26, seed + 2))[:, None] * (1 - 0.5 * ease(0.35, 0.6, noise(p * 45, seed + 3)))[:, None]
        pale = srgb(linear("#8a6238")) * (1 + 0.2 * noise(p * 60, seed + 4))[:, None]
        return np.select([(kind == 1)[:, None], (kind == 2)[:, None]], [metal(p, kind, t, n), pale], c)

    return paint


def edged(mid, a, b, thick, side, flat):
    """a blade along `mid`, as wide to one side as `a` says and to the other as `b`, its ridge `thick`"""
    rim = np.stack([mid + a[:, None] * side, mid + thick[:, None] * flat, mid - b[:, None] * side, mid - thick[:, None] * flat], 1)
    P, n = rim.reshape(-1, 3), len(mid) - 1
    i = np.arange(n)[:, None] * 4 + np.arange(4)
    j = np.arange(n)[:, None] * 4 + (np.arange(4) + 1) % 4
    I = np.concatenate([np.stack([i, i + 4, j], -1).reshape(-1, 3), np.stack([j, i + 4, j + 4], -1).reshape(-1, 3)])
    # out of the blade, whichever way round its edges went
    f = np.cross(P[I[:, 1]] - P[I[:, 0]], P[I[:, 2]] - P[I[:, 0]])
    return P, I if (f * (P[I].mean(1) - np.repeat(mid, 4, 0)[I[:, 0]])).sum() > 0 else I[:, ::-1]


def turned(part, at, way, profile, JW, kind=0, sides=16):
    """something turned on a lathe: `profile` gives how far along the way, and how thick"""
    s, r = np.array(profile, float).T
    part.tube(kind, at + s[:, None] * way, r, JW, sides)


def brand(part, at, hand, o, JW, seed):
    """a broad ragged blade, given back as a surface that can burn; its hilt of iron is the part's"""
    way, flat = unit(hand @ POINTS), unit(hand @ [0.0, 1.0, 0.0])
    side = unit(np.cross(way, flat))
    flat = np.cross(side, way)
    long, wide = o["long"], o["wide"]
    t = np.linspace(0, 1, 49)
    w = wide * np.interp(t, [0, 0.10, 0.50, 0.74, 0.90, 1], [0.34, 0.30, 0.44, 0.50, 0.27, 0.0])
    r = np.random.default_rng(seed)
    nick = lambda: w * (1 + 0.16 * np.abs(np.interp(t, np.linspace(0, 1, 17), r.normal(0, 1, 17))) - 0.06)
    a, b = nick(), nick()
    thick = 0.0085 * ease(1.0, 0.72, t)
    mid = at + (0.055 + long * t)[:, None] * way
    P, I = edged(mid, a, b, thick, side, flat)
    turned(part, at, way, [(-0.105, 0.0005), (-0.10, 0.017), (-0.085, 0.020), (-0.07, 0.012), (0.03, 0.0135), (0.05, 0.016), (0.062, 0.0005)], JW)
    for e in (1, -1):
        part.claw(1, at + 0.045 * way, e * side + 0.1 * way, way, 0.135, 0.017, JW)
        part.claw(1, at + 0.045 * way + e * 0.05 * side, e * 0.5 * side - way, e * side, 0.06, 0.011, JW)
    return dict(P=P, I=I, J=np.repeat(JW[0], len(P), 0), W=np.repeat(JW[1], len(P), 0))


def star(part, at, hand, o, JW, seed):
    """an iron ball set with spikes on a shaft"""
    way = unit(hand @ POINTS)
    long, big = o["long"], o["big"]
    turned(part, at, way, [(-0.20, 0.0005), (-0.195, 0.024), (-0.165, 0.026), (-0.15, 0.0165), (long, 0.0185)], JW, 2)
    a = np.linspace(0, np.pi, 17)
    turned(part, at, way, [(long + big * (1 - np.cos(x)), max(big * np.sin(x), 0.0005)) for x in a], JW, 0, 26)
    turned(part, at, way, [(long - 0.07, 0.0005), (long - 0.065, 0.032), (long - 0.02, 0.026), (long + 0.03, 0.060)], JW, 0)
    spikes(part, at + (long + big) * way, big, way, JW)


def spikes(part, mid, big, way, JW, n=30):
    """spikes all over a ball but where it hangs from"""
    across = unit(np.cross(way, UP))
    for k in range(n):
        y = 1 - 2 * (k + 0.5) / n
        r, x = np.sqrt(1 - y * y), k * np.pi * (3 - 5**0.5)
        out = unit(y * way + r * (np.cos(x) * across + np.sin(x) * np.cross(way, across)))
        if out @ way > -0.8:
            part.claw(1, mid + 0.95 * big * out, out, 0 * out + 1e-9, 0.52 * big, 0.145 * big, JW, 7)


def club(part, at, hand, o, JW, seed):
    """a young tree's trunk, thick and knotted at the end that strikes, sawn off there"""
    way = unit(hand @ POINTS)
    r, long, big = np.random.default_rng(seed), o["long"], o["big"]
    side = unit(np.cross(way, UP))
    up = np.cross(side, way)
    t = np.linspace(0, 1, 40)
    thick = np.interp(t, [0, 0.03, 0.30, 0.72, 1], [0.010, 0.021, 0.024, 0.84 * big, big]) * (1 + 0.07 * np.sin(t * 31) * ease(0.3, 0.6, t))
    bend = 0.035 * np.sin(t * 5.2) * ease(0.25, 0.6, t)
    line_ = at + (-0.22 + (long + 0.22) * t)[:, None] * way + bend[:, None] * side
    part.tube(0, line_, thick, JW, 14)
    part.tube(2, line_[-1] + np.array([0, 0.004, 0.005, 0.005, 0.006])[:, None] * way, big * np.array([1, 0.9, 0.6, 0.3, 0.0005]), JW, 14)
    for k in range(o.get("knots", 9)):
        u, a = r.uniform(0.52, 0.97), r.uniform(0, TAU)
        out = np.cos(a) * side + np.sin(a) * up
        root = np.array([np.interp(u, t, line_[:, c]) for c in range(3)]) + 0.82 * np.interp(u, t, thick) * out
        knob = r.uniform(0.22, 0.38) * big
        part.tube(0, root + np.array([0, 0.5, 0.9, 1.1])[:, None] * knob * 1.2 * (out + 0.3 * way), knob * np.array([1.3, 1.0, 0.75, 0.6]), JW, 8)
        part.tube(2, root + np.array([1.1, 1.14])[:, None] * knob * 1.2 * (out + 0.3 * way), knob * np.array([0.6, 0.001]), JW, 8)


def spear(part, at, hand, o, JW, seed):
    """a long shaft with a broad barbed head, held straight through the fist some way behind its middle"""
    way, flat = hand[:, 2], hand[:, 1]
    side = unit(np.cross(way, flat))
    flat = np.cross(side, way)
    ahead, behind, wide = o["long"], o.get("behind", 0.6), o["wide"]
    turned(part, at, way, [(-behind, 0.0005), (-behind + 0.01, 0.015), (0, 0.0165), (ahead, 0.0150)], JW, 0, 10)
    for k in range(4):
        turned(part, at, way, [(ahead - 0.10 + 0.024 * k + x, 0.0165 + 0.0045 * np.sin(np.pi * x / 0.022)) for x in np.linspace(0, 0.022, 4)], JW, 2, 10)
    t = np.linspace(0, 1, 25)
    mid = at + (ahead - 0.03 + o.get("head", 0.34) * t)[:, None] * way
    w = wide * np.interp(t, [0, 0.10, 0.16, 0.24, 0.55, 1], [0.24, 0.26, 1.0, 0.72, 0.46, 0.0])
    P, I = edged(mid, w, w, 0.020 * np.interp(t, [0, 0.16, 1], [1.0, 0.75, 0.05]), side, flat)
    st = np.repeat(np.stack([0.3 * t, 0 * t], 1), 4, 0)
    # each face flat, so its ridge and edges stay sharp
    F = P[I].reshape(-1, 3)
    u = np.stack([(F - at) @ way, (F - at) @ side], 1)
    part.add(1, F, np.arange(len(F)).reshape(-1, 3), u, st[I].reshape(-1, 2), tuple(np.repeat(v, len(F), 0) for v in JW))


def chain(at, hand, o):
    """the joints of what hangs from a handle: where the chain begins, and where the ball is on it"""
    way = unit(hand @ POINTS)
    return {"chain_01": at + o["long"] * way, "chain_02": at + (o["long"] + o["chain"]) * way}


def flail(part, at, hand, o, JW, seed):
    """a spiked ball on a chain at the end of a handle; `swung` lets it hang"""
    way = unit(hand @ POINTS)
    side = unit(np.cross(way, UP))
    up = np.cross(side, way)
    long, far, big = o["long"], o["chain"], o["big"]
    turned(part, at, way, [(-0.17, 0.0005), (-0.165, 0.021), (-0.13, 0.023), (-0.12, 0.0165), (long - 0.03, 0.0175)], JW, 2)
    turned(part, at, way, [(long - 0.07, 0.0005), (long - 0.065, 0.024), (long - 0.01, 0.022), (long + 0.008, 0.0005)], JW, 0)
    links = max(round(far / 0.040), 2)
    a = np.linspace(0, TAU, 11)
    for k in range(links):
        u = (k + 0.5) / links
        across = side if k % 2 else up
        way_round = at + (long + far * u) * way + np.cos(a)[:, None] * 0.030 * way + np.sin(a)[:, None] * 0.0135 * across
        part.tube(0, way_round, 0.0046, part.weights({"chain_01": 1 - ease(0.4, 1, u), "chain_02": ease(0.4, 1, u)}, 1), 6)
    ball = part.weights({"chain_02": 1}, 1)
    b = np.linspace(0, np.pi, 17)
    turned(part, at, way, [(long + far + big * (1 - np.cos(x)) * 1.15, max(big * np.sin(x), 0.0005)) for x in b], ball, 0, 24)
    spikes(part, at + (long + far + 1.15 * big) * way, big, way, ball, 26)


def swung(j, buf, clip, loops):
    """hangs the chain from its handle in a clip, as its weight and the handle's own way swing it; where the clip `loops`, its end runs
    on into its beginning"""
    a = clip["samplers"][0]["input"]
    T = retarget.read(j, bytes(buf), a).ravel().astype(float)
    n, _, P0, _ = retarget.world(j, bytes(buf))
    _, R, P, par = retarget.world(j, bytes(buf), clip, T)
    one, two = n["chain_01"], n["chain_02"]
    hand = R[par[one]]
    first = P0[two][0] - P0[one][0]
    far = np.linalg.norm(first)
    # the ball's weight is a little beyond its joint
    long = np.array([far, 0.6 * far])
    fine, rounds = 12, 4 if loops else 1
    top = P[one]
    step = (T[1] - T[0]) / fine
    x = np.array([top[0] - UP * long[0], top[0] - UP * long.sum()])
    was, ways = x.copy(), []
    for lap in range(rounds):
        ways = []
        for f in range(len(T)):
            last = top[f - 1] if f else top[-2] if lap else top[0]
            for k in range(fine):
                x, was = x + (x - was) * 0.9965 - UP * 9.8 * step**2, x
                held = last + (top[f] - last) * (k + 1) / fine
                for _ in range(6):
                    off = held - x[0]
                    x[0] += unit(off) * (np.linalg.norm(off) - long[0])
                    d = x[1] - x[0]
                    # the ball is the heavy end
                    x = x + np.array([0.75, -0.25])[:, None] * unit(d) * (np.linalg.norm(d) - long[1])
            ways.append([unit(x[0] - top[f]), unit(x[1] - x[0])])
    ways = np.array(ways)
    above = hand
    for node, w in ((one, ways[:, 0]), (two, ways[:, 1])):
        # carried along without a turn about itself, so it never flips over
        turn = [retarget.onto(first, w[0])]
        for p, q in zip(w[:-1], w[1:]):
            turn.append(retarget.onto(p, q) * turn[-1])
        turn = Ro.concatenate(turn)
        if loops:
            gap = (turn[-1].inv() * turn[0]).as_rotvec()
            turn = turn * Ro.from_rotvec(np.linspace(0, 1, len(T))[:, None] * gap)
        R0 = retarget.world(j, bytes(buf))[1][node][0]
        now = turn * R0
        q = (above.inv() * now).as_quat()
        q[1:] *= np.where(np.cumprod(np.sign((q[1:] * q[:-1]).sum(1))) < 0, -1, 1)[:, None]
        clip["samplers"].append({"input": a, "output": append(j, buf, q.astype("<f4"), 5126, "VEC4"), "interpolation": "LINEAR"})
        clip["channels"].append({"sampler": len(clip["samplers"]) - 1, "target": {"node": node, "path": "rotation"}})
        above = now


KINDS = {"brand": brand, "star": star, "flail": flail, "club": club, "spear": spear}
# what is mostly wood
WOODEN = ("club", "spear")
