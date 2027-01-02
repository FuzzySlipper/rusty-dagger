"""beast.py ID BOOK DIR: what no human body has, as the recipe's `beast` says. DIR/laid.glb (or pigment.glb, if there are no `remains`)
-> DIR/beast.glb: bat wings on joints of their own, claws on fingers and toes, a tree's bark, thorns, twigs and leaves, limbs of
other lengths (`limbs`), horns, matted `locks`, a weapon grown in the fist (`arm`), or an animal's head, tail and coat (`head`,
`tail`, `coat`; muzzle.py, fur.py). Its light is painted on afterwards (light.py). Places are in the rest pose, in metres, before
the recipe's `build`."""

import json
import re
import sys
from pathlib import Path

import numpy as np

import arms
import fiend
import fur
import living
import mask
import muzzle
import retarget
import steed
from glb import append, prune, read, write
from scipy.ndimage import gaussian_filter, maximum_filter, zoom
from scipy.spatial import cKDTree
from light import ease, noise, normals, raster, srgb, unit
from remains import TAU, Figure, Round, boxed, cut_along, laid_out, linear, spread

UP = np.array([0, 1.0, 0])
AHEAD = np.array([0, 0, 1.0])


def mix(a, b, t):
    return a + (b - a) * t


def curve(points, n):
    """n points along a smooth way through the ones given"""
    p = np.asarray(points, float)
    p = np.concatenate([[2 * p[0] - p[1]], p, [2 * p[-1] - p[-2]]])
    t = np.linspace(0, len(p) - 3, n)
    i = np.minimum(t.astype(int), len(p) - 4)
    f = (t - i)[:, None]
    a, b, c, d = (p[i + k] for k in range(4))
    return 0.5 * (2 * b + (c - a) * f + (2 * a - 5 * b + 4 * c - d) * f**2 + (3 * b - a - 3 * c + d) * f**3)


class Part:
    """pieces of one part: their points, triangles, flat places in metres, joints, and what the painter asks of each: its kind and
    two numbers of its own"""

    def __init__(s, fig):
        body = fig.part("Character")
        s.skin, s.near = body, cKDTree(body["P"])
        s.fig, s.q, s.flat, s.kinds, s.at = fig, {k: [] for k in ("P", "N", "J", "W", "I", "st")}, [], [], 0

    def weights(s, pairs, n):
        """the same joints for n points: {name: share}"""
        return s.each([pairs] * n)

    def worn(s, p):
        """joints for points that go with the skin they lie on"""
        out = []
        for i in s.near.query(np.atleast_2d(p), 10)[1]:
            w = {}
            for j, v in zip(s.skin["J"][i].ravel(), s.skin["W"][i].ravel()):
                w[s.fig.names[j]] = w.get(s.fig.names[j], 0) + v / 10
            out.append(w)
        return out

    def each(s, pairs):
        J, W = np.zeros((len(pairs), 4), int), np.zeros((len(pairs), 4))
        for i, p in enumerate(pairs):
            p = sorted(((k, v) for k, v in p.items() if v > 1e-4), key=lambda x: -x[1])[:4]
            for c, (k, v) in enumerate(p):
                J[i, c], W[i, c] = s.fig.names.index(k), v
        return J, W / W.sum(1, keepdims=True)

    def add(s, kind, P, I, flat, st, JW, N=None):
        for k, v in zip(s.q, (P, normals(P, I) if N is None else N, *JW, np.asarray(I) + s.at, st)):
            s.q[k].append(np.asarray(v))
        s.q["N"][-1] = np.where(np.linalg.norm(s.q["N"][-1], axis=1, keepdims=True) > 0.5, s.q["N"][-1], UP)
        s.flat.append(flat)
        s.kinds.append(np.full(len(I), kind))
        s.at += len(P)

    def tube(s, kind, way, r, JW, sides=9):
        """a round branch along a way, closed at its end if it comes to a point there; its two numbers are how far along and round"""
        n = len(way)
        r = np.broadcast_to(r, n)
        d = unit(np.gradient(way, axis=0))
        u = np.cross(d[0], UP if abs(d[0][1]) < 0.9 else AHEAD)
        U = []
        for i in range(n):
            u = u - d[i] * (u @ d[i])
            u = u / np.linalg.norm(u)
            U.append(u)
        U = np.array(U)
        V = np.cross(d, U)
        t = np.linspace(0, TAU, sides + 1)
        P = way[:, None] + r[:, None, None] * (np.cos(t)[None, :, None] * U[:, None] + np.sin(t)[None, :, None] * V[:, None])
        N = np.cos(t)[None, :, None] * U[:, None] + np.sin(t)[None, :, None] * V[:, None]
        a = np.arange(n * (sides + 1)).reshape(n, -1)
        a, b, c, e = (x.ravel() for x in (a[:-1, :-1], a[:-1, 1:], a[1:, :-1], a[1:, 1:]))
        I = np.concatenate([np.stack([a, b, c], 1), np.stack([b, e, c], 1)])
        L = np.r_[0, np.cumsum(np.linalg.norm(np.diff(way, axis=0), axis=1))]
        flat = np.stack([np.repeat(t[None] * max(r.max(), 0.002), n, 0), np.repeat(L[:, None], sides + 1, 1)], -1).reshape(-1, 2)
        st = np.stack([np.repeat((L / L[-1])[:, None], sides + 1, 1), np.repeat(t[None] / TAU, n, 0)], -1).reshape(-1, 2)
        J, W = JW
        if len(J) == n:
            J, W = np.repeat(J, sides + 1, 0), np.repeat(W, sides + 1, 0)
        else:
            J, W = np.repeat(J[:1], len(flat), 0), np.repeat(W[:1], len(flat), 0)
        s.add(kind, P.reshape(-1, 3), I, flat, st, (J, W), N.reshape(-1, 3))

    def claw(s, kind, root, way, bend, long, thick, JW, sides=8):
        """a horn from a root, curving over toward `bend`"""
        t = np.linspace(0, 1, 8)[:, None]
        s.tube(kind, root + long * (unit(way) * t + unit(bend) * 0.42 * t**2), thick * np.clip(1 - t[:, 0] ** 1.5, 0.04, 1) , JW, sides)

    def finish(s, name, colour, size=2048, rough=0.8):
        """the part on the figure, its picture painted by colour(place, kind, numbers, normal)"""
        q = {k: np.concatenate(v) for k, v in s.q.items()}
        uv, k = laid_out(s.flat, size)
        q["uv"] = np.concatenate(uv)
        at, tri, a, b = raster(q["uv"], q["I"], size)
        ww = np.stack([a, b, 1 - a - b], 1)
        mixed = lambda v: np.einsum("tk,tkc->tc", ww, v[q["I"][tri]])
        c = colour(mixed(q["P"]), np.concatenate(s.kinds)[tri], mixed(q["st"]), unit(mixed(q["N"])))
        print("  ", name, len(q["I"]), "triangles", len(s.flat), "pieces", round(k / 1000, 2), "texels a mm")
        s.fig.add(name, q, spread(size, at, c), rough)


def joint(fig, name, parent, place):
    """a new joint of the figure, standing as the world does"""
    j = fig.j
    sk = j["skins"][0]
    ids = {n.get("name"): i for i, n in enumerate(j["nodes"])}
    ibm = read(j, bytes(fig.b), sk["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1).astype(float)
    up = np.linalg.inv(ibm[sk["joints"].index(ids[parent])])
    W = np.eye(4)
    W[:3, 3] = place
    L = np.linalg.inv(up) @ W
    from scipy.spatial.transform import Rotation as Ro

    j["nodes"].append({"name": name, "translation": L[:3, 3].tolist(), "rotation": Ro.from_matrix(L[:3, :3]).as_quat().tolist()})
    j["nodes"][ids[parent]].setdefault("children", []).append(len(j["nodes"]) - 1)
    sk["joints"].append(len(j["nodes"]) - 1)
    ibm = np.concatenate([ibm, np.linalg.inv(W)[None]])
    sk["inverseBindMatrices"] = append(j, fig.b, ibm.transpose(0, 2, 1).reshape(-1, 16).astype("<f4"), 5126, "MAT4")
    fig.names.append(name)
    fig.at.at[name] = np.asarray(place, float)


def horned(t, o, p):
    """a claw's colour, dark where it grows and pale at its point"""
    root, tip = srgb(linear(o.get("root", "#3a3020"))), srgb(linear(o.get("color", "#cfc09a")))
    k = ease(0.05, 0.55, t[:, 0] + 0.12 * noise(p * 190, 5))[:, None]
    return mix(root, tip, k) * (1 + 0.10 * noise(p * [420, 90, 420], 6)[:, None])


def fangs(fig, o):
    """an eyetooth each side, above and below, as long as `up` and `down`; the mouth stands open"""
    T, part = fig.part("teeth_lod0_mesh")["P"], Part(fig)
    JW = part.weights({"head": 1}, 1)
    for x, way, long in ((0.0125, -1, o["down"]), (0.0165, 1, o["up"])):
        for e in (1, -1):
            row = T[np.abs(T[:, 0] - e * x) < 0.0025]
            y = np.sort(row[:, 1])
            k = np.diff(y).argmax()
            edge = y[k + 1] if way < 0 else y[k]
            z = row[np.abs(row[:, 1] - edge) < 0.004, 2].max()
            part.claw(0, np.array([e * x, edge - way * 0.003, z - 0.001]), np.array([0, way, 0.25]), np.array([0, 0, -1.0]), long, 0.003, JW, 7)
    part.finish("garment.bone.fangs", lambda p, kind, t, n: horned(t, {"color": "#f2e6c4", "root": "#b89a62"}, p), 256, 0.4)


def claws(fig, o):
    """a claw at the end of every finger and toe, as long as `long` and `toes` say"""
    body, B, part = fig.part("Character"), fig.at, Part(fig)
    P, top = body["P"], body["J"][np.arange(len(body["P"])), body["W"].argmax(1)]
    for s in "lr":
        across = np.cross(B["index_01_" + s] - B["hand_" + s], B["pinky_01_" + s] - B["hand_" + s])
        # out of the palm
        palm = unit(across) * (1 if s == "r" else -1)
        for f in ("thumb", "index", "middle", "ring", "pinky"):
            bone = fig.names.index(f"{f}_03_{s}")
            way = unit(B[f"{f}_03_{s}"] - B[f"{f}_02_{s}"])
            mine = P[top == bone]
            far = (mine - B[f"{f}_03_{s}"]) @ way
            end = mine[far > np.quantile(far, 0.9)].mean(0)
            size = 0.85 if f in ("thumb", "pinky") else 1
            part.claw(0, end - way * 0.008 - palm * 0.002, way, palm, o["long"] * size, o["thick"] * size, part.weights({f"{f}_03_{s}": 1}, 1))
        # the toes are what stands furthest forward along the foot, side by side
        sole = np.array([bool(re.search("ball_" + s, n)) for n in fig.names])
        mine = P[(body["W"] * sole[body["J"]]).sum(1) > 0.5]
        way = unit((B["ball_" + s] - B["foot_" + s]) * [1, 0, 1])
        side = np.cross(UP, way)
        x, far = (mine - B["ball_" + s]) @ side, (mine - B["ball_" + s]) @ way
        lo, hi = x[far > np.quantile(far, 0.3)].min(), x[far > np.quantile(far, 0.3)].max()
        big = 1 if s == "r" else -1  # the great toe is on the inner side
        cuts = np.array([0, 0.45, 0.61, 0.765, 0.895, 1.0])
        for a, b in zip(cuts, cuts[1:]):
            a, b = (a, b) if big * side[0] > 0 else (1 - b, 1 - a)
            on = (x >= mix(lo, hi, a)) & (x <= mix(lo, hi, b))
            end = mine[on & (far > np.quantile(far[on], 0.9))].mean(0)
            k = 1.35 if (b - a) > 0.3 else 1
            part.claw(0, end + [0, 0.004, 0] - way * 0.008, way + [0, 0.25, 0], -UP, o["toes"] * k, o["thick"] * 1.25 * k, part.weights({"ball_" + s: 1}, 1))
    part.finish("garment.bone.claws", lambda p, kind, t, n: horned(t, o, p), 512, 0.5)


WING = {  # the left one, from its root behind the shoulder: the arm's joints, its tip, and where its spars end
    "elbow": (0.58, 0.56, -0.03),
    "wrist": (1.08, 1.10, 0.02),
    "tip": (1.74, 1.70, 0.10),
    "inner": (0.82, 0.10, -0.82),
    "outer": (1.56, 0.94, -0.74),
    "fore": (0.64, 0.46, 0.34),
}


def wings(fig, o, seed):
    """two torn bat wings: an arm, its spars and the skin between them, on three joints a side"""
    B, body = fig.at, fig.part("Character")
    shape = WING | o.get("shape", {})
    limb, sail = Part(fig), Part(fig)
    hips = B["pelvis"][1]
    back = lambda x, y: body["P"][(np.abs(body["P"][:, 0] - x) < 0.02) & (np.abs(body["P"][:, 1] - y) < 0.02), 2].min()
    for s, e in (("l", 1), ("r", -1)):
        m = np.array([e, 1, 1])
        x, y = 0.085, B["spine_04"][1] + 0.07
        root = np.array([x * e, y, back(x * e, y) + 0.015])
        at = {k: root + np.array(v) * m * o.get("size", 1) for k, v in shape.items()}
        low = np.array([0.055 * e, hips + 0.14, back(0.055 * e, hips + 0.14) + 0.004])
        one, two, three = (f"wing_0{k}_{s}" for k in (1, 2, 3))
        joint(fig, one, "spine_04", root)
        joint(fig, two, one, at["elbow"])
        joint(fig, three, two, at["wrist"])
        # the arm in three lengths, each a little bowed
        bow = lambda a, b, by: curve([a, (a + b) / 2 + np.array(by) * m, b], 17)
        # its root is sunk in the back
        arm = [curve([root + np.array([-0.025, -0.055, 0.07]) * m, root, mix(root, at["elbow"], 0.5) + np.array([-0.03, 0.05, 0.02]) * m, at["elbow"]], 21), bow(at["elbow"], at["wrist"], (-0.02, 0.035, 0.03)), bow(at["wrist"], at["tip"], (-0.05, 0.03, 0.02))]
        lead = lambda k, u: (  # the joints of the leading edge, u along its length k
            {"spine_04": 1 - ease(0.25, 0.5, u), one: ease(0.25, 0.5, u) - 0.5 * ease(0.75, 1, u), two: 0.5 * ease(0.75, 1, u)}
            if k == 0
            else {one: 0.5 * (1 - ease(0, 0.25, u)), two: 0.5 + 0.5 * ease(0, 0.25, u) - 0.5 * ease(0.75, 1, u), three: 0.5 * ease(0.75, 1, u)}
            if k == 1
            else {two: 0.5 * (1 - ease(0, 0.25, u)), three: 0.5 + 0.5 * ease(0, 0.25, u)}
        )
        thick = [(0.046, 0.030), (0.030, 0.020), (0.018, 0.006)]
        for k, (way, (r0, r1)) in enumerate(zip(arm, thick)):
            u = np.linspace(0, 1, len(way))
            swell = 1 + (0.25 * np.sin(np.pi * np.clip(u * 1.4, 0, 1)) if k < 2 else 0) + 0.35 * np.exp(-(((u - 1) / 0.09) ** 2)) * (k < 2)
            limb.tube(0, way, mix(r0, r1, u) * swell, limb.each([lead(k, v) for v in u]), 12)
        mid = {"inner": {one: 0.5, two: 0.5}, "outer": {two: 0.5, three: 0.5}, "fore": {one: 0.5, two: 0.5}}
        spar = {
            "inner": curve([at["elbow"], mix(at["elbow"], at["inner"], 0.5) + np.array([0.05, 0.09, 0]) * m, at["inner"]], 15),
            "outer": curve([at["wrist"], mix(at["wrist"], at["outer"], 0.5) + np.array([0.03, 0.09, 0]) * m, at["outer"]], 15),
            "fore": curve([at["elbow"], mix(at["elbow"], at["fore"], 0.5) + np.array([0, 0.04, 0]) * m, at["fore"]], 9),
        }
        for k, way in spar.items():
            u = np.linspace(0, 1, len(way))
            limb.tube(0, way, mix(0.019, 0.007, u) * (1 + 0.5 * np.exp(-(((u - 0.5) / 0.07) ** 2)) + 0.4 * np.exp(-((u / 0.08) ** 2))), limb.weights(mid[k], 1), 8)
            limb.claw(1, way[-1] - unit(way[-1] - way[-3]) * 0.01, way[-1] - way[-3], -UP, 0.085, 0.0095, limb.weights(mid[k], 1))
        limb.claw(1, arm[2][-2], arm[2][-1] - arm[2][-3], np.array([e * 0.2, 0.5, 0.6]), 0.16, 0.0085, limb.weights({three: 1}, 1))
        for p, j, k in ((at["elbow"], {one: 0.5, two: 0.5}, 1), (at["wrist"], {two: 0.5, three: 0.5}, 0.9)):
            limb.claw(1, p + UP * 0.015, np.array([e * -0.25, 1, 0.55]), np.array([e * 0.3, 0.2, 1]), 0.13 * k, 0.016 * k, limb.weights(j, 1))

        def sheet(top, side0, side1, foot, scallop, belly, w, n, holes, edge=0.05, kinds=(0, 1)):
            """the skin between four ways: under the arm, down two sides and along its free edge, which is drawn in between them"""
            U, V = np.linspace(0, 1, n[0]), np.linspace(0, 1, n[1])
            f = lambda way, t: np.stack([np.interp(t, np.linspace(0, 1, len(way)), way[:, c]) for c in range(3)], -1)
            u, v = (q[..., None] for q in np.meshgrid(U, V, indexing="ij"))
            T, F = f(top, U)[:, None], f(foot, U)[:, None]
            F = F + (T - F) * (scallop * 4 * U * (1 - U))[:, None, None]
            a, b = f(side0, V)[None], f(side1, V)[None]
            corner = (1 - u) * (1 - v) * top[0] + u * (1 - v) * top[-1] + (1 - u) * v * foot[0] + u * v * foot[-1]
            P = (1 - v) * T + v * F + (1 - u) * a + u * b - corner
            g = np.arange(n[0] * n[1]).reshape(n)
            i, j, k, l = (x.ravel() for x in (g[:-1, :-1], g[1:, :-1], g[:-1, 1:], g[1:, 1:]))
            I = np.concatenate([np.stack([i, j, k], 1), np.stack([j, l, k], 1)])
            N0 = normals(P.reshape(-1, 3), I).mean(0)
            P = P + unit(N0) * np.sign(N0[2] or 1) * (-belly * 16 * u * (1 - u) * v * (1 - v) * 0.8)
            P = P.reshape(-1, 3)
            st = np.stack([np.broadcast_to(u[..., 0], n), np.broadcast_to(v[..., 0], n)], -1).reshape(-1, 2)
            J, W = sail.each([w(a_, b_) for a_, b_ in st])
            # torn in from the free edge, and holed
            d = np.linalg.norm((T + 0 * P.reshape(*n, 3) - P.reshape(*n, 3)), axis=-1).reshape(-1)
            reach = np.linalg.norm(T - F, axis=-1).repeat(n[1], 1).reshape(-1)
            q3 = P * m
            rag = edge * (0.55 + 0.75 * noise(q3 * 9, seed + 41) + 0.5 * noise(q3 * 26, seed + 42))
            keep = (reach - d) - np.clip(rag, 0.002, None)
            hole = 0.60 - holes * ease(0.25, 0.8, st[:, 1]) - noise(q3 * [17, 17, 11], seed + 43) * (0.25 + 0.75 * ease(0.06, 0.2, st[:, 0]) * ease(0.94, 0.8, st[:, 0]))
            q = dict(P=P, N=normals(P, I), uv=st, J=J, W=W, I=I, P0=P)
            q = cut_along(q, np.minimum(keep * 8, hole))
            c = q["P"] - q["P"].mean(0)
            ax = np.linalg.svd(c, full_matrices=False)[2][:2]
            # one skin for each side, each facing its own way
            for way in (1, -1):
                I2 = q["I"] if way > 0 else q["I"][:, ::-1]
                N = normals(q["P"], I2)
                ahead = N.mean(0)[2] > 0
                sail.add(kinds[0 if ahead else 1], q["P"] + N * 0.0035, I2, c @ ax.T, q["uv"], (q["J"], q["W"]), N)

        join = lambda a, b, t: {k: a.get(k, 0) * (1 - t) + b.get(k, 0) * t for k in {*a, *b}}
        line = lambda a, b, n=9: np.linspace(a, b, n)
        flank = curve([root + [0, 0, 0.02], mix(root, low, 0.5) + [0, 0, 0.012], low + [0, 0, 0.02]], 9)
        held = limb.worn(flank)
        skin = lambda v: held[round(v * 8)]
        sheet(arm[0], flank, spar["inner"], line(low, at["inner"]), 0.24, 0.07, lambda u, v: join(lead(0, u), join(skin(v), mid["inner"], u), v), (34, 33), 0.16)
        sheet(arm[1], spar["inner"], spar["outer"], line(at["inner"], at["outer"]), 0.24, 0.06, lambda u, v: join(lead(1, u), join(mid["inner"], mid["outer"], u), v), (30, 30), 0.2)
        sheet(arm[2], spar["outer"], line(at["tip"], at["tip"] - [0, 0, 1e-3]), line(at["outer"], at["tip"] - [0, 0, 1e-3]), 0.2, 0.04, lambda u, v: join(lead(2, u), join(mid["outer"], {three: 1}, u), v), (28, 24), 0.16)
        sheet(arm[0], line(root, root + [0, 0, 1e-3]), spar["fore"], line(root + [0, 0, 1e-3], at["fore"]), 0.45, 0.02, lambda u, v: join(lead(0, u), mid["fore"], u * v), (20, 12), 0.0, 0.02, (2, 2))
        sheet(arm[1], spar["fore"], line(at["wrist"], at["wrist"] + [0, 0, 1e-3]), line(at["fore"], at["wrist"] + [0, 0, 1e-3]), 0.45, 0.02, lambda u, v: join(lead(1, u), join(mid["fore"], mid["outer"], u), v), (20, 12), 0.0, 0.02, (2, 2))
    green, deep = (srgb(linear(o.get(k, c))) for k, c in (("arm", "#66762f"), ("shade", "#2c3a18")))
    under, over = (srgb(linear(o.get(k, c))) for k, c in (("under", "#a2461f"), ("over", "#c4703a")))

    def bony(p, kind, t, n):
        k = ease(-0.35, 0.55, noise(p * [30, 30, 30], seed + 1) + 0.5 * noise(p * 95, seed + 2))[:, None]
        skin = mix(deep, green, 0.35 + 0.65 * k)
        return np.where((kind == 0)[:, None], skin, horned(t, {"color": "#d8c89a", "root": "#2c2a1a"}, p))

    def membrane(p, kind, t, n):
        base = np.stack([under, over, mix(deep, green, 0.9)])[kind]
        # veins run from the arm to the free edge and fork on the way
        wander = 0.05 * noise(p * 7, seed + 3) + 0.018 * noise(p * 24, seed + 4)
        lines = np.zeros(len(p))
        for k, wide in ((5, 0.10), (11, 0.06), (23, 0.05)):
            d = np.abs((t[:, 0] + wander) * k % 1 - 0.5)
            lines = np.maximum(lines, (1 - ease(wide * 0.4, wide, d)) * ease(-0.1, 0.3, noise(p * 5, seed + 5 + k)) * (0.9 if k == 5 else 0.6))
        # stained darker by the bones and round the edge
        near = np.maximum.reduce([ease(0.14, 0, t[:, 0]), ease(0.86, 1, t[:, 0]), ease(0.2, 0, t[:, 1]), 0.8 * ease(0.78, 1.0, t[:, 1])])
        blot = noise(p * 6, seed + 6) + 0.6 * noise(p * 19, seed + 7)
        c = base * (1 + 0.30 * blot[:, None] * [0.8, 1.0, 1.1])
        c = c * (1 - 0.5 * near[:, None]) * (1 - 0.42 * lines[:, None])
        fleck = ease(0.62, 0.75, noise(p * 60, seed + 8))[:, None]
        return c * (1 - 0.35 * fleck)

    limb.finish("garment.bone.wing", bony, 1024)
    sail.finish("garment.bone.sail", membrane, 2048, 0.85)


def stain(fig, colour):
    """the skin's picture gone over by colour(place, normal, what is there), which says what to multiply it by"""
    q, px = fig.part("Character"), fig.picture("Character")
    size = 2048
    at, tri, a, b = raster(q["uv"], q["I"], size)
    ww = np.stack([a, b, 1 - a - b], 1)
    take = lambda v: np.einsum("tk,tkc->tc", ww, v[q["I"][tri]])
    k = spread(size, at, colour(take(q["P"]), unit(take(q["N"])), zoom(px, (size / len(px), size / len(px), 1), order=1).reshape(-1, 3)[at]))
    fig.picture("Character", px * zoom(k, (len(px) / size, len(px) / size, 1), order=1))


def goblin(fig, o, seed):
    """`limbs` is what the skin darkens to down the forearms and shins and over the belly, and `ears` the colour within them"""
    B, limbs, ears = fig.at, srgb(linear(o["limbs"])), srgb(linear(o["ears"]))
    P = fig.part("Character")["P"]
    # the skull's own half width, measured ahead of the ears
    wide = np.abs(P[(P[:, 1] > B["head"][1] + 0.06) & (P[:, 2] > B["head"][2] + 0.05), 0]).max()

    def colour(p, n, px):
        down = np.zeros(len(p))
        for s in "lr":
            own = p[:, 0] * (1 if s == "l" else -1) > 0
            for a, b in (("lowerarm_", "hand_"), ("calf_", "foot_")):
                way = B[b + s] - B[a + s]
                t = (p - B[a + s]) @ way / (way @ way)
                off = np.linalg.norm(p - B[a + s] - np.clip(t, 0, 1.9)[:, None] * way, axis=1)
                down = np.maximum(down, own * ease(0.0, 0.9, t + 0.22 * noise(p * 14, seed)) * (off < 0.2))
        # and the belly lies in shadow under the ribs
        y0, y1 = B["pelvis"][1] + 0.04, B["spine_04"][1] - 0.02
        down = np.maximum(down, 0.75 * ease(y1, y0 + 0.06, p[:, 1] + 0.03 * noise(p * 14, seed)) * ease(0.24, 0.16, np.abs(p[:, 0])) * (p[:, 1] > y0 - 0.1))
        spots = ease(0.2, 0.9, noise(p * 42, seed + 1)) * 0.4 + 0.35 * ease(-0.1, 0.5, noise(p * 9, seed + 2))
        k = np.ones_like(p) * (1 - 0.45 * spots[:, None])
        mean = px.mean(0)
        k = k * mix(1, limbs / mean, 0.75 * down[:, None])
        ear = ease(wide + 0.012, wide + 0.022, np.abs(p[:, 0])) * ease(0.05, 0.4, n[:, 2]) * (p[:, 1] > B["head"][1] - 0.03)
        return mix(k, ears / np.maximum(px, 0.05), ear[:, None] * 0.85)

    stain(fig, colour)


class Wood:
    """a tree's bark: how it is raised and what colour it is, its grain running along the limbs"""

    def __init__(s, fig, o, seed):
        s.B, s.seed = fig.at, seed
        s.c = {k: srgb(linear(o.get(k, c))) for k, c in dict(pale="#b5874f", mid="#7c4e2e", red="#5a3020", crack="#24130c", moss="#6f7c34", heart="#6e1c14", cool="#80706a").items()}

    def grained(s, p, f):
        """f, whose place has all that is along the grain drawn out: along each arm, and up and down elsewhere"""
        out = f(p * [1, 0.16, 1])
        for x, e in (("l", 1), ("r", -1)):
            a, b = s.B["upperarm_" + x], s.B["hand_" + x]
            way = unit(b - a)
            t = (p - a) @ way
            off = np.linalg.norm(p - a - t[:, None] * way, axis=1)
            arm = ease(-0.02, 0.06, t) * ease(0.13, 0.07, off - 0.12 * ease(0.5, 0.7, t)) * (p[:, 0] * e > 0)
            on = arm > 0
            if on.any():
                there = f(p[on] - 0.84 * t[on, None] * way)
                out[on] = mix(out[on], there, arm[on].reshape(-1, *[1] * (out.ndim - 1)))
        return out

    def crack(s, p):
        """how deep in a crack a place is, and how high the bark stands between them"""
        bent = 0.012 * np.stack([noise(p * 11, s.seed + k) for k in (1, 2, 3)], 1) * [1, 0.16, 1]

        def f(g):
            # metres to the nearest crack, whatever the slope there
            def near(k, seed):
                n = noise(g * k, seed)
                slope = np.hypot(*(noise(g * k + 0.1 * d, seed) - n for d in (np.array([1, 0, 0]), AHEAD))) * 10 * k
                return np.abs(n) / (slope + 0.6 * k)

            return np.stack([np.maximum(ease(0.0052, 0.0010, near(24, s.seed + 4)), 0.6 * ease(0.0016, 0.0003, near(62, s.seed + 5))), noise(g * 60, s.seed + 6)], 1)

        return s.grained(p + bent, f).T

    def lift(s, p):
        c, n = s.crack(p)
        return 0.0022 * n - 0.0045 * c

    def colour(s, p, n, tone=0.0, heart=None):
        """`tone` is paler above nothing and redder below it"""
        c, g = s.crack(p)
        k = s.c
        t = 0.45 * noise(p * 8, s.seed + 7) + 0.5 * g + tone
        out = mix(k["red"], k["mid"], ease(-0.75, 0.0, t)[:, None])
        out = mix(out, k["pale"], ease(0.0, 0.85, t)[:, None])
        out = mix(out, k["cool"], 0.6 * ease(0.05, 0.6, noise(p * [9, 4, 9], s.seed + 12))[:, None])
        moss = ease(0.28, 0.62, noise(p * 6, s.seed + 8) + 0.35 * noise(p * 50, s.seed + 9)) * ease(-0.5, 0.5, n[:, 1] + 0.3)
        out = mix(out, k["moss"], 0.55 * moss[:, None])
        fine = s.grained(p, lambda g: noise(g * 190, s.seed + 10))
        out = out * (1 + 0.14 * fine[:, None])
        if heart is not None:
            deep = k["heart"] * (0.55 + 0.75 * ease(-0.4, 0.5, noise(p * [34, 11, 34], s.seed + 11)))[:, None]
            out = mix(out, deep, heart[:, None])
        return mix(out, k["crack"], (0.88 * c)[:, None])


def leaf(part, at, way, up, long, JW, kind=3):
    """a serrated leaf from its stalk, folded a little along its rib"""
    n = 13
    u = np.linspace(0, 1, n)
    wide = 0.36 * long * np.sin(np.pi * u**0.72) ** 0.85 * (1 + 0.22 * np.where(np.arange(n) % 2, 1, -1) * (u > 0.05) * (u < 0.97))
    wide[0], wide[-1] = 0.02 * long, 0
    way = unit(way)
    side = unit(np.cross(way, up))
    up = np.cross(side, way)
    rib = at + long * (u[:, None] * way - 0.22 * (u**2)[:, None] * up)
    edge = lambda e: rib + e * wide[:, None] * side + 0.28 * wide[:, None] * up - way * 0.06 * long * (wide / wide.max())[:, None]
    P = np.concatenate([edge(-1), rib, edge(1)])
    i = np.arange(n - 1)
    I = np.concatenate([np.stack(x, 1) for a in (0, n) for x in ((i + a, i + a + n, i + a + 1), (i + a + 1, i + a + n, i + a + n + 1))])
    flat = np.stack([np.r_[-wide, 0 * wide, wide], np.tile(u, 3) * long], 1)
    st = np.stack([np.repeat([-1.0, 0, 1], n), np.tile(u, 3)], 1)
    for e in (1, -1):
        J = I if e > 0 else I[:, ::-1]
        N = normals(P, J)
        part.add(kind, P + N * 0.0006, J, flat, st, (np.repeat(JW[0][:1], len(P), 0), np.repeat(JW[1][:1], len(P), 0)), N)


def twig(part, root, way, long, seed, leaves, size=0.085):
    """a crooked twig out of the bark, with leaves near its end"""
    r = np.random.default_rng(seed)
    way = unit(np.asarray(way, float))
    bends = [root - way * 0.012, root + way * long * 0.3]
    for k in (0.65, 1.0):
        bends.append(root + long * k * unit(way + r.normal(0, 0.22, 3)))
    line = curve(bends, 13)
    JW = part.each(part.worn(root))
    part.tube(1, line, np.linspace(0.0062, 0.002, 13), JW, 6)
    for k in range(leaves):
        i = 12 - 3 * k
        out = unit(line[i] - line[i - 2])
        side = unit(np.cross(out, UP)) * (1 if k % 2 else -1)
        leaf(part, line[i], out * (1.0 if k == 0 else 0.45) + side * (0.25 if k == 0 else 0.95) + r.normal(0, 0.12, 3), unit(UP * 0.7 + AHEAD * 0.7), size * (1 - 0.13 * k), JW)


def bark(fig, o, seed):
    """a tree spirit: the skin is cracked bark, with a shell of it round the breast, over each shoulder and about the hips, a dark
    hollow waist grown across with roots, thorns, vines and twigs in leaf"""
    B, W = fig.at, Wood(fig, o, seed)
    fig.drop(["garment.belt"])
    q = fig.part("Character")
    waist, hips, neck = B["spine_02"][1] + 0.115, B["thigh_l"][1], B["neck_01"][1]
    trunk = fig.share(q, "trunk")
    hollow = lambda p: ease(0.085, 0.055, np.abs(p[:, 1] - waist)) * (np.abs(p[:, 0]) < 0.2)
    face = lambda p: ease(neck + 0.05, neck + 0.10, p[:, 1]) * (np.abs(p[:, 0]) < 0.14) * ease(B["head"][2] - 0.04, B["head"][2] + 0.03, p[:, 2])
    small = 1 - 0.85 * face(q["P"]) - 0.6 * (fig.share(q, "hands") + fig.share(q, "feet"))
    knee = np.zeros(len(q["P"]))
    for s in "lr":
        knee += 0.010 * np.exp(-((np.linalg.norm(q["P"] - B["calf_" + s] - [0, 0.01, 0.055], axis=1) / 0.030) ** 2))
    P = q["P"] + q["N"] * (W.lift(q["P"]) * np.clip(small, 0, 1) + knee - 0.014 * hollow(q["P"]) * trunk)[:, None]
    fig.move("Character", P, smooth(P, q["I"], q["P"]))

    def skin(p, n, px):
        f = face(p)[:, None]
        wood = W.colour(p, n, 0.2 * f[:, 0] + 0.24, hollow(p) * (np.abs(p[:, 0]) < 0.19))
        light = px.mean(1, keepdims=True) / px.mean()
        own = mix(W.c["pale"], W.c["red"], 0.30 + 0.4 * ease(0.0, 0.6, noise(p * 22, seed + 21))[:, None]) * np.clip(light, 0.35, 1.5) * (1 - 0.55 * W.crack(p)[0] * (0.25 + 0.75 * ease(0.035, 0.06, np.abs(p[:, 0]))) * (0.35 + 0.65 * ease(0.0, 0.35, noise(p * 9, seed + 20) + 0.25 * np.abs(p[:, 0]) / 0.07)))[:, None]
        return mix(wood, own, f) / np.maximum(px, 0.03)

    stain(fig, skin)
    part = Part(fig)
    body = P[np.abs(P[:, 0]) < 0.24]

    def shell(R, t0, t1, h0, h1, off, edge, n, kind=0):
        """a sheet of bark round a body, thinned to nothing along its torn edge, where edge(turn, height) falls to nothing"""
        T, H = np.meshgrid(np.linspace(t0, t1, n[0]), np.linspace(h0, h1, n[1]), indexing="ij")
        t, h = T.ravel(), H.ravel()
        e = edge(t, h)
        flat = np.stack([t * 0.16, h], 1)
        g = np.arange(len(t)).reshape(n)
        a, b, c, d = (x.ravel() for x in (g[:-1, :-1], g[1:, :-1], g[:-1, 1:], g[1:, 1:]))
        I = np.concatenate([np.stack([a, b, c], 1), np.stack([b, d, c], 1)])
        P0 = R.at(t, h, off(t, h))
        if (normals(P0, I) * (P0 - R.c - ((P0 - R.c) @ R.a)[:, None] * R.a)).sum() < 0:
            I = I[:, ::-1]
        J, w = part.each(part.worn(P0))
        # the root hair is thin enough to have no inner side
        for out in (1, 0) if kind == 0 else (1,):
            P = R.at(t, h, off(t, h) + out * (0.008 * ease(0, 0.022, e) + W.lift(P0) * ease(0, 0.02, e)))
            q = dict(P=P, N=normals(P, I), uv=flat, J=J, W=w, I=I if out else I[:, ::-1], P0=P0)
            q = cut_along(q, e)
            part.add(kind if out else 2, q["P"], q["I"], q["uv"], q["uv"], (q["J"], q["W"]), normals(q["P"], q["I"]))

    def plain(R, wide):
        """drawn over the hollows of what it goes round, as a plate is"""
        R.g = gaussian_filter(maximum_filter(R.g, (5, wide), mode=("nearest", "wrap")), (2.5, 3.5), mode=("nearest", "wrap"))
        return R

    jag = lambda t, k, a: a * (0.6 * np.abs((t * k + 0.35 * np.sin(3 * t)) % 2 - 1) + 0.5 * noise(np.stack([np.cos(t) * 2.3, np.sin(t) * 2.3, 0 * t + k], 1) * 2, seed + 30))
    spine = B["spine_04"] * [0, 1, 1]
    chest = P[(np.abs(P[:, 0]) < 0.165) & (trunk > 0.55)]
    low, high = waist + 0.06 - spine[1], neck - 0.035 - spine[1]
    R = plain(Round(chest, spine, UP, AHEAD, low - 0.05, high, 0.22), 5)
    shell(R, -np.pi, np.pi, low - 0.05, high, lambda t, h: 0.003 - 0.012 * ease(high - 0.09, high - 0.02, h), lambda t, h: np.minimum(h - low + 0.035 * np.cos(t) - jag(t, 5, 0.05) + 0.01, high - 0.012 - h - 0.035 * np.exp(-((t / 0.45) ** 2)) - 0.5 * jag(t, 4, 0.03)), (112, 36))
    belly = P[(np.abs(P[:, 0]) < 0.24) & (trunk + fig.share(q, "legs") > 0.55)]
    pelvis = np.array([0, hips, B["pelvis"][2]])
    top, foot = waist - 0.055 - hips, -0.38
    R = plain(Round(belly, pelvis, UP, AHEAD, foot, top + 0.03, 0.26), 15)
    flare = lambda t, h: 0.003 + 0.016 * ease(top - 0.06, top + 0.01, h) + 0.012 * ease(-0.03, foot, h)
    point = lambda t: 0.14 * np.exp(-((t / 0.42) ** 2)) + 0.16 * np.exp(-(((np.abs(t) - np.pi) / 0.6) ** 2)) + 0.03
    # under it a ragged skirt of root hair, and the plates over that
    shell(R, -np.pi, np.pi, foot, top - 0.02, lambda t, h: 0.008 * ease(-0.05, foot, h) - 0.002, lambda t, h: np.minimum(top - 0.06 - h, h + 0.13 + 0.10 * np.cos(2 * t) - 1.3 * jag(t, 17, 0.07) - jag(t, 31, 0.07) - 0.6 * jag(t, 7, 0.06)), (240, 26), 5)
    shell(R, -np.pi, np.pi, foot, top + 0.03, flare, lambda t, h: np.minimum(top - h + 0.9 * jag(t, 5.5, 0.05), h + point(t) - 1.5 * jag(t, 5, 0.085)), (120, 44))
    # the skin under the shorts is gone; in their place the heartwood goes on down inside the hips, and bark round each thigh
    under = np.concatenate([P[trunk + fig.share(q, "legs") > 0.55], fig.part("garment.shorts")["P"]])
    fig.drop(["garment.shorts"])
    R = Round(under, pelvis, UP, AHEAD, -0.02, top + 0.06, 0.2)
    shell(R, -np.pi, np.pi, -0.02, top + 0.06, lambda t, h: -0.026 + 0 * t, lambda t, h: 1 + 0 * t, (48, 12), 6)
    for s, e in (("l", 1), ("r", -1)):
        a, b = B["thigh_" + s], B["calf_" + s]
        R = Round(under[(under[:, 0] * e > 0.004) & (under[:, 1] < hips + 0.02)], a, unit(b - a), AHEAD, 0.03, 0.24, 0.16)
        shell(R, -np.pi, np.pi, 0.03, 0.24, lambda t, h: -0.015 + 0 * t, lambda t, h: 0.235 - h - jag(t + e, 3, 0.09), (56, 18), 7)
    for s, e in (("l", 1), ("r", -1)):
        a, b = B["upperarm_" + s], B["lowerarm_" + s]
        mine = P[(P[:, 0] * e > 0.06) & (fig.share(q, "arms") + trunk > 0.5)]
        way = unit(b - a)
        R = Round(mine, a, way, UP, -0.10, 0.15, 0.135)
        dome = lambda t, h: 0.010 + 0.018 * np.sin(np.pi * np.clip((h + 0.1) / 0.24, 0, 1)) + 0.016 * ease(0.03, 0.13, h) - 0.03 * ease(-0.01, -0.08, h) - 0.026 * ease(0.9, 1.7, np.abs(t))
        cut = lambda t, h: np.minimum(np.minimum(h + 0.085 - 0.02 * np.abs(t) - jag(t, 4, 0.03), 0.118 - h - 0.045 * ease(0.6, 1.7, np.abs(t)) - jag(t, 4.5, 0.05)), 0.10 * (1.75 - np.abs(t)))
        shell(R, -1.8, 1.8, -0.10, 0.14, dome, cut, (70, 36))
        r = np.random.default_rng(seed + 40)
        for t, h, long in ((0, 0.02, 0.085), (-0.55, 0.05, 0.07), (0.6, 0.045, 0.07), (-1.0, 0.0, 0.05), (1.1, 0.02, 0.05), (0.25, 0.085, 0.05), (-0.25, -0.04, 0.05), (0.85, -0.03, 0.04)):
            t, h = np.array([t * e]), np.array([h])
            p = R.at(t, h, dome(t, h) + 0.004)[0]
            out = unit(p - a - ((p - a) @ way) * way)
            part.claw(1, p, out + UP * 0.25 + r.normal(0, 0.12, 3), UP * 0.5 - way * 0.5, long, 0.0085, part.each(part.worn(p)), 7)

    def on(p0, out):
        """the place on the skin furthest `out` from an inner one"""
        d = P - p0
        far = d @ out
        near = np.linalg.norm(d - far[:, None] * out, axis=1) < 0.012
        return p0 + out * (far[near & (far > 0) & (far < 0.2)].max() if (near & (far > 0) & (far < 0.2)).any() else 0.04)

    r = np.random.default_rng(seed + 41)
    thorn = lambda p0, out, long, thick=0.0055: part.claw(1, on(p0, unit(out)) - unit(out) * 0.004, unit(out) + r.normal(0, 0.14, 3), UP, long * r.uniform(0.75, 1.2), thick, part.each(part.worn(on(p0, unit(out)))), 6)
    for s, e in (("l", 1), ("r", -1)):
        out = np.array([e, 0, 0.1])
        for t in np.linspace(0.12, 0.86, 8):
            thorn(mix(B["thigh_" + s], B["calf_" + s], t), out, 0.026)
        for t in np.linspace(0.1, 0.8, 4):
            thorn(mix(B["calf_" + s], B["foot_" + s], t), out + [0, 0, -0.7], 0.018)
        back = unit(np.array([e * 0.75, 0.55, -0.25]))
        for t in np.linspace(0.0, 0.8, 6):
            thorn(mix(B["lowerarm_" + s], B["hand_" + s], t), back, 0.024)
        # vines that wind round the forearm and the calf, and the twigs that leave them
        for a, b, t0, t1, turns in (("lowerarm_", "hand_", 0.05, 0.85, 2.2), ("calf_", "foot_", 0.15, 0.7, 1.7)):
            a, b = B[a + s], B[b + s]
            way = b - a
            limb = P[np.linalg.norm(P - a - np.clip((P - a) @ way / (way @ way), 0, 1)[:, None] * way, axis=1) < 0.085]
            R = Round(limb, a, unit(way), AHEAD, 0, np.linalg.norm(way), 0.085)
            u = np.linspace(0, 1, 46)
            line = R.at(e * (1.0 + u * turns * TAU), np.linalg.norm(way) * mix(t0, t1, u), 0.0045 + 0.002 * np.sin(u * 23))
            part.tube(1, line, 0.0048 - 0.002 * u, part.each(part.worn(line)), 6)
        side = np.array([e, 0, 0])
        elbow, wrist, shin = B["lowerarm_" + s], mix(B["lowerarm_" + s], B["hand_" + s], 0.8), mix(B["calf_" + s], B["foot_" + s], 0.2)
        if s == "l":
            twig(part, on(elbow, unit([0.8, 0.5, 0.1])), [0.85, 0.5, 0.15], 0.13, seed + 50, 2, 0.11)
            twig(part, on(shin, unit([1, 0, 0.1])), [0.9, 0.45, 0.1], 0.10, seed + 51, 2, 0.11)
        else:
            twig(part, on(wrist, unit([-0.7, 0.6, 0.2])), [-0.8, 0.5, 0.2], 0.07, seed + 52, 1, 0.09)
            twig(part, on(shin, unit([-1, 0, 0.1])), [-0.95, 0.3, 0.1], 0.13, seed + 53, 3, 0.10)
        # a crooked branch from each temple
        temple = B["head"] + [0, 0.10, 0.02]
        twig(part, on(temple, unit([e, 0.3, 0])), [e * 0.9, 0.65, -0.1], 0.15, seed + 54 + (s == "r"), 3, 0.05)
        twig(part, on(temple, unit([e * 0.6, 1, -0.35])), [e * 0.5, 1, -0.35], 0.05, seed + 56 + (s == "r"), 1, 0.075)
    for t in np.linspace(-1.15, 1.15, 7):
        thorn(B["head"] + [0, 0.10, 0.02], [np.sin(t), 0.62, np.cos(t)], 0.024, 0.0055)
    for y in np.linspace(neck + 0.05, waist + 0.10, 9):
        thorn(np.array([0, y, B["spine_04"][2]]), [0, 0.1, -1], 0.02)
    # two vines twisted down the back, and roots across the hollow waist
    ys = np.linspace(neck + 0.02, waist - 0.06, 60)
    core = np.array([on(np.array([0, y, B["spine_03"][2]]), np.array([0, 0, -1.0])) for y in ys])
    core[:, 2] = np.convolve(np.pad(core[:, 2], 4, "edge"), np.ones(9) / 9, "valid") - 0.016
    for k in (0, np.pi):
        a = np.linspace(0, 9 * TAU, 60) + k
        line = core + np.stack([0.009 * np.cos(a), 0 * a, 0.005 * np.sin(a)], 1)
        part.tube(1, line, 0.0052, part.each(part.worn(line)), 6)
    R = Round(belly, pelvis * [1, 0, 1] + [0, waist, 0], UP, AHEAD, -0.10, 0.10, 0.2)
    for k in range(13):
        t0 = k / 13 * TAU + r.uniform(-0.15, 0.15)
        u = np.linspace(0, 1, 16)
        line = R.at(t0 + r.uniform(-0.5, 0.5) * u + 0.14 * np.sin(u * 7 + k), mix(-0.085, 0.09, u), 0.003 + 0.004 * np.sin(u * np.pi))
        part.tube(4, line, 0.0045 + 0.006 * np.abs(u - 0.5), part.each(part.worn(line)), 6)
    green, lime, vein = (srgb(linear(c)) for c in ("#3f7224", "#719a30", "#a3b85c"))

    def colour(p, kind, t, n):
        out = W.colour(p, n, 0.18)
        horn = mix(W.c["red"], W.c["pale"], ease(0.0, 0.7, t[:, 0])[:, None]) * (1 + 0.15 * noise(p * 120, seed + 60)[:, None])
        out = np.where((kind == 1)[:, None], horn, out)
        out = np.where((kind == 2)[:, None], W.c["red"] * 0.55, out)
        out = np.where((kind == 5)[:, None], out * [0.62, 0.66, 0.6], out)
        out = np.where((kind == 4)[:, None], mix(W.c["heart"], W.c["mid"], ease(0.25, 0.5, np.abs(t[:, 0] - 0.5))[:, None]), out)
        out = np.where((kind == 6)[:, None], W.c["heart"] * 0.6, out)
        rib = np.minimum(np.abs(t[:, 0]) * 2.2, np.abs((t[:, 1] * 5 - 1.6 * np.abs(t[:, 0])) % 1 - 0.5) * 1.6 + 0.12)
        blade = mix(green, lime, ease(-0.5, 0.7, noise(p * 30, seed + 61) + t[:, 1] - 0.4)[:, None])
        blade = mix(vein, blade, ease(0.06, 0.2, rib)[:, None])
        return np.where((kind == 3)[:, None], blade, out)

    part.finish("garment.bone.bark", colour, 2048, 0.9)


def stretched(fig, o):
    """limbs of other lengths, and the figure's joints with them: `o` gives for a bone, by the name of its joint without its side, how many
    times as long and as thick it is. The foot's is measured along the ground, and the figure stands on it as before."""
    j, B = fig.j, fig.at.at
    ids = {n.get("name"): i for i, n in enumerate(j["nodes"])}
    par = {c: i for i, n in enumerate(j["nodes"]) for c in n.get("children", [])}
    up = {n: j["nodes"][par[ids[n]]].get("name") for n in fig.names if ids[n] in par}
    ends = {"upperarm": "lowerarm", "lowerarm": "hand", "hand": "middle_01", "thigh": "calf", "calf": "foot", "foot": "ball"}
    S, new = {}, {}

    def shape(n):
        if n not in S:
            bone, side = n[:-2], n[-2:]
            if bone in o:
                d = B[ends[bone] + side] - B[n]
                d = unit(d * ([1, 0, 1] if bone == "foot" else 1))
                long, thick = o[bone]
                S[n] = np.eye(3) * thick + (long - thick) * np.outer(d, d)
            else:
                S[n] = shape(up[n]) if fur.HELPERS.search(n) and up.get(n) in fig.names else np.eye(3)
        return S[n]

    def place(n):
        if n not in new:
            p = up.get(n)
            new[n] = place(p) + shape(p) @ (B[n] - B[p]) if p in fig.names else B[n]
        return new[n]

    M = np.stack([shape(n) for n in fig.names])
    old, now = np.stack([B[n] for n in fig.names]), np.stack([place(n) for n in fig.names])
    moved = {}
    for n in [n["name"] for n in j["nodes"] if "mesh" in n]:
        q = fig.part(n)
        P = sum(q["W"][:, k, None] * (now[q["J"][:, k]] + np.einsum("vab,vb->va", M[q["J"][:, k]], q["P"] - old[q["J"][:, k]])) for k in range(4))
        N = sum(q["W"][:, k, None] * np.einsum("vab,vb->va", np.linalg.inv(M)[q["J"][:, k]], q["N"]) for k in range(4))
        moved[n] = P, unit(N)
    low = np.array([0, moved["Character"][0][:, 1].min() - fig.part("Character")["P"][:, 1].min(), 0])
    for n, (P, N) in moved.items():
        fig.move(n, P - low, N)
    now[[n != "root" for n in fig.names]] -= low
    sk = j["skins"][0]
    bind = np.linalg.inv(read(j, bytes(fig.b), sk["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1).astype(float))
    by = {}
    for k, n in enumerate(fig.names):
        bind[k, :3, 3] = now[k]
        if up.get(n) in fig.names:
            p = fig.names.index(up[n])
            by[ids[n]] = bind[p, :3, :3].T @ ((now[k] - now[p]) - (old[k] - old[p]))
            j["nodes"][ids[n]]["translation"] = (np.array(j["nodes"][ids[n]].get("translation", [0, 0, 0])) + by[ids[n]]).tolist()
    sk["inverseBindMatrices"] = append(j, fig.b, np.linalg.inv(bind).transpose(0, 2, 1).reshape(-1, 16).astype("<f4"), 5126, "MAT4")
    for a in j.get("animations", []):
        for c in a["channels"]:
            if c["target"]["path"] == "translation" and np.abs(by.get(c["target"]["node"], 0)).max() > 1e-6:
                t = a["samplers"][c["sampler"]]
                t["output"] = append(j, fig.b, (read(j, bytes(fig.b), t["output"]) + by[c["target"]["node"]]).astype("<f4"), 5126, "VEC3")
    B.update(zip(fig.names, now))


def gathered(J, W):
    """the four joints that count for most among many, for each point"""
    out = np.zeros((len(J), J.max() + 1))
    np.add.at(out, (np.arange(len(J))[:, None], J), W)
    J = np.argsort(-out, 1)[:, :4]
    W = np.take_along_axis(out, J, 1)
    return J, W / W.sum(1, keepdims=True)


def lower(fig, P):
    """how far outside a plain lower body, from the waist down the thighs, a place is"""
    B = fig.at
    lo, hi = B["pelvis"][1] - 0.012, B["spine_02"][1] + 0.012
    mid = np.abs(P[:, 0]) < 0.24

    def ring(y):
        q = P[mid & (np.abs(P[:, 1] - y) < 0.01)]
        z = q[:, 2].min(), q[:, 2].max()
        return np.array([np.abs(q[:, 0]).max(), (z[1] - z[0]) / 2, (z[0] + z[1]) / 2])

    low, high = ring(lo), ring(hi)
    hip, knee = B["thigh_l"], B["calf_l"]

    def form(p):
        q = muzzle.both(p)
        x, z, c = mix(low, high, ease(lo, hi, q[:, 1])[:, None]).T
        # a little within the skin there is
        d = (np.hypot(q[:, 0] / x, (q[:, 2] - c) / z) - 1) * z + 0.003
        d = np.maximum(d, q[:, 1] - hi - 0.02)
        d = muzzle.less(d, q[:, 1] - hip[1] + 0.045, 0.06)
        return muzzle.join(d, muzzle.rod(q, hip * [1.10, 1, 1] - [0, 0.03, 0], mix(hip, knee, 0.62) * [1.12, 1, 1], 0.080, 0.056), 0.03)

    return form


def hips(fig, body):
    """a closed surface from the waist down between the thighs, where no skin is kept under a person's shorts"""
    B = fig.at
    lo, hi = B["pelvis"][1] - 0.012, B["spine_02"][1] + 0.012
    hip, knee = B["thigh_l"], B["calf_l"]
    P, I = muzzle.skinned(lower(fig, body["P"]), np.array([-0.26, mix(hip, knee, 0.55)[1], -0.2]), np.array([0.26, hi + 0.03, 0.26]), 0.011)
    sets = []
    for on in (body["P"][:, 1] < lo, body["P"][:, 1] > hi):
        # either thigh goes with its own side
        near = np.zeros((len(P), 24), int)
        for e in (1, -1):
            mine = P[:, 0] * e >= 0
            own = np.flatnonzero(on & (body["P"][:, 0] * e > -0.012))
            near[mine] = own[cKDTree(body["P"][own]).query(P[mine], 24)[1]]
        sets.append((body["J"][near].reshape(len(P), -1), body["W"][near].reshape(len(P), -1)))
    t = ease(lo, hi, P[:, 1])[:, None]
    J, W = gathered(np.hstack([sets[0][0], sets[1][0]]), np.hstack([sets[0][1] * (1 - t), sets[1][1] * t]))
    return dict(P=P, N=normals(P, I), I=I, J=J, W=W)


def whole(fig, body):
    """the skin with the stretch kept from under a person's shorts made anew in one piece, as the skin about the gap goes on into it;
    gives that, and the skin loses what it stands in for"""
    B = fig.at
    lo, hi = mix(B["thigh_l"], B["calf_l"], 0.66)[1], B["spine_02"][1]
    wide = 0.27
    near = (np.abs(body["P"][:, 0]) < wide + 0.03) & (body["P"][:, 1] > lo - 0.04) & (body["P"][:, 1] < hi + 0.04)
    used = np.zeros(len(near), bool)
    used[body["I"]] = True
    near &= used
    P, N, J, W = (body[k][near] for k in ("P", "N", "J", "W"))
    tree, plain = cKDTree(P), lower(fig, body["P"])

    def form(p):
        d, i = tree.query(p, 12, workers=4)
        w = np.exp(-(d**2 - d[:, :1] ** 2) / 0.010**2)
        skin = (w * np.einsum("vkc,vkc->vk", p[:, None] - P[i], N[i])).sum(1) / w.sum(1)
        return mix(skin, plain(p), ease(0.02, 0.06, d[:, 0])) + 0.0003

    Q, I = muzzle.skinned(form, np.array([-wide, lo, -0.24]), np.array([wide, hi, 0.28]), 0.007)
    d, i = tree.query(Q, 24, workers=4)
    # either thigh goes with its own side
    w = np.where(Q[:, :1] * P[i][..., 0] < -1e-4, 0.02, 1) / (d**2 + 0.004**2)
    j, w = gathered(J[i].reshape(len(Q), -1), (w[..., None] * W[i]).reshape(len(Q), -1))
    # the skin goes on a little over the edge of it
    box = np.maximum(np.abs(body["P"][:, 1] - (lo + hi) / 2) - (hi - lo) / 2, np.abs(body["P"][:, 0]) - wide)
    fig.only("Character", body["I"][(box[body["I"]] > -0.008).any(1)])
    return dict(P=Q, N=normals(Q, I), I=I, J=j, W=w)


def sheet(q, size):
    """a surface cut into flat pieces laid on a picture of its own: the surface again, and its texels' places, ways and points"""
    piece, ax = boxed(q["P"], q["I"], np.zeros(len(q["I"]), int))
    key, back = np.unique(np.stack([np.repeat(piece, 3), q["I"].ravel()], 1), axis=0, return_inverse=True)
    v = key[:, 1]
    axis = np.zeros(piece.max() + 1, int)
    axis[piece] = ax
    xy = np.take_along_axis(q["P"][v], np.array([[2, 1], [0, 2], [0, 1]])[axis[key[:, 0]]], 1)
    uv, _ = laid_out(np.split(xy, np.flatnonzero(np.diff(key[:, 0])) + 1), size)
    return {k: q[k][v] for k in ("P", "N", "J", "W")} | dict(uv=np.concatenate(uv), I=back.reshape(-1, 3))


def painted(q, way, coat, seed, size, over=None, skin=None):
    """the picture of a surface in its coat; `over(place, way it faces, colours)` paints on top, and `skin` is the picture to keep where
    the coat is bare"""
    at, tri, a, b = raster(q["uv"], q["I"], size)
    ww = np.stack([a, b, 1 - a - b], 1)
    take = lambda v: np.einsum("tk,tk...->t...", ww, v[q["I"][tri]])
    p, n = take(q["P"]), unit(take(q["N"]))
    look = coat.look(p, n, coat.share(q, take))
    c = fur.undercoat(p, n, unit(take(way)), look, seed)
    if skin is not None:
        c = mix(c, skin.reshape(-1, 3)[at], look["bare"][:, None])
    return spread(size, at, c if over is None else over(p, n, c))


def coated(fig, man, seed):
    """a coat of fur over the skin there is, and a tail. Who keeps their own head keeps their clothes too, and their own skin where the
    coat is bare; an animal's `head` comes with neither."""
    o = man["beast"]
    coat = living.patches(fig.j, fig.names, fig.at.at, o["coat"], seed)
    if "head" in o:
        grown = animal(fig, man, coat, seed)
    else:
        body = fig.part("Character")
        way = coat.flow(body, fig.at["head"] + [0, 0.04, 0.13])
        skin = fig.picture("Character")
        fig.picture("Character", painted(body, way, coat, seed, len(skin), skin=skin))
        grown = [(body, way, coat.look(body["P"], body["N"], coat.share(body)))]
    if "tail" in o:
        grown.append(tail(fig, o, seed + 2))
    haired(fig, grown, seed)


def furred(fig, o, seed):
    """clothes that are pelts: each that `o` names, or whose name begins so, in the coat given with it"""
    grown = []
    for name in [n["name"] for n in fig.j["nodes"] if "mesh" in n]:
        for k in (k for k in o if name.startswith(k)):
            coat = living.patches(fig.j, fig.names, fig.at.at, o[k], seed)
            q = fig.part(name)
            way = coat.flow(q)
            fig.picture(name, painted(q, way, coat, seed, 2048))
            grown.append((q, way, coat.look(q["P"], q["N"], coat.share(q))))
    haired(fig, grown, seed + 60)


def haired(fig, grown, seed, dye=None):
    """tufts on surfaces, each given with the way its hair lies and what that is like; on a skin that lives a point's colour is its
    place, so there the picture has the hair's own, from root to tip"""
    hair = [t for n, g in enumerate(grown) if (t := fur.tufts(*g, seed + 20 + n))]
    if hair:
        first = np.cumsum([0] + [len(x["P"]) for x in hair])
        hair = {c: np.concatenate([x[c] + (first[n] if c == "I" else 0) for n, x in enumerate(hair)]) for c in hair[0]}
        picture = fur.strands(seed=seed)
        if dye:
            hair["C"] = np.ones_like(hair["P"])
            down = np.linspace(0, 1, len(picture))[:, None, None]
            picture = picture * mix(*(srgb(linear(c)) for c in dye), down)
        fig.add("garment.fur", hair, picture, 0.95)


def animal(fig, man, coat, seed):
    """a beast's head for the person's, and the skin below it closed where clothes were; gives what of it grows fur"""
    o = man["beast"]
    B = fig.at
    fig.drop(["garment", "teeth", "eye"])
    h = o["head"]
    k = h.get("size", 1)
    mid = B["head"] + np.array(h.get("at", [0, 0.065, 0.015]))
    beast = muzzle.KINDS[h["kind"]]((B["neck_01"] - mid) / k)
    own = lambda p: (p - mid) / k
    grown = []

    # the person's head comes off at the neck, where the beast's goes down into it
    body = fig.part("Character")
    body = cut_along(body | {"P0": body["P"]}, B["neck_01"][1] + 0.045 - body["P"][:, 1])
    way = coat.flow(body)
    fig.put("Character", body)
    fig.picture("Character", painted(body, way, coat, seed, 2048))
    grown.append((body, way, coat.look(body["P"], body["N"], coat.share(body))))

    q = sheet(hips(fig, body), 1024)
    way = coat.flow(q)
    fig.add("garment.bone.hips", q, painted(q, way, coat, seed, 1024), 0.8)
    grown.append((q, way, coat.look(q["P"], q["N"], coat.share(q))))

    P, I = muzzle.skinned(beast.form, np.array([-0.13, beast.neck[1] - 0.01, min(-0.15, beast.neck[2] - 0.09)]), np.array([0.13, 0.12, 0.23]), 0.0027)
    q = dict(P=mid + k * P, N=normals(P, I), I=I)
    # the jaw hangs lower than the neck begins, but ahead of it
    down = ease(B["head"][1] + 0.02, B["neck_01"][1], q["P"][:, 1]) * ease(0.03, -0.02, P[:, 2])
    q["J"] = np.tile([fig.names.index("head"), fig.names.index("neck_01"), 0, 0], (len(P), 1))
    q["W"] = np.stack([1 - down, down, 0 * down, 0 * down], 1)
    nose = mid + k * np.array([0, 0.02, 0.19])
    way = coat.flow(q, nose)
    look = coat.look(q["P"], q["N"], coat.share(q))
    grown.append((q, way, look | {"bare": np.maximum(look["bare"], beast.bald(P))}))
    q = sheet(q, 2048)
    way = coat.flow(q, nose)
    fig.add("garment.bone.head", q, painted(q, way, coat, seed + 1, 2048, lambda p, n, c: beast.paint(own(p), n, c, seed)), 0.7)

    toothed(fig, beast, mid, k)
    eyed(fig, beast, mid, k, man)

    part = Part(fig)
    for e in (1, -1):
        p, i, flat, uv, face = muzzle.ear(beast, e)
        cut = np.repeat([0, 1], len(p) // 2)
        for f in (0, 1):
            first = np.flatnonzero(cut == f)[0]
            part.add(f, mid + k * p[cut == f], i[face == f] - first, flat[f] * k, uv[cut == f], part.weights({"head": 1}, (cut == f).sum()))
    skin = {n: srgb(linear(h.get(n, c))) for n, c in dict(ear="#5a3018", tip="#b58a48", hollow="#a83a30", deep="#3a1010").items()}

    def leafy(p, kind, t, n):
        hair = noise(p * [260, 60, 260], seed + 11) * 0.5 + noise(p * [520, 120, 520], seed + 12) * 0.3
        back = mix(skin["ear"], skin["tip"], np.clip(ease(0.35, 1.0, t[:, 0]) + 0.5 * hair, 0, 1)[:, None]) * (1 + 0.35 * hair[:, None])
        inner = mix(skin["deep"], skin["hollow"], ease(0.0, 0.5, t[:, 0])[:, None]) * (1 + 0.2 * noise(p * 90, seed + 13)[:, None])
        # hair grows in over the edge
        edge = ease(0.55, 0.85, np.abs(t[:, 1]) + 0.25 * hair + 0.35 * ease(0.6, 1.0, t[:, 0]))[:, None]
        return np.where((kind == 0)[:, None], mix(inner, skin["tip"] * (1 + 0.3 * hair[:, None]), edge), back)

    part.finish("garment.bone.ears", leafy, 512, 0.8)
    return grown


def toothed(fig, beast, mid, k):
    """a beast's teeth and tusks"""
    part = Part(fig)
    only = part.weights({"head": 1}, 1)
    for root, to, bend, long, thick, made in beast.teeth():
        part.claw(1 if made == "tusk" else 0, mid + k * root, to, bend, k * long, k * thick, only, 9 if made == "tusk" else 6)
    bone = lambda p, kind, t, n: horned(t, {"color": "#efe3c2", "root": "#a8854e"}, p)
    part.finish("garment.bone.fangs", bone, 512, 0.4)


def eyed(fig, beast, mid, k, man):
    """a beast's eyes; on a skin that lives the whole of each shines"""
    head = fig.names.index("head")
    for e, side in ((1, "L"), (-1, "R")):
        ball, white, iris = muzzle.eyeball(beast, e, man.get("iris", "#d8641a"))
        n = len(ball["P"])
        ball = ball | dict(P=mid + k * ball["P"], uv=np.zeros((n, 2)), J=np.tile([head, 0, 0, 0], (n, 1)), W=np.tile([1.0, 0, 0, 0], (n, 1)))
        if "living" in man:
            ball["C"] = np.ones((n, 3))
        fig.add("iris.white" if "living" in man else "garment.bone.eye", ball | {"I": white}, None, 0.3)
        # a roughness no other part has gives it a place of its own on the sheet
        fig.add(f"iris.{side}", ball | {"I": iris}, None, 0.31)


def tail(fig, o, seed):
    """a tail in the coat, with patches of its own over that; gives what of it grows fur"""
    t, B = o["tail"], fig.at
    root = B["pelvis"] + np.array(t.get("root", [0, 0.03, -0.10]))
    line = curve([root + np.array(v) for v in ([0, 0, 0.03], *t["way"])], 21)
    part = Part(fig)
    part.tube(0, line, np.interp(np.linspace(0, 1, 21), [0, 0.3, 1], [t["thick"], t["thick"] * 0.8, t["thick"] * 0.25]), part.weights({"pelvis": 1}, 21), 12)
    v = {c: np.concatenate(x) for c, x in part.q.items()}
    q = sheet(dict(P=v["P"], N=v["N"], I=v["I"], J=v["J"], W=v["W"]), 512)
    coat = living.patches(fig.j, fig.names, fig.at.at, [*o["coat"], *t["coat"]], seed)
    lie = coat.led(unit(np.gradient(line, axis=0))[cKDTree(line).query(q["P"])[1]], q)
    fig.add("garment.bone.tail", q, painted(q, lie, coat, seed, 512), 0.9)
    return q, lie, coat.look(q["P"], q["N"], coat.share(q))


def smooth(P, I, where):
    """normals of a surface whose points are doubled along the seams of its picture"""
    _, k = np.unique(where.round(5), axis=0, return_inverse=True)
    k = k.ravel()
    Q = np.zeros((k.max() + 1, 3))
    Q[k] = P
    N = normals(Q, k[I])[k]
    # a point that no triangle has takes any way at all
    return np.where(np.linalg.norm(N, axis=1, keepdims=True) > 0.5, N, UP)


def bare(fig, man, seed):
    """a figure with only its gear on, of one stuff, `patchwork`, `scales` or old `stone`, whole or cut into `facets`, and what grows from it"""
    o = man["beast"]
    closed = sheet(whole(fig, fig.part("Character")), 1024)
    paint = living.plain(o["bare"], seed)
    surfaces = [fig.part("Character"), closed]
    if "patchwork" in o:
        paint = living.patchwork(surfaces, o["patchwork"], paint, seed)
    if "scales" in o:
        scales = lambda q, size: living.scaled(q, o["scales"] | {"size": size}, living.plain(o["bare"], seed), fig.share, fig.at, seed)
        paint = scales(surfaces, o["scales"]["size"])
    if "stone" in o:
        paint = living.weathered(surfaces, o["stone"], paint, seed)
    if "facets" in o:
        cut = living.Cut(surfaces, o["facets"]["size"], fig.share, seed)
        paint = cut.paint(paint)
        body, closed = (cut.flat(q) for q in surfaces)
        fig.move("Character", body["P"], body["N"])
    grown = living.bared(fig, closed, paint)
    if "mask" in o:
        own = living.plain(o["mask"]["color"], seed) if "color" in o["mask"] else (lambda q: scales([q], 0.6 * o["scales"]["size"])) if "scales" in o else paint
        grown.append(masked(fig, man, grown[0], own, o.get("facets")))
    if "arm" in o:
        grown += armed(fig, o["arm"], seed)
    if "flames" in o:
        living.tongues(fig, grown, living.patches(fig.j, fig.names, fig.at.at, o["flames"], seed), seed + 40)
    if "fur" in o:
        coat = living.patches(fig.j, fig.names, fig.at.at, o["fur"], seed)
        haired(fig, [(q, coat.flow(q), coat.look(q["P"], q["N"], coat.share(q))) for q in grown], seed, o["dye"])
    if "shards" in o:
        part = Part(fig)
        living.shards(part, grown, living.patches(fig.j, fig.names, fig.at.at, o["shards"], seed), seed + 40)
        if "blade" in o:
            at, hand = retarget.fist([fig.at[n][None] for n in fig.names], {n: i for i, n in enumerate(fig.names)})
            JW = np.array([[fig.names.index("hand_r"), 0, 0, 0]]), np.array([[1.0, 0, 0, 0]])
            living.blade(part, at, hand, o["blade"], JW, seed + 41)
        root, tip = (srgb(linear(c)) for c in (o["bare"], "#eefaff"))
        ice = lambda p, kind, t, n: mix(root, tip, ease(0.0, 0.9, t[:, 0] + 0.10 * noise(p * 60, seed))[:, None]) * (1 + 0.25 * ease(0.34, 0.5, np.abs(t[:, 1] - 0.5))[:, None])
        part.finish("garment.bone.shards", ice, 1024, 0.25)


def armed(fig, o, seed):
    """a weapon grown in the right fist; gives what of it burns"""
    at, hand = retarget.fist([fig.at[n][None] for n in fig.names], {n: i for i, n in enumerate(fig.names)})
    JW = np.array([[fig.names.index("hand_r"), 0, 0, 0]]), np.array([[1.0, 0, 0, 0]])
    if o["kind"] == "flail":
        above = "hand_r"
        for name, place in arms.chain(at, hand, o).items():
            joint(fig, name, above, place)
            above = name
    part = Part(fig)
    blade = arms.KINDS[o["kind"]](part, at, hand, o, JW, seed)
    if o["kind"] in arms.WOODEN:
        part.finish("garment.bone.arm", arms.wood(o["color"], seed), 1024, 0.8)
    else:
        part.finish("garment.plate.arm", arms.iron(o["color"], seed), 1024, 0.5)
    if not blade:
        return []
    q = sheet(blade | {"N": normals(blade["P"], blade["I"])}, 512)
    fig.add("garment.bone.blade", q, living.coloured(q, living.plain(o["burns"], seed), 512), 0.6)
    return [q]


def seat(fig, o):
    """the middle of a head put in place of the person's, and its size"""
    return fig.at["head"] + np.array(o.get("at", [0, 0.065, 0.015])), o.get("size", 1)


def horns(fig, o, mid, k):
    """horns with rings round them, each along its `way` from the middle of the head; those off the middle come in pairs"""
    part = Part(fig)
    only = part.weights({"head": 1}, 1)
    dyes = []
    for h in o:
        way = curve(h["way"], 44)
        t = np.linspace(0, 1, 44)
        r = h["thick"] * np.clip(1 - t ** h.get("blunt", 1.7), 0.03, 1)
        ring = h.get("rings", 0)
        r = r * (1 + (0.10 * (1 - np.abs(2 * (t * ring % 1) - 1)) * (1 - t) if ring else 0))
        for e in (1, -1) if h["way"][-1][0] else (1,):
            part.tube(len(dyes), mid + k * way * [e, 1, 1], k * r, only, 12)
        dyes.append(h)

    def paint(p, kind, t, n):
        c = np.zeros((len(p), 3))
        for i, h in enumerate(dyes):
            on = kind == i
            groove = ease(0.45, 0.1, np.abs(t[on, 0] * h.get("rings", 0) % 1 - 0.5) * 2 if h.get("rings") else np.ones(on.sum()))
            c[on] = horned(t[on], h, p[on]) * (1 - 0.35 * (1 - groove) * bool(h.get("rings")))[:, None]
        return c

    part.finish("garment.bone.horns", paint, 1024, 0.5)


def locks(fig, o, seed):
    """matted locks that stand out of the scalp, bend over and hang over whatever is worn, as `long` as that behind and shorter in front"""
    B, r = fig.at, np.random.default_rng(seed)
    q = fig.part("Character")
    mid = B["head"] + [0, 0.075, 0.01]
    way = unit(q["P"] - mid)
    # the hairline runs from the brow behind the ears to the nape
    crown = way @ unit(np.array([0, 0.86, -0.51])) > o.get("line", 0.22)
    far = np.linalg.norm(q["P"] - mid, axis=1)
    t, w = fur.planted(q["P"], q["N"], q["I"], np.where(crown & (far < 0.16), o["apart"], np.inf), seed)
    roots, out = (np.einsum("tk,tkc->tc", w, q[k][q["I"][t]]) for k in ("P", "N"))
    under = [fig.part(n["name"]) for n in fig.j["nodes"] if "mesh" in n and re.match("Character|garment", n["name"])]
    skin, lie = np.concatenate([u["P"] for u in under]), np.concatenate([u["N"] for u in under])
    tree = cKDTree(skin)
    # an ear sticks out between them: one lock falls before it, the next behind
    ear = (np.abs(skin[:, 0]) > 0.082) & (np.abs(skin[:, 1] - mid[1]) < 0.13)
    part = Part(fig)
    rows = 15
    for k, (p, n) in enumerate(zip(roots, unit(out))):
        front = ease(0.0, 0.75, n[2])
        long = o["long"] * (1 - 0.35 * front) * r.uniform(0.72, 1.08)
        thick = o["thick"] * r.uniform(0.8, 1.2)
        # one on the crown leans out at once, and one at the brow goes back off the face
        side = unit(n * [1, 0, 1] + [0.6 * np.sign(n[0]) * front, 0, -0.9 * front])
        d = unit(0.55 * n + side + [0, 0.25, 0] + r.normal(0, 0.14, 3))
        line = [p - 0.006 * n]
        lie[ear] = [0, 0, 1 if p[2] > skin[ear, 2].mean() else -1]
        for i in range(rows - 1):
            d = unit(d + ease(-1, 5, i) * np.array([0, -0.75, 0]) + r.normal(0, 0.05, 3))
            x = line[-1] + d * long / (rows - 1)
            j = tree.query(x)[1]
            off = (x - skin[j]) @ lie[j]
            if i > 1 and off < thick + 0.003 and np.linalg.norm(x - skin[j]) < 0.07:
                x = x + lie[j] * (thick + 0.004 - off)
                d = unit(x - line[-1])
            line.append(x)
        line = np.array(line)
        line[1:-1] = (line[:-2] + 2 * line[1:-1] + line[2:]) / 4
        low = 0.6 * ease(B["neck_01"][1] + 0.05, B["spine_04"][1] - 0.05, line[:, 1])
        s = np.linspace(0, 1, rows)
        size = thick * (1 - 0.62 * s**2) * (1 + 0.13 * np.sin(s * 40 + k))
        size[-1] = 0.0006
        part.tube(0, line, size, part.each([{"head": 1 - v, "spine_04": v} for v in low]), 6)
    root, tip = (srgb(linear(o[c])) for c in ("root", "color"))

    def matted(p, kind, t, n):
        c = mix(root, tip, ease(0.0, 0.45, t[:, 0] + 0.2 * noise(p * 70, seed))[:, None])
        return c * (1 + 0.20 * np.sin(t[:, 0] * 75 + t[:, 1] * 6) + 0.22 * noise(p * [500, 120, 500], seed + 1))[:, None]

    part.finish("garment.bone.locks", matted, 1024, 0.9)


def masked(fig, man, body, paint, facets=None):
    """a head of some other stuff for the person's, which comes off at the neck: one with hollow eyes, that something shines in, or a
    beast's, which has eyes and teeth; `paint` tells its colours by place, or gives what does so for its surface"""
    B, o = fig.at, man["beast"]["mask"]
    fig.drop(["teeth", "eye", "hair.main", "hair.scalp", "hair.beard"])
    mid, k = seat(fig, o)
    # its neck is as thick as the one it goes on
    top = B["neck_01"][1] + 0.04
    ring = body["P"][np.abs(body["P"][:, 1] - top) < 0.006]
    axis = (ring.min(0) + ring.max(0)) / 2
    beast = o["kind"] in fiend.KINDS
    head = (fiend if beast else mask).KINDS[o["kind"]]((axis - mid) / k, np.hypot(*(ring - axis)[:, [0, 2]].T).mean() / k)
    fig.put("Character", cut_along(body | {"P0": body["P"]}, top - body["P"][:, 1]))

    low, high = (head.low, head.high) if beast else (np.array([-0.13, 0, -0.15]), np.array([0.13, 0.15, 0.17]))
    P, I = muzzle.skinned(head.form, np.minimum(low, [0, head.neck[1] - 0.02, 0]), high, head.step)
    q = dict(P=mid + k * P, N=normals(P, I), I=I)
    down = ease(B["head"][1] + 0.02, B["neck_01"][1], q["P"][:, 1]) * ease(0.03, -0.02, P[:, 2])
    q["J"] = np.tile([fig.names.index("head"), fig.names.index("neck_01"), 0, 0], (len(P), 1))
    q["W"] = np.stack([1 - down, down, 0 * down, 0 * down], 1)
    if "scales" in man["beast"]:
        paint = paint(q)
    if facets:
        cut = living.Cut([q], 0.5 * facets["size"], lambda q, part: ease(0.01, 0.05, q["P"][:, 2] - mid[2]) * ease(0.06, 0.03, q["P"][:, 1] - mid[1]), 7)
        q, paint = cut.flat(q), cut.paint(paint)
    if beast:
        q["N"] = np.where(np.isfinite(q["N"]), q["N"], UP)
        q = sheet(q, 2048)
        own = lambda p, n: head.paint((p - mid) / k, n, paint(p, n), man["seed"])
        fig.add("garment.bone.head", q, living.coloured(q, own, 2048), 0.6)
        toothed(fig, head, mid, k)
        eyed(fig, head, mid, k, man)
        return q
    deep = ((head.whole(muzzle.both(P)) < -0.006) & (P[:, 1] > -0.024))[I].all(1)
    q["N"] = np.where(np.isfinite(q["N"]), q["N"], UP)
    lit, q = sheet(q | {"I": I[deep]}, 512), sheet(q | {"I": I[~deep]}, 2048)
    shut = lambda p: np.maximum(head.shut(p), ease(-0.002, -0.006, head.whole(muzzle.both(p))))
    dark = lambda p, n: paint(p, n) * (1 - 0.9 * shut((p - mid) / k))[:, None]
    fig.add("garment.bone.head", q, living.coloured(q, dark, 2048), 0.5)
    fig.add("iris.hollow", lit, np.ones((64, 64, 3)), 0.31)
    return q


def main(who, book, folder):
    man = json.loads(Path(book).read_text())["people"][who]
    o, folder = man["beast"], Path(folder)
    fig = Figure(folder / ("laid.glb" if "remains" in man else "pigment.glb"))
    seed = man.get("seed") or int(who)
    if "limbs" in o:
        stretched(fig, o["limbs"])
    if "bare" in o:
        bare(fig, man, seed)
    elif "mask" in o:
        skin, paint = fig.part("Character"), living.plain(o["mask"]["color"], seed)
        fig.picture("Character", living.coloured(skin, paint, 2048))
        masked(fig, man, skin, paint)
    if "coat" in o:
        coated(fig, man, seed)
    if "steed" in o:
        steed.mounted(fig, o["steed"], seed)
    if "pelts" in o:
        furred(fig, o["pelts"], seed)
    if "wings" in o:
        wings(fig, o["wings"], seed)
    if "goblin" in o:
        goblin(fig, o["goblin"], seed)
    if "bark" in o:
        bark(fig, o["bark"], seed)
    # an animal's head and bark come in place of all that is worn, so what is grown goes on after them
    if "arm" in o and "bare" not in o:
        armed(fig, o["arm"], seed)
    if "horns" in o:
        horns(fig, o["horns"], *seat(fig, o.get("mask", o.get("head", {}))))
    if "fangs" in o:
        fangs(fig, o["fangs"])
    if "locks" in o:
        locks(fig, o["locks"], seed)
    if "claws" in o:
        claws(fig, o["claws"])
    prune(fig.j)
    write(folder / "beast.glb", fig.j, bytes(fig.b))


if __name__ == "__main__":
    main(*sys.argv[1:])
