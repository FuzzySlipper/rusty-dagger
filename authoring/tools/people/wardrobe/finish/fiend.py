"""The heads of the daedra, with mouths that are cut open, teeth and eyes as an animal's has (muzzle.py): a demon's, and a crocodile's. What
grows no hair is painted as the rest of the figure is, so either goes on a skin of any stuff."""

import numpy as np

from light import ease
from muzzle import Beast, V, egg, join, less, rod

FAR = lambda q: np.full(len(q), 1.0)


class Demon(Beast):
    """a long face under a crest: a brow drawn down over the eyes, cheeks that stand out, slits for a nose, a grin and a pointed chin"""

    step = 0.0030
    low, high = V(-0.135, -0.175, -0.15), V(0.135, 0.165, 0.175)
    look_at, slant, open = (0.033, 0.011), 0.42, 0.0052
    eye, cheek = 0.0120, 0.043
    corner, upper, lower = (-0.046, 0.030), (-0.055, 0.118), (-0.089, 0.104)
    lip_color, rim_color, nose_color = "#2a1210", "#160a08", "#160a08"
    above = [(0.111, -0.0045, 0.010, 0.0026, 0), (0.109, -0.0115, 0.013, 0.0030, 0), (0.105, -0.0195, 0.023, 0.0044, 0.05), (0.096, 0.003, 0.014, 0.0044, 0), (0.083, 0.003, 0.016, 0.0046, 0), (0.069, 0.004, 0.013, 0.0044, 0), (0.055, 0.005, 0.011, 0.0040, 0)]
    below = [(0.099, -0.0040, 0.009, 0.0024, 0), (0.098, -0.0105, 0.011, 0.0027, 0), (0.094, -0.0180, 0.019, 0.0040, 0.05), (0.084, 0.003, 0.012, 0.0038, 0), (0.071, 0.004, 0.011, 0.0038, 0), (0.058, 0.005, 0.010, 0.0040, 0)]
    tusks = ()

    def __init__(s, neck, thick):
        s.thick = thick
        super().__init__(neck)

    def whole(s, q):
        d = egg(q, V(0, 0.034, -0.014), V(0.074, 0.080, 0.092))
        d = join(d, rod(q, V(0, 0.010, 0.094), V(0.064, 0.046, 0.046), 0.0155, 0.0110), 0.010)
        # the crest, in steps
        d = join(d, rod(q, V(0, 0.036, 0.088), V(0, 0.120, 0.000), 0.0135, 0.0100), 0.014)
        d = d + 0.0022 * np.sin(q[:, 1] * 420 - q[:, 0] * 260) * ease(0.030, 0.050, q[:, 1]) * ease(0.050, 0.020, q[:, 0]) * ease(-0.02, 0.02, q[:, 2])
        d = join(d, rod(q, V(0.064, -0.008, 0.038), V(0.026, -0.030, 0.088), 0.0145, 0.0100), 0.010)
        d = join(d, rod(q, V(0, 0.006, 0.086), V(0, -0.034, 0.108), 0.0190, 0.0175), 0.014)
        d = join(d, rod(q, V(0.030, -0.040, 0.048), V(0.009, -0.045, 0.100), 0.0220, 0.0170), 0.012)
        d = join(d, rod(q, V(0.050, -0.042, 0.006), V(0.013, -0.106, 0.084), 0.0200, 0.0135), 0.010)
        d = join(d, rod(q, V(0, -0.104, 0.084), V(0, -0.160, 0.096), 0.0155, 0.0040), 0.012)
        # a fin of an ear each side
        d = join(d, rod(q * [1, 1, 0.8], V(0.062, 0.002, 0.000), V(0.116, 0.030, -0.022), 0.0150, 0.0015), 0.012)
        return join(d, rod(q, V(0, -0.02, -0.02), s.neck - V(0, 0.03, 0), 0.94 * s.thick, 1.03 * s.thick), 0.02)

    def hollow(s, q):
        mouth = join(egg(q, V(0, -0.070, 0.056), V(0.033, 0.023, 0.046)), egg(q, V(0, -0.074, 0.092), V(0.016, 0.014, 0.018)), 0.008)
        return np.minimum(mouth, s.nostrils(q))

    def tongue(s, q):
        return rod(q * [0.62, 1, 1], (0, -0.082, 0.036), (0, -0.087, 0.084), 0.0085, 0.0055)

    def nose(s, q):
        return FAR(q)

    def nostrils(s, q):
        v = q - V(0.0085, -0.026, 0.120)
        u = np.stack([v[:, 0] * 0.9 - v[:, 1] * 0.43, v[:, 1] * 0.9 + v[:, 0] * 0.43, v[:, 2]], 1)
        return egg(u, V(0, 0, 0), V(0.0036, 0.0110, 0.0130))


class Tyrant(Demon):
    """a demon's, its jaw all but shut, with two fangs outside its lips"""

    lower, open = (-0.0665, 0.112), 0.0042
    above = [(0.103, -0.0205, 0.027, 0.0040, 0.05), (0.092, 0.0010, 0.016, 0.0042, 0), (0.076, 0.0010, 0.014, 0.0042, 0), (0.061, 0.000, 0.012, 0.0040, 0)]
    below = [(0.066, 0.0010, 0.012, 0.0038, 0)]

    def hollow(s, q):
        return s.nostrils(q)

    def tongue(s, q):
        return FAR(q)


class Croc(Beast):
    """a crocodile's, short and very broad: eyes that stand up out of it, and a long mouth all but shut, its teeth outside its lips"""

    step = 0.0032
    low, high = V(-0.150, -0.155, -0.16), V(0.150, 0.125, 0.235)
    look_at, slant, open = (0.055, 0.056), 0.28, 0.0078
    eye, cheek = 0.0150, 0.200
    corner, upper, lower = (-0.026, 0.005), (-0.044, 0.190), (-0.050, 0.185)
    lip_color, rim_color, nose_color = "#1e2410", "#14180a", "#3c4a20"
    # how far ahead, how long, how thick
    above = [(0.180, 0.017, 0.0050), (0.160, 0.024, 0.0062), (0.137, 0.015, 0.0052), (0.114, 0.021, 0.0060), (0.091, 0.013, 0.0050), (0.068, 0.016, 0.0052)]
    below = [(0.170, 0.021, 0.0058), (0.148, 0.014, 0.0050), (0.125, 0.019, 0.0058), (0.102, 0.012, 0.0048), (0.080, 0.014, 0.0050)]

    def __init__(s, neck, thick):
        s.thick = thick
        super().__init__(neck)

    def whole(s, q):
        w = [0.56, 1, 1]
        d = egg(q, V(0, 0.014, -0.022), V(0.098, 0.066, 0.096))
        d = join(d, rod(q * w, V(0, 0.000, 0.040), V(0, -0.022, 0.155), 0.046, 0.034), 0.026)
        d = join(d, rod(q * w, V(0, -0.056, 0.000), V(0, -0.066, 0.146), 0.040, 0.026), 0.016)
        d = join(d, egg(q, V(0.072, -0.040, 0.008), V(0.042, 0.050, 0.058)), 0.024)
        d = join(d, egg(q, V(0.055, 0.052, 0.030), V(0.026, 0.026, 0.032)), 0.012)
        d = join(d, rod(q, V(0.030, 0.062, 0.058), V(0.084, 0.078, 0.024), 0.0095, 0.0085), 0.010)
        d = join(d, rod(q, V(0.022, 0.030, 0.070), V(0.016, 0.010, 0.160), 0.0110, 0.0090), 0.014)
        d = join(d, egg(q, V(0.018, 0.004, 0.172), V(0.016, 0.013, 0.018)), 0.010)
        # hide in knobs
        d = d - 0.0022 * np.sin(q[:, 0] * 210 + 1.2) * np.sin(q[:, 2] * 190) * np.sin(q[:, 1] * 200 + 0.6)
        return join(d, rod(q, V(0, -0.02, -0.03), s.neck - V(0, 0.03, 0), 1.25 * s.thick, 1.12 * s.thick), 0.05)

    def hollow(s, q):
        return s.nostrils(q)

    def tongue(s, q):
        return FAR(q)

    def nose(s, q):
        return FAR(q)

    def nostrils(s, q):
        return egg(q, V(0.0190, 0.0100, 0.186), V(0.0055, 0.0045, 0.0090))

    def teeth(s):
        out = []
        for upper, row in ((True, s.above), (False, s.below)):
            e = -1 if upper else 1
            for z, long, thick in row:
                x = np.linspace(0, 0.14, 400)
                p = s.rim(z, upper, x)
                out.append((p + V(-0.35 * thick, -e * 0.003, 0), V(0.28, e, 0.05), V(-1, 0, 0), long, thick, "tooth"))
        return [(r * m, w * m, b * m, *q) for r, w, b, *q in out for m in (V(1, 1, 1), V(-1, 1, 1))]


KINDS = {"demon": Demon, "tyrant": Tyrant, "croc": Croc}
