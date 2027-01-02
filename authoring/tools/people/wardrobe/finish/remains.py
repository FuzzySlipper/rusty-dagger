"""remains.py ID BOOK DIR: what the dead have left, and the torn cloth of anyone else. DIR/pigment.glb -> DIR/laid.glb: a skeleton under the clothes, the skin gone or
withered onto it and holed, cloth in tatters and bandages wound round it, as the recipe's `remains` says. Its light is painted on
afterwards (light.py)."""

import io
import json
import os
import re
import sys
from pathlib import Path

import numpy as np
from PIL import Image
from scipy.ndimage import distance_transform_edt, gaussian_filter, maximum_filter
from scipy.sparse import coo_matrix, diags
from scipy.sparse.csgraph import connected_components
from scipy.spatial import cKDTree

import skeleton
from glb import append, open_glb, prune, read, write
from light import Body, ease, noise, normals, raster, srgb

BONES = Path(os.environ["WARDROBE_CLIPS"]) / "bones/source"
TAU = 2 * np.pi
# what each kind of bone is beside the rest: gristle and the disks of the spine are darker, teeth a little yellower
TINT = {"disk": (0.34, 0.25, 0.19), "gristle": (0.80, 0.70, 0.52), "tooth": (1.06, 1.0, 0.82)}
# the joints that say where on the body a place is
PARTS = {"hands": "hand|index|middle|ring|pinky|thumb", "feet": "foot|ball", "arms": "arm|elbow|bicep|delt|armtop"}
PARTS |= {"legs": "thigh|calf|knee|hamstring", "head": "head|eye", "trunk": "spine|pelvis|clavicle|neck|pec|lat_|scap|trap|armpit|bell|back|glute|groin|hipside|breast"}


def linear(c):
    c = np.array([int(c[i : i + 2], 16) for i in (1, 3, 5)]) / 255
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


class Figure:
    """the figure's parts as arrays, and the file they came from"""

    def __init__(s, path):
        s.j, b = open_glb(path)
        s.b = bytearray(b)
        s.at = Body(s.j, b)
        s.names = [s.j["nodes"][i]["name"] for i in s.j["skins"][0]["joints"]]

    def node(s, name):
        return next((n for n in s.j["nodes"] if "mesh" in n and n["name"] == name), None)

    def part(s, name):
        p = s.j["meshes"][s.node(name)["mesh"]]["primitives"][0]
        q = {k: read(s.j, bytes(s.b), v) for k, v in p["attributes"].items()}
        W = q["WEIGHTS_0"].astype(float)
        return dict(
            P=q["POSITION"].astype(float),
            N=q["NORMAL"].astype(float),
            uv=q["TEXCOORD_0"].astype(float),
            J=q["JOINTS_0"].astype(int),
            W=W / W.sum(1, keepdims=True),
            I=read(s.j, bytes(s.b), p["indices"]).astype(int).reshape(-1, 3),
        )

    def _mesh(s, q, material):
        a = {
            "POSITION": append(s.j, s.b, q["P"].astype("<f4"), 5126, "VEC3", with_bounds=True),
            "NORMAL": append(s.j, s.b, q["N"].astype("<f4"), 5126, "VEC3"),
            "TEXCOORD_0": append(s.j, s.b, q["uv"].astype("<f4"), 5126, "VEC2"),
            "JOINTS_0": append(s.j, s.b, q["J"].astype("<u2"), 5123, "VEC4"),
            "WEIGHTS_0": append(s.j, s.b, q["W"].astype("<f4"), 5126, "VEC4"),
        }
        if "C" in q:
            a["COLOR_0"] = append(s.j, s.b, np.c_[q["C"], np.ones(len(q["C"]))].astype("<f4"), 5126, "VEC4")
        I = append(s.j, s.b, q["I"].astype("<u4").ravel(), 5125, "SCALAR")
        return {"primitives": [{"attributes": a, "indices": I, "material": material}]}

    def put(s, name, q):
        """a part's new surface in place of the old; the face's shapes go with that"""
        m = s.j["meshes"][s.node(name)["mesh"]]
        m.pop("weights", None)
        m.pop("extras", None)
        s.node(name).pop("weights", None)
        m["primitives"] = s._mesh(q, m["primitives"][0]["material"])["primitives"]

    def only(s, name, I):
        """some of a part's triangles in place of all; its points and the face's shapes stay"""
        p = s.j["meshes"][s.node(name)["mesh"]]["primitives"][0]
        p["indices"] = append(s.j, s.b, I.astype("<u4").ravel(), 5125, "SCALAR")

    def move(s, name, P, N):
        """a part's points where they are now; its triangles and the face's shapes stay"""
        a = s.j["meshes"][s.node(name)["mesh"]]["primitives"][0]["attributes"]
        for k, v in (("POSITION", P), ("NORMAL", N)):
            c = s.j["accessors"][a[k]]
            o = s.j["bufferViews"][c["bufferView"]].get("byteOffset", 0) + c.get("byteOffset", 0)
            v = v.astype("<f4")
            s.b[o : o + v.nbytes] = v.tobytes()
            if "min" in c:
                c["min"], c["max"] = v.min(0).tolist(), v.max(0).tolist()

    def picture(s, name, pixels=None):
        """a part's own colours, or those to give it"""
        m = s.j["materials"][s.j["meshes"][s.node(name)["mesh"]]["primitives"][0]["material"]]
        t = m["pbrMetallicRoughness"]["baseColorTexture"]
        i = s.j["images"][s.j["textures"][t["index"]]["source"]]
        v = s.j["bufferViews"][i["bufferView"]]
        if pixels is None:
            o = v.get("byteOffset", 0)
            return np.asarray(Image.open(io.BytesIO(bytes(s.b[o : o + v["byteLength"]]))).convert("RGB"), float) / 255
        i["bufferView"] = s._store(pixels)
        i["mimeType"] = "image/png"

    def _store(s, pixels):
        f = io.BytesIO()
        Image.fromarray((np.clip(pixels, 0, 1) * 255 + 0.5).astype("u1")).save(f, "PNG", compress_level=1)
        s.b.extend(bytes(-len(s.b) % 4))
        s.j["bufferViews"].append({"buffer": 0, "byteOffset": len(s.b), "byteLength": len(f.getvalue())})
        s.b.extend(f.getvalue())
        return len(s.j["bufferViews"]) - 1

    def add(s, name, q, pixels, rough=0.8):
        """a part of its own; its colours may be its points' instead of a picture"""
        j = s.j
        pbr = {"metallicFactor": 0, "roughnessFactor": rough}
        if pixels is not None:
            j["images"].append({"mimeType": "image/png", "bufferView": s._store(pixels)})
            j["textures"].append({"source": len(j["images"]) - 1})
            pbr["baseColorTexture"] = {"index": len(j["textures"]) - 1}
        j["materials"].append({"name": name, "doubleSided": True, "pbrMetallicRoughness": pbr})
        j["meshes"].append(s._mesh(q, len(j["materials"]) - 1))
        j["nodes"].append({"name": name, "mesh": len(j["meshes"]) - 1, "skin": 0})

    def drop(s, names):
        for n in s.j["nodes"]:
            if "mesh" in n and any(n["name"].startswith(k) for k in names):
                n.pop("mesh")
                n.pop("skin", None)

    def share(s, q, kind):
        """how much of each point goes with the joints of that part of the body"""
        return (q["W"] * np.array([bool(re.search(PARTS[kind], n)) for n in s.names])[q["J"]]).sum(1)


def laid_out(charts, S=2048, pad=3.0):
    """places flat pieces, each an array of points in metres, side by side on a sheet of S texels as large as they will go; returns
    each one's points in 0..1 and the texels a metre takes"""
    lo = np.array([c.min(0) for c in charts])
    size = np.array([c.max(0) for c in charts]) - lo
    order = np.argsort(-size[:, 1])

    def fit(k):
        at = np.zeros((len(charts), 2))
        x = y = tall = 0.0
        for i in order:
            w, h = size[i] * k + 2 * pad
            if x + w > S:
                x, y, tall = 0.0, y + tall, 0.0
            if w > S or y + h > S:
                return None
            at[i] = x + pad, y + pad
            x += w
            tall = max(tall, h)
        return at

    a, b = 50.0, 20000.0
    for _ in range(22):
        k = (a * b) ** 0.5
        a, b = (k, b) if fit(k) is not None else (a, k)
    at = fit(a)
    return [((c - lo[i]) * a + at[i]) / S for i, c in enumerate(charts)], a


def boxed(P, I, group):
    """cuts a surface into pieces that each face one of six ways and lie flat there: the triangles' corners and pieces"""
    n = np.cross(P[I[:, 1]] - P[I[:, 0]], P[I[:, 2]] - P[I[:, 0]])
    ax = np.abs(n).argmax(1)
    face = ax * 2 + (n[np.arange(len(n)), ax] > 0)
    e = np.sort(I[:, [0, 1, 1, 2, 2, 0]].reshape(-1, 2), 1)
    t = np.repeat(np.arange(len(I)), 3)
    o = np.lexsort(e.T)
    same = (e[o][1:] == e[o][:-1]).all(1)
    a, b = t[o][1:][same], t[o][:-1][same]
    ok = (face[a] == face[b]) & (group[a] == group[b])
    _, piece = connected_components(coo_matrix((np.ones(ok.sum()), (a[ok], b[ok])), (len(I),) * 2), False)
    return piece, ax


def bones(fig, o, seed):
    """the skeleton as one part, each bone with its own stains and the cracks of its age"""
    S = skeleton.assemble(fig.at, BONES, o.get("stout", 1.08), o.get("jaw", 0), o.get("skull", 1))
    P = np.concatenate([p for *_, p, _ in S])
    N = np.concatenate([normals(p, t) for *_, p, t in S])
    first = np.cumsum([0] + [len(p) for *_, p, _ in S])
    I = np.concatenate([t + first[k] for k, (*_, t) in enumerate(S)])
    group = np.repeat(np.arange(len(S)), [len(t) for *_, t in S])
    joint = np.repeat([fig.names.index(n) for _, n, *_ in S], [len(p) for *_, p, _ in S])
    piece, ax = boxed(P, I, group)
    key, back = np.unique(np.stack([np.repeat(piece, 3), I.ravel()], 1), axis=0, return_inverse=True)
    v = key[:, 1]
    flat = np.array([[2, 1], [0, 2], [0, 1]])
    axis = np.zeros(piece.max() + 1, int)
    axis[piece] = ax
    xy = np.take_along_axis(P[v], flat[axis[key[:, 0]]], 1)
    cuts = np.flatnonzero(np.diff(key[:, 0])) + 1
    uv, k = laid_out(np.split(xy, cuts))
    q = dict(P=P[v], N=N[v], uv=np.concatenate(uv), I=back.reshape(-1, 3), W=np.tile([1.0, 0, 0, 0], (len(v), 1)))
    q["J"] = np.stack([joint[v], *[np.zeros(len(v), int)] * 3], 1)
    print("  ", len(S), "bones", len(I), "triangles", len(uv), "pieces", round(k / 1000, 2), "texels a mm")
    size = 2048
    at, tri, a, b = raster(q["uv"], q["I"], size)
    ww = np.stack([a, b, 1 - a - b], 1)
    p = np.einsum("tk,tkc->tc", ww, q["P"][q["I"][tri]])
    tint = np.array([TINT.get(kind, (1, 1, 1)) for kind, *_ in S])[group[tri]]
    stain = 0.6 * noise(p * 22, seed + 1) + 0.4 * noise(p * 70, seed + 2)
    each = np.random.default_rng(seed).normal(0, 0.05, len(S))[group[tri]]
    # a crack is where a slow noise crosses its middle, on some of the bone
    run = np.abs(noise(p * [46, 30, 46], seed + 3))
    crack = ease(0.022, 0.006, run) * ease(0.18, 0.34, noise(p * 15, seed + 4)) * (tint.min(1) > 0.9)
    pore = ease(0.66, 0.76, noise(p * 210, seed + 5)) * ease(0.0, 0.35, noise(p * 24, seed + 6))
    c = srgb(linear(o.get("color", "#d8cba6")))[None] * tint * (1 + each[:, None])
    c = c * (1 + np.clip(stain, -1, 1)[:, None] * [0.10, 0.14, 0.22]) * (1 - 0.62 * crack[:, None]) * (1 - 0.42 * pore[:, None])
    fig.add("garment.bone", q, spread(size, at, c), 0.72)
    return S


def spread(size, at, c):
    """texels on a picture, drawn out a little past the edges of their pieces"""
    out = np.zeros((size * size, 3))
    out[at] = c
    gone = np.ones(size * size, bool)
    gone[at] = False
    i = distance_transform_edt(gone.reshape(size, size), return_distances=False, return_indices=True)
    return out.reshape(size, size, 3)[i[0], i[1]]


def welded(P):
    """one number for the points that lie on one another, and how many there are"""
    _, k = np.unique(P.round(5), axis=0, return_inverse=True)
    return k.ravel(), int(k.max()) + 1


def wither(q, S, o, hold):
    """draws the skin in onto the bones, `thick` metres off them and at most `deep` metres from where it was"""
    k, n = welded(q["P"])
    some = np.zeros(n, int)
    some[k] = np.arange(len(k))
    P = q["P"][some]
    I = k[q["I"]]
    r = np.random.default_rng(3)
    dots = []
    for *_, p, t in S:
        A = np.linalg.norm(np.cross(p[t[:, 1]] - p[t[:, 0]], p[t[:, 2]] - p[t[:, 0]]), axis=1)
        c = r.choice(len(t), max(8, int(A.sum() / 2 / 9e-6)), p=A / A.sum())
        u = r.dirichlet([1, 1, 1], len(c))
        dots.append(np.einsum("tk,tkc->tc", u, p[t[c]]))
    bone = cKDTree(np.concatenate(dots))
    a = I[:, [0, 1, 2, 1, 2, 0]].ravel()
    b = I[:, [1, 2, 0, 0, 1, 2]].ravel()
    L = coo_matrix((np.ones(len(a)), (a, b)), (n, n)).tocsr()
    L.data[:] = 1
    L = diags(1 / np.maximum(np.asarray(L.sum(1)).ravel(), 1)) @ L
    way = -normals(P, I)
    for _ in range(6):
        way = L @ way
    way /= np.linalg.norm(way, axis=1, keepdims=True) + 1e-9
    limit = o.get("deep", 0.035) * (1 - hold[some])
    gone = np.zeros(n)
    for step in range(16):
        d, _ = bone.query(P + way * gone[:, None], workers=4)
        gone = np.clip(gone + 0.6 * (d - o.get("thick", 0.004)), 0, limit)
        gone = 0.5 * gone + 0.5 * (L @ gone)
    P = P + way * gone[:, None]
    N = normals(P, I)
    print("   withered by", np.round(1000 * np.percentile(gone, [10, 50, 90]), 1), "mm")
    return q | {"P": P[k], "N": N[k]}


def cut_along(q, f):
    """the part of a surface where f, given at its points, is above nothing, its edge cut through the triangles"""
    I, new = [], {}
    have = {k: list(q[k]) for k in ("P", "N", "uv", "J", "W", "P0")}

    def between(a, b):
        key = (min(a, b), max(a, b))
        if key not in new:
            t = f[a] / (f[a] - f[b])
            w = {}
            for v, s in ((a, 1 - t), (b, t)):
                for i, x in zip(q["J"][v], q["W"][v]):
                    w[int(i)] = w.get(int(i), 0) + s * x
            w = sorted(w.items(), key=lambda x: -x[1])[:4]
            w += [(0, 0.0)] * (4 - len(w))
            for c in ("P", "N", "uv", "P0"):
                have[c].append(q[c][a] * (1 - t) + q[c][b] * t)
            have["J"].append(np.array([i for i, _ in w]))
            have["W"].append(np.array([x for _, x in w]) / sum(x for _, x in w))
            new[key] = len(have["P"]) - 1
        return new[key]

    inside = f[q["I"]] > 0
    some = inside.sum(1)
    I.append(q["I"][some == 3])
    extra = []
    for t, s in zip(q["I"][(some > 0) & (some < 3)], inside[(some > 0) & (some < 3)]):
        k = int(np.argmax(s if s.sum() == 1 else ~s))
        a, b, c = t[k], t[(k + 1) % 3], t[(k + 2) % 3]
        ab, ac = between(a, b), between(a, c)
        extra += [(a, ab, ac)] if s.sum() == 1 else [(ab, b, c), (ab, c, ac)]
    I = np.concatenate([*I, np.array(extra, int).reshape(-1, 3)])
    use, I = np.unique(I, return_inverse=True)
    return {k: np.array(v)[use] for k, v in have.items()} | {"I": I.reshape(-1, 3)}


def halved(q):
    """every triangle in four, so that what is cut out of a surface has a smooth edge"""
    e = np.sort(q["I"][:, [0, 1, 1, 2, 2, 0]].reshape(-1, 2), 1)
    e, mid = np.unique(e, axis=0, return_inverse=True)
    mid = mid.reshape(-1, 3) + len(q["P"])
    out = {k: np.concatenate([q[k], (q[k][e[:, 0]] + q[k][e[:, 1]]) / 2]) for k in ("P", "N", "uv", "P0")}
    # the four joints that weigh most of the two ends' eight
    J, W = np.concatenate([q["J"][e[:, 0]], q["J"][e[:, 1]]], 1), np.concatenate([q["W"][e[:, 0]], q["W"][e[:, 1]]], 1) / 2
    for a in range(4):
        for b in range(4, 8):
            same = J[:, a] == J[:, b]
            W[same, a] += W[same, b]
            W[same, b] = 0
    top = np.argsort(-W, 1)[:, :4]
    J, W = np.take_along_axis(J, top, 1), np.take_along_axis(W, top, 1)
    out["J"] = np.concatenate([q["J"], J])
    out["W"] = np.concatenate([q["W"], W / W.sum(1, keepdims=True)])
    a, b, c = q["I"].T
    ab, bc, ca = mid.T
    out["I"] = np.concatenate([np.stack(t, 1) for t in ((a, ab, ca), (ab, b, bc), (ca, bc, c), (ab, bc, ca))])
    return out


def worst(B):
    """where the dead rot first: the place and how far round it"""
    eyes = (B["eye.L"] + B["eye.R"]) / 2
    return {
        "nose": (eyes + [0, -0.036, 0.022], [0.013, 0.02, 0.03]),
        "eyes": (eyes + [0.032, 0.0, 0.01], [0.017, 0.011, 0.03]),
        "mouth": (eyes + [0, -0.073, 0.0], [0.026, 0.013, 0.05]),
        "cheek": (eyes + [0.045, -0.06, -0.01], [0.018, 0.022, 0.03]),
        "belly": (B["spine_02"] + [0.0, -0.02, 0.1], [0.11, 0.1, 0.1]),
        "chest": (B["spine_04"] + [0.0, -0.08, 0.1], [0.2, 0.13, 0.12]),
    }


def rot(p, o, seed, B):
    """how sound the skin is at a place: below nothing it has rotted through. `worn` says how far gone its worst places are."""
    n = 0.62 * noise(p * [21, 12, 21], seed + 11) + 0.38 * noise(p * [58, 34, 58], seed + 12)
    for k, much in o.get("worn", {}).items():
        c, r = worst(B)[k]
        # those beside the middle are on both sides
        x = np.abs(p[:, 0]) if k == "eyes" else p[:, 0]
        n = n + much * np.exp(-(((np.stack([x, p[:, 1], p[:, 2]], 1) - c) / r) ** 2).sum(1))
    return 0.62 - 1.1 * o.get("holes", 0.3) - n


def flesh(fig, S, o, seed):
    """what skin there is: withered, kept only on the parts it is said to be on, rotted through in places and dark within.
    Returns it as it was before it was holed."""
    q = fig.part("Character")
    q["P0"] = q["P"].copy()
    q = halved(q)
    keep = o.get("keep", ["hands", "feet", "arms", "legs", "trunk"])
    there = sum(fig.share(q, k) for k in keep)
    # the head's skin ends in a ragged edge at the throat
    there -= ease(-0.01, 0.05, q["P0"][:, 1] - fig.at["neck_01"][1] - 0.035) * ("head" not in keep)
    tough = 0.35 * (fig.share(q, "hands") + fig.share(q, "feet"))
    q = wither(q, S, o, 0.3 * fig.share(q, "hands"))
    whole = lambda p, at, hard: np.minimum(rot(p, o, seed, fig.at) + hard, 1.2 * (at - 0.5) + 0.22 * noise(p * 40, seed + 13))
    f = whole(q["P0"], there, tough)
    size = 2048
    at, tri, a, b = raster(q["uv"], q["I"], size)
    ww = np.stack([a, b, 1 - a - b], 1)
    take = lambda v: np.einsum("tk,tk...->t...", ww, v[q["I"][tri]])
    p = take(q["P0"])
    near = whole(p, take(there), take(tough))
    px = fig.picture("Character")
    px = np.asarray(Image.fromarray((px * 255).astype("u1")).resize((size, size), Image.LANCZOS), float).reshape(-1, 3)[at] / 255
    blotch = ease(-0.25, 0.5, noise(p * 11, seed + 14) + 0.5 * noise(p * 34, seed + 15))[:, None]
    stain = srgb(linear(o.get("stain", "#5a4a2c"))) / max(srgb(linear(o.get("stain", "#5a4a2c"))).max(), 1e-3)
    px = px * (1 - 0.55 * blotch + 0.55 * blotch * stain)
    edge = ease(0.16, 0.0, near)[:, None]
    px = px * (1 - edge * np.array([0.55, 0.72, 0.78]))
    fig.picture("Character", spread(size, at, px))
    uncut = q
    q = cut_along(q, f)
    print("   skin left", len(q["I"]), "triangles")
    fig.put("Character", q)
    # the dark seen through a hole is the skin's own other side
    inner = q | {"P": q["P"] - q["N"] * 0.0016, "N": -q["N"], "I": q["I"][:, ::-1]}
    fig.add("garment.boots.lining.flesh", inner, np.tile(srgb(linear(o.get("inside", "#2a1712"))), (64, 64, 1)), 1.0)
    return uncut


def tatter(fig, name, o, seed):
    """cloth worn through: holes, more of them near its hem, and the hem itself torn into tongues `hem` metres long. An `edge`
    colour borders the tears."""
    q = fig.part(name)
    q = halved(q | {"P0": q["P"]})
    low = np.percentile(q["P"][:, 1], 0.5)
    c = fig.at["spine_02"]

    def sound(p):
        up = p[:, 1] - low
        turn = np.arctan2(p[:, 0] - c[0], p[:, 2] - c[2])
        round_ = np.stack([np.cos(turn) * 3.2, up * 1.1, np.sin(turn) * 3.2], 1)
        tongue = 0.5 + 0.5 * noise(round_ * 3.1, seed + 21) + 0.25 * noise(round_ * 8.3, seed + 22)
        hem = (up - o.get("hem", 0.12) * np.clip(tongue, 0, 1.3)) * 9
        n = 0.6 * noise(p * [24, 15, 24], seed + 23) + 0.4 * noise(p * [60, 44, 60], seed + 24)
        return np.minimum(hem, 0.66 - 1.0 * o.get("holes", 0.2) * ease(o.get("reach", 0.55), 0.05, up) - n)

    if "edge" in o:
        px = fig.picture(name)
        size = len(px)
        at, tri, a, b = raster(q["uv"], q["I"], size)
        p = np.einsum("tk,tkc->tc", np.stack([a, b, 1 - a - b], 1), q["P"][q["I"][tri]])
        k = ease(0.13, 0.09, sound(p))[:, None]
        px = px.reshape(-1, 3)[at]
        fig.picture(name, spread(size, at, px * (1 - k) + k * srgb(linear(o["edge"])) * (0.9 + 0.2 * noise(p * 60, seed)[:, None])))
    fig.put(name, cut_along(q, sound(q["P"])))


class Round:
    """how far out a body stands round an axis"""

    def __init__(s, P, c, way, front, s0, s1, far=0.3):
        s.c, s.a = np.asarray(c, float), way / np.linalg.norm(way)
        s.u = front - s.a * (front @ s.a)
        s.u /= np.linalg.norm(s.u)
        s.v = np.cross(s.a, s.u)
        s.s0, s.s1 = s0, s1
        d = P - s.c
        h, x, y = d @ s.a, d @ s.u, d @ s.v
        r = np.hypot(x, y)
        ok = (h > s0 - 0.01) & (h < s1 + 0.01) & (r < far)
        s.rows, s.turns = max(4, int((s1 - s0) / 0.008)), 72
        g = np.zeros((s.rows + 1, s.turns))
        i = np.clip(((h[ok] - s0) / (s1 - s0) * s.rows).round().astype(int), 0, s.rows)
        np.maximum.at(g, (i, (np.arctan2(y[ok], x[ok]) / TAU * s.turns).round().astype(int) % s.turns), r[ok])
        g = maximum_filter(g, (5, 7), mode=("nearest", "wrap"))
        s.g = gaussian_filter(g, (1.0, 1.6), mode=("nearest", "wrap"))

    def at(s, turn, h, off):
        y = np.clip((h - s.s0) / (s.s1 - s.s0), 0, 1) * s.rows
        x = (turn / TAU % 1) * s.turns
        j, b = np.minimum(y.astype(int), s.rows - 1), x.astype(int) % s.turns
        g = lambda k: s.g[k, b] * (1 - x % 1) + s.g[k, (b + 1) % s.turns] * (x % 1)
        r = (g(j) * (1 - (y - j)) + g(j + 1) * (y - j) + off)[..., None]
        return s.c + s.a * h[..., None] + r * (s.u * np.cos(turn)[..., None] + s.v * np.sin(turn)[..., None])


def bandage(fig, body, S, o, seed):
    """strips of linen wound about the limbs, the trunk and the skull, or only what is named in `on`, with turns missing and ends
    hanging loose"""
    only = o.get("on", ["arms", "thighs", "shins", "feet", "trunk", "head"])
    r = np.random.default_rng(seed + 31)
    B, wide = fig.at, o.get("wide", 0.05)
    strips = []  # (points across and along, the body they lie on)

    def turn(way, h, tilt, w, lift, arc=(0, TAU), on=None):
        """one strip part or all of the way round, its edges a little uneven"""
        n = max(8, int((arc[1] - arc[0]) / TAU * 40))
        t = np.linspace(*arc, n + 1)
        fray = lambda k: 0.1 * np.interp(np.linspace(0, 9, n + 1), np.arange(10), r.normal(0, 1, 10)) * k
        across = np.array([-0.5, -0.17, 0.17, 0.5])
        hh = h + tilt * np.sin(t + r.random() * TAU)[:, None] + w * (across + np.stack([fray(1), 0 * t, 0 * t, fray(1)], 1))
        off = lift + np.array([0.0006, 0.0022, 0.0024, 0.0012])
        strips.append((way.at(np.repeat(t[:, None], 4, 1), hh, np.broadcast_to(off, hh.shape)), on))

    def loose(at, out, long, w, on):
        """an end hanging from a place, clear of the ground"""
        long = min(long, at[1] - 0.04)
        if long < 0.04:
            return
        n = 7
        t = np.linspace(0, 1, n + 1)[:, None]
        side = np.cross([0, 1.0, 0], out)
        side /= np.linalg.norm(side) + 1e-9
        curl = r.normal(0, 0.014, 2)
        mid = at + out * (0.004 + 0.016 * t + curl[0] * t * t) - np.array([0, 1.0, 0]) * long * t + side * curl[1] * t * t
        taper = 1 - 0.55 * t**2
        strips.append((mid[:, None] + side * (np.array([-0.5, -0.17, 0.17, 0.5]) * w * taper)[..., None], on))

    def wind(P, a, b, front, lo, hi, miss, far, on, most=0.012):
        L = np.linalg.norm(b - a)
        way = Round(P, a, b - a, front, lo * L - 0.03, hi * L + 0.03, far)
        h, k = lo * L + wide / 2, 0
        while h < hi * L:
            if r.random() > miss:
                turn(way, h, r.uniform(-1, 1) * most, wide * r.uniform(0.85, 1.15), 0.001 + 0.0014 * (k % 2), on=on)
                if r.random() < o.get("loose", 0.14):
                    t = np.array([r.random() * TAU])
                    p = way.at(t, np.array([h]), np.array([0.002]))[0]
                    out = p - way.at(t, np.array([h]), np.array([-0.05]))[0]
                    loose(p, out / np.linalg.norm(out), r.uniform(0.05, 0.13), wide * 0.6, on)
            h += wide * r.uniform(0.62, 0.95)
            k += 1

    P, arms = body["P"], fig.share(body, "arms")
    gap = o.get("gaps", 0.14)
    ahead = np.array([0, 0, 1.0])
    for s in "lr":
        mine = P[:, 0] * (1 if s == "l" else -1) > 0
        arm = P[mine & (arms + fig.share(body, "hands") > 0.5)]
        leg = P[mine & (fig.share(body, "legs") + fig.share(body, "feet") > 0.35)]
        j = lambda n: B[f"{n}_{s}"]
        if "arms" in only:
            wind(arm, j("upperarm"), j("lowerarm"), ahead, 0.12, 0.84, gap, 0.1, "arms")
            wind(arm, j("lowerarm"), j("hand"), ahead, 0.14, 1.0, gap * 0.6, 0.08, "arms")
            wind(arm, j("hand"), j("middle_01"), ahead, 0.15, 0.95, 0, 0.07, "hands")
        if "thighs" in only:
            wind(leg, j("thigh"), j("calf"), ahead, 0.1, 0.9, gap, 0.15, "legs")
        if "shins" in only:
            wind(leg, j("calf"), j("foot"), ahead, *o.get("shins", [0.1, 0.97]), gap, 0.12, "legs")
        if "feet" in only:
            toes = j("ball") * [1, 0, 1] + [0, 0.02, 0]
            wind(leg, j("foot") * [1, 0.35, 1], toes, np.array([0, 1.0, 0]), 0.05, 0.9, 0.1, 0.1, "feet")
    neck = B["neck_01"]
    if "trunk" in only:
        frame = [p for _, n, p, _ in S if re.search("spine|pelvis|clavicle|thigh", n)]
        trunk = np.concatenate([P[arms < 0.35], *frame])
        hips = (B["thigh_l"] + B["thigh_r"]) / 2
        up = np.array([0, neck[1] - hips[1], 0])
        wind(trunk, hips, hips + up, ahead, -0.14, 0.3, 0, 0.3, "trunk", 0.02)
        wind(trunk, hips, hips + up, ahead, 0.3, 0.8, gap * 1.6, 0.3, "trunk", 0.03)
        chest = B["spine_04"] * [0, 1, 1] - [0, 0.01, 0.02]
        for k, e in enumerate((1, -1, 1)):
            way = Round(trunk, chest, np.array([0.62 * e, 1, 0.1 * (k - 1)]), ahead, -0.07, 0.07)
            turn(way, 0.02 * (k - 1), 0.012, wide * 1.1, 0.004 + 0.0012 * k, on="trunk")
    if "head" in only:
        skull = np.concatenate([p for kind, n, p, _ in S if kind in ("skull", "tooth")] + [P[fig.share(body, "head") > 0.5]])
        high = P[(P[:, 1] > neck[1] + 0.02) & (fig.share(body, "head") < 0.9)]
        wind(np.concatenate([high, skull]), neck, B["head"], ahead, 0.25, 0.8, 0, 0.1, "head")
        face = (B["eye.L"] + B["eye.R"]) / 2 - [0, 0, 0.075]
        # level ones over the brow, the crown and the mouth; then under the chin and over the top, beside the eyes
        for axis, h, w in (
            ((0.1, 1, 0.12), 0.046, 1),
            ((-0.14, 1, 0.3), 0.075, 0.9),
            ((0.16, 1, -0.1), -0.056, 0.55),
            ((1, 0.1, 0), 0.062, 0.8),
            ((1, -0.14, 0.2), -0.06, 0.8),
        ):
            level = axis[1] == 1
            way = Round(skull, face, np.array(axis, float), ahead if level else np.array([0, 1.0, 0]), -0.12, 0.12)
            turn(way, h, 0.004, wide * w, 0.003, on="head")
        # and the back of the head, below the brow, where there is no face to leave free
        for h in (0.008, -0.028):
            turn(Round(skull, face, np.array([0, 1, 0.1]), ahead, -0.12, 0.12), h, 0.004, wide, 0.002, (0.24 * TAU, 0.76 * TAU), "head")
    # their place on the sheet, straight strips each; their weights, those of what they lie on
    uv, flat, at = [], [], 0
    q = {k: [] for k in ("P", "N", "J", "W", "I")}
    lies = {k: np.flatnonzero(fig.share(body, k) > 0.3) for k in PARTS if k != "head"}
    trees = {k: cKDTree(P[v]) for k, v in lies.items() if len(v)}
    top = fig.names.index("head")
    for p, on in strips:
        n, m = p.shape[:2]
        along = np.r_[0, np.cumsum(np.linalg.norm(np.diff(p[:, 1], axis=0), axis=1))]
        over = np.r_[0, np.cumsum(np.linalg.norm(np.diff(p[n // 2], axis=0), axis=1))]
        flat.append(np.stack([np.repeat(along[:, None], m, 1), np.repeat(over[None], n, 0)], -1).reshape(-1, 2))
        a = np.arange(n * m).reshape(n, m)
        a, b, c, d = (x.ravel() for x in (a[:-1, :-1], a[1:, :-1], a[:-1, 1:], a[1:, 1:]))
        I = np.concatenate([np.stack([a, c, b], 1), np.stack([b, c, d], 1)])
        p = p.reshape(-1, 3)
        if on == "head":
            J, W = np.tile([top, 0, 0, 0], (len(p), 1)), np.tile([1.0, 0, 0, 0], (len(p), 1))
            k = p[:, 1] < B["head"][1] - 0.02
            J[k] = [fig.names.index("neck_01"), 0, 0, 0]
        else:
            _, i = trees[on].query(p)
            J, W = body["J"][lies[on][i]], body["W"][lies[on][i]]
        for k, v in zip(q, (p, normals(p, I), J, W, I + at)):
            q[k].append(v)
        at += len(p)
    uv, k = laid_out(flat, pad=4.0)
    q = {k: np.concatenate(v) for k, v in q.items()} | {"uv": np.concatenate(uv)}
    size = 2048
    at, tri, a, b = raster(q["uv"], q["I"], size)
    ww = np.stack([a, b, 1 - a - b], 1)
    mixed = lambda v: np.einsum("tk,tkc->tc", ww, v[q["I"][tri]])
    p, f = mixed(q["P"]), mixed(np.concatenate(flat))
    weave = 0.5 * np.sin(f[:, 0] * 2100) + 0.5 * np.sin(f[:, 1] * 2100)
    edge = ease(0.1, 0.0, np.abs(f[:, 1] / max(wide, 1e-3) - 0.5) * -1 + 0.5)
    dirt = ease(-0.1, 0.6, noise(p * 9, seed + 32) + 0.6 * noise(p * 31, seed + 33))
    each = r.normal(0, 0.06, len(strips))[np.searchsorted(np.cumsum([len(x) for x in flat]), q["I"][tri][:, 0], "right")]
    c = srgb(linear(o.get("color", "#b9ad97")))[None] * (1 + each[:, None]) * (1 + 0.05 * weave[:, None])
    c = c * (1 - dirt[:, None] * [0.14, 0.2, 0.3]) * (1 - 0.25 * edge[:, None])
    print("  ", len(strips), "strips", len(q["I"]), "triangles", round(k / 1000, 2), "texels a mm")
    fig.add("garment.strap.bandage", q, spread(size, at, c), 0.95)


def main(who, book, folder):
    man = json.loads(Path(book).read_text())["people"][who]
    o = man["remains"]
    seed = man.get("seed") or int(who)
    fig = Figure(Path(folder) / "pigment.glb")
    if "bones" in o:
        fig.drop(["eye", "teeth", "hair", *o.get("strip", [])])
        S = bones(fig, o["bones"], seed)
    for name, how in o.get("rags", {}).items():
        tatter(fig, name, how, seed)
    if "flesh" in o:
        body = flesh(fig, S, o["flesh"], seed)
        if "bandage" in o:
            bandage(fig, body, S, o["bandage"], seed)
    elif "bones" in o:
        fig.drop(["Character"])
    prune(fig.j)
    write(Path(folder) / "laid.glb", fig.j, bytes(fig.b))


if __name__ == "__main__":
    main(*sys.argv[1:])
