"""Weapons that none of the bodies the clips were made on holds, grown in a figure's right fist: a sword on fire, and a great spiked ball
on a shaft."""

import numpy as np

from light import ease, noise, srgb, unit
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
    rim = np.stack([mid + a[:, None] * side, mid + thick[:, None] * flat, mid - b[:, None] * side, mid - thick[:, None] * flat], 1)
    P = rim.reshape(-1, 3)
    i = np.arange(48)[:, None] * 4 + np.arange(4)
    j = np.arange(48)[:, None] * 4 + (np.arange(4) + 1) % 4
    I = np.concatenate([np.stack([i, i + 4, j], -1).reshape(-1, 3), np.stack([j, i + 4, j + 4], -1).reshape(-1, 3)])
    # out of the blade, whichever way round its edges went
    f = np.cross(P[I[:, 1]] - P[I[:, 0]], P[I[:, 2]] - P[I[:, 0]])
    if (f * (P[I].mean(1) - np.repeat(mid, 4, 0)[I[:, 0]])).sum() < 0:
        I = I[:, ::-1]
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
    mid = at + (long + big) * way
    n = 30
    for k in range(n):
        y = 1 - 2 * (k + 0.5) / n
        r, x = np.sqrt(1 - y * y), k * np.pi * (3 - 5**0.5)
        out = unit(y * way + r * (np.cos(x) * unit(np.cross(way, UP)) + np.sin(x) * np.cross(way, unit(np.cross(way, UP)))))
        if out @ way > -0.8:
            part.claw(1, mid + 0.95 * big * out, out, 0 * out + 1e-9, 0.52 * big, 0.145 * big, JW, 7)


KINDS = {"brand": brand, "star": star}
