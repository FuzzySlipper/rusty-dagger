"""A head of some other stuff in a person's place, with two hollows to look out of: a skull of iron, or a beaked face of ice. It is
built up of round forms that run into one another, as an animal's is (muzzle.py). Places are metres in the head's own frame: x is out
to either side, y up, z ahead, from the middle of the skull."""

import numpy as np

from light import ease
from muzzle import V, both, egg, join, less, rod


class Skull:
    """a helm in the form of one: a smooth crown with a ridge over hollow eyes, cheeks, and teeth shut tight"""

    step = 0.0026

    def __init__(s, neck, thick):
        s.neck, s.thick = neck, thick

    def whole(s, q):
        d = egg(q, V(0, 0.034, -0.010), V(0.078, 0.085, 0.098))
        d = join(d, rod(q, V(0, 0.018, 0.078), V(0.054, 0.026, 0.050), 0.0145, 0.013), 0.007)
        d = join(d, rod(q, V(0.060, -0.010, 0.040), V(0.030, -0.034, 0.078), 0.0115, 0.011), 0.008)
        d = join(d, rod(q, V(0, -0.050, 0.064), V(0.020, -0.052, 0.056), 0.024, 0.021), 0.012)
        d = join(d, rod(q, V(0.058, -0.040, 0.008), V(0.030, -0.096, 0.054), 0.016, 0.016), 0.010)
        d = join(d, rod(q, V(0, -0.104, 0.070), V(0.026, -0.098, 0.056), 0.016, 0.015), 0.010)
        return join(d, rod(q, V(0, -0.02, -0.02), s.neck - V(0, 0.03, 0), 0.94 * s.thick, 1.03 * s.thick), 0.02)

    def hollow(s, q):
        """the eyes, drawn down at their inner ends, and the nose"""
        v = q - V(0.030, -0.006, 0.084)
        t = 0.26
        u = np.stack([v[:, 0] * np.cos(t) + v[:, 1] * np.sin(t), v[:, 1] * np.cos(t) - v[:, 0] * np.sin(t), v[:, 2]], 1)
        nose = np.minimum(egg(q, V(0.006, -0.042, 0.090), V(0.0065, 0.010, 0.026)), egg(q, V(0, -0.030, 0.088), V(0.0055, 0.014, 0.026)))
        return np.minimum(egg(u, V(0, 0, 0), V(0.0215, 0.0155, 0.044)), nose)

    def shut(s, p):
        """how near the gaps between its teeth a place is, 0 to 1, and the line they meet along"""
        q = both(p)
        teeth = (q[:, 1] < -0.058) & (q[:, 1] > -0.096) & (q[:, 2] > 0.030) & (q[:, 0] < 0.046)
        gap = np.abs(np.mod(q[:, 0] + 0.005, 0.010) - 0.005)
        return teeth * np.clip(1.4 - np.minimum(gap, np.abs(q[:, 1] + 0.077)) / 0.0017, 0, 1)

    def form(s, p):
        q = both(p)
        return less(s.whole(q), s.hollow(q), 0.003) + 0.003 * s.shut(p)


class Beak:
    """a face that runs down to a point over an open throat, all of it planes"""

    step = 0.0036

    def __init__(s, neck, thick):
        s.neck, s.thick = neck, thick

    def shut(s, p):
        """the sockets of its eyes, and its throat"""
        q = both(p)
        throat = ease(0.056, 0.030, q[:, 2]) * ease(-0.045, -0.065, q[:, 1]) * ease(-0.02, 0.01, q[:, 2])
        return np.maximum(0.9 * ease(0.011, 0.004, s.hollow(q)), 0.6 * throat)

    def whole(s, q):
        d = egg(q, V(0, 0.036, -0.012), V(0.074, 0.084, 0.096))
        d = join(d, rod(q, V(0, 0.030, 0.082), V(0.060, 0.050, 0.048), 0.013), 0.010)
        d = join(d, rod(q, V(0, 0.020, 0.080), V(0, -0.108, 0.120), 0.025, 0.007), 0.014)
        d = join(d, rod(q, V(0.054, -0.010, 0.052), V(0.016, -0.080, 0.098), 0.020, 0.007), 0.010)
        d = join(d, rod(q, V(0.052, -0.030, 0.006), V(0.014, -0.098, 0.050), 0.015, 0.011), 0.010)
        return join(d, rod(q, V(0, -0.02, -0.02), s.neck - V(0, 0.03, 0), 0.94 * s.thick, 1.03 * s.thick), 0.02)

    def hollow(s, q):
        v = q - V(0.032, 0.008, 0.088)
        t = 0.42
        u = np.stack([v[:, 0] * np.cos(t) + v[:, 1] * np.sin(t), v[:, 1] * np.cos(t) - v[:, 0] * np.sin(t), v[:, 2]], 1)
        return egg(u, V(0, 0, 0), V(0.020, 0.0075, 0.030))

    def form(s, p):
        q = both(p)
        return less(s.whole(q), s.hollow(q), 0.003)


KINDS = {"skull": Skull, "beak": Beak}
