"""A person from the waist up who is a horse from there down: the game's own riding horse (authoring/tools/mounts/horse.py), as the
Studio keeps it with its joints and gaits. Its neck comes off, the person grows out of its withers, both in one skin, and their clips
play on its back while its own gaits carry it. It needs a `fight`, whose clips those are."""

import json
import re
import zlib

import numpy as np
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components
from scipy.spatial import cKDTree
from scipy.spatial.transform import Rotation as Ro

import beast
import fur
import living
import muzzle
import retarget
from glb import STUDIO, append, read
from light import ease, noise, normals, srgb, unit
from remains import linear

HORSE = STUDIO / "packages/paracritter-data/packs/horse-harness.aspack"
# its nose points at -z there
ROUND = np.array([-1.0, 1, -1])
# what comes off it
HEAD = re.compile("neck|head")
NAME = "steed_{}"
GAIT = {"walk": "Walk", "run": "Gallop"}
FORE, HIND = ("lf", "rf"), ("lh", "rh")


class Horse:
    """the horse as it stands, its nose ahead, and its gaits"""

    def __init__(s):
        raw = HORSE.read_bytes()
        n = int.from_bytes(raw[8:12], "little")
        head = json.loads(raw[16 : 16 + n])
        body = zlib.decompress(raw[16 + n :])
        s.meta, at = head["meta"], head["chunks"]
        get = lambda k, t: np.frombuffer(body, t, at[k]["length"] // np.dtype(t).itemsize, at[k]["offset"])
        s.bones = [b["name"] for b in s.meta["bones"]]
        s.parent = [b["parent"] for b in s.meta["bones"]]
        M = np.array([b["world"] for b in s.meta["bones"]], float).reshape(-1, 4, 4)
        s.at, s.R0 = M[:, 3, :3] * ROUND, Ro.from_matrix(M[:, :3, :3].transpose(0, 2, 1))
        P, I = get("basePositions", "<f4").reshape(-1, 3).astype(float) * ROUND, get("skinTri", "<u2").astype(int).reshape(-1, 3)
        # its points are doubled along the seams of its picture, and its harness is no part of it
        _, first, own = np.unique(P.round(5), axis=0, return_index=True, return_inverse=True)
        I = own.ravel()[I]
        piece = connected_components(coo_matrix((np.ones(len(I) * 2), (I[:, [0, 0]].ravel(), I[:, 1:].ravel())), (len(first),) * 2), False)[1]
        s.P = P[first]
        s.N = normals(s.P, I)
        W = np.zeros((len(first), len(s.bones)))
        np.add.at(W, (np.arange(len(first))[:, None], get("skinIdx4", "<u2").reshape(-1, 4)[first]), get("skinW4", "<f4").reshape(-1, 4)[first])
        I = I[piece[I[:, 0]] == np.bincount(piece).argmax()]
        s.N = s.N / np.maximum(np.linalg.norm(s.N, axis=1, keepdims=True), 1e-9)
        # many more places all over it, rounded out between its corners
        k = 6
        u = np.array([(a, b, k - 1 - a - b) for a in range(k) for b in range(k - a)]) + 1 / 3
        u /= u.sum(1, keepdims=True)
        v, n = s.P[I], s.N[I]
        p = np.einsum("kc,tcx->tkx", u, v)
        out = np.einsum("tkcx,tcx->tkc", p[:, :, None] - v[:, None], n)
        p -= 0.75 * np.einsum("kc,tkc,tcx->tkx", u, out, n)
        s.P, s.N = p.reshape(-1, 3), unit(np.einsum("kc,tcx->tkx", u, n).reshape(-1, 3))
        s.W = np.einsum("kc,tcb->tkb", u, W[I]).reshape(-1, len(s.bones))
        s.times, s.values = get("clipTimes", "<f4").astype(float), get("clipValues", "<f4").astype(float)

    def gait(s, name, T):
        """how each joint is turned from where it stands at the times T of a gait that goes round and round, and how far its hips are
        moved"""
        clip = next(c for c in s.meta["clips"] if c["name"] == name)
        t = T % clip["duration"]
        own = {}
        for k in clip["tracks"]:
            at = s.times[k["timeOffset"] :][: k["timeCount"]]
            v = s.values[k["valueOffset"] :][: k["valueCount"]].reshape(k["timeCount"], -1)
            if k["kind"] == "quaternion":
                v = v * np.where(np.cumprod(np.r_[1, np.sign((v[1:] * v[:-1]).sum(1))]) < 0, -1, 1)[:, None]
            own[k["name"]] = np.stack([np.interp(t, at, c) for c in v.T], 1)
        D, P = [], []
        for i, (b, p) in enumerate(zip(s.bones, s.parent)):
            R, x = Ro.from_quat(own[b + ".quaternion"]), own[b + ".position"]
            P.append(x if p < 0 else P[p] + D[p].apply(x))
            D.append(R if p < 0 else D[p] * R)
        turned = lambda r: Ro.from_rotvec(r.as_rotvec() * ROUND)
        hips = s.bones.index("hips")
        return {b: turned(D[i] * s.R0[i].inv()) for i, b in enumerate(s.bones)}, (P[hips] - P[0]) * ROUND - (s.at[hips] - s.at[0])


def lifted(fig, by):
    """the whole figure moved, and the joints from its pelvis up and down; what it hangs from stays on the ground"""
    j = fig.j
    for n in [n["name"] for n in j["nodes"] if "mesh" in n]:
        q = fig.part(n)
        fig.move(n, q["P"] + by, q["N"])
    sk = j["skins"][0]
    bind = read(j, bytes(fig.b), sk["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1).astype(float)
    moves = np.array([n != "Root" for n in fig.names])
    bind[moves, :3, 3] -= np.einsum("vij,j->vi", bind[moves, :3, :3], by)
    sk["inverseBindMatrices"] = append(j, fig.b, bind.transpose(0, 2, 1).reshape(-1, 16).astype("<f4"), 5126, "MAT4")
    n, R, _, par = retarget.world(j, bytes(fig.b))
    hip = n["pelvis"]
    j["nodes"][hip]["translation"] = (np.array(j["nodes"][hip]["translation"]) + R[par[hip]][0].inv().apply(by)).tolist()
    for n in np.array(fig.names)[moves]:
        fig.at.at[n] = fig.at.at[n] + by


def seated(j, b):
    """hangs the person from the horse's spine: the dead fall as a ragdoll, which holds together only what hangs together"""
    n, R, P, par = retarget.world(j, bytes(b))
    hip, spine = n["pelvis"], n["steed_spine"]
    was = par[hip]
    j["nodes"][was]["children"].remove(hip)
    j["nodes"][spine].setdefault("children", []).append(hip)
    back = R[spine][0].inv()
    way = {
        "rotation": lambda q: (back * R[was][0] * Ro.from_quat(q)).as_quat(),
        "translation": lambda v: back.apply(R[was][0].apply(v) + P[was][0] - P[spine][0]),
    }
    j["nodes"][hip] |= {path: turn(j["nodes"][hip][path]).tolist() for path, turn in way.items()}
    for a in j["animations"]:
        for c in (c for c in a["channels"] if c["target"]["node"] == hip):
            s, path = a["samplers"][c["sampler"]], c["target"]["path"]
            moved = way[path](read(j, bytes(b), s["output"]).astype(float))
            s["output"] = append(j, b, moved.astype("<f4"), 5126, "VEC4" if path == "rotation" else "VEC3")


def mounted(fig, o, seed):
    """the horse below the person, `back` from where they stand, who is lifted as `high` and as far `ahead`, both of one skin in its `coat`"""
    horse = Horse()
    back, by = np.array([0, 0, -o["back"]]), np.array([0, o["high"], o["ahead"]])
    hips = fig.part("garment.shorts")["P"] + by
    fig.drop([n["name"] for n in fig.j["nodes"] if "mesh" in n and re.match("garment(?!.belt.strap)", n["name"])])
    lifted(fig, by)
    at = dict(zip(horse.bones, horse.at + back))
    bones = [b for b in horse.bones if b != "root" and not HEAD.search(b)]
    for b in bones:
        up = horse.bones[horse.parent[horse.bones.index(b)]]
        beast.joint(fig, NAME.format(b), "Root" if up == "root" else NAME.format(up), at[b])
    seated(fig.j, fig.b)

    # the person's skin ends at the waist, under the belt, where there is none of it
    body = fig.part("Character")
    P = body["P"]
    used = np.zeros(len(P), bool)
    used[body["I"]] = True
    waist = P[~used & (np.abs(P[:, 0]) < 0.2) & (P[:, 1] < fig.part("garment.belt.strap")["P"][:, 1].max()), 1].max() - 0.004
    gone = (np.abs(P[:, 0]) < 0.27) & (P[:, 1] < waist - 0.006)
    fig.only("Character", body["I"][~gone[body["I"]].all(1)])
    rim = used & (np.abs(P[:, 0]) < 0.24) & (np.abs(P[:, 1] - waist) < 0.05)
    ring = P[rim & (P[:, 1] < waist + 0.02)]
    half = np.array([np.abs(ring[:, 0]).max(), np.ptp(ring[:, 2]) / 2])
    mid = (ring[:, 2].min() + ring[:, 2].max()) / 2
    skin = cKDTree(P[rim])
    # and goes on as what they wore there did
    hips = hips[(hips[:, 1] > waist - 0.10) & (hips[:, 1] < waist)]
    R, RN = np.concatenate([P[rim], hips]), np.concatenate([body["N"][rim], unit((hips - [0, 0, mid]) * [1, 0, 1])])
    round_ = cKDTree(R)

    neck = horse.W[:, [i for i, b in enumerate(horse.bones) if HEAD.search(b)]].sum(1)
    Q, N = horse.P + back, horse.N
    below = cKDTree(Q)
    # the neck comes off along a slope from the withers down to the breast
    withers, breast = (np.array([0, *v]) + back for v in ([1.42, 0.24], [1.12, 0.64]))
    off = unit(np.cross(breast - withers, [1.0, 0, 0]))
    off = off if off[1] > 0 else -off

    def about(tree, P, N, p, reach):
        d, i = tree.query(p, 12, workers=4)
        w = np.exp(-(d**2 - d[:, :1] ** 2) / reach**2)
        return (w * np.einsum("vkc,vkc->vk", p[:, None] - P[i], N[i])).sum(1) / w.sum(1), d[:, 0]

    def trunk(p):
        # the waist goes on down into the horse, and broadens into its breast
        down = ease(0, 0.40, waist - p[:, 1])
        a, b = half[0] * (1 + 0.55 * down), half[1] * (1 + 0.10 * down)
        d = (np.hypot(p[:, 0] / a, (p[:, 2] - mid + 0.10 * down) / b) - 1) * np.minimum(a, b)
        near, far = about(round_, R, RN, p, 0.012)
        d = beast.mix(near, d, ease(0.02, 0.08, far))
        return -muzzle.join(-d, p[:, 1] - waist + 0.44, 0.08)

    def steed(p):
        d, _ = about(below, Q, N, p, 0.014)
        # its mane lies over its right shoulder, so that one is made as the left is
        k = ease(0.92, 1.04, p[:, 1]) * ease(-0.30, -0.12, p[:, 2]) * (p[:, 0] < 0)
        m = np.flatnonzero(k > 0)
        if len(m):
            d[m] = beast.mix(d[m], about(below, Q, N, p[m] * [-1, 1, 1], 0.014)[0], k[m])
        return muzzle.less(d, -((p - withers) @ off), 0.12)

    form = lambda p: muzzle.join(steed(p), trunk(p), 0.18)
    lo, hi = Q[neck < 0.3].min(0) - 0.04, Q[neck < 0.3].max(0) + 0.04
    V, I = muzzle.skinned(form, lo, np.array([hi[0], waist, hi[2]]), 0.0125)
    piece = connected_components(coo_matrix((np.ones(len(I) * 2), (I[:, [0, 0]].ravel(), I[:, 1:].ravel())), (len(V),) * 2), False)[1]
    I = I[piece[I[:, 0]] == np.bincount(piece).argmax()]

    # the person's own joints hold what is theirs
    mine = ease(0.05, -0.05, trunk(V) - steed(V))[:, None]
    legs = horse.W.copy()
    legs[:, horse.bones.index("spine")] += neck
    d, i = below.query(V, 6, workers=4)
    w = 1 / (d**2 + 0.01**2)
    w = np.einsum("vk,vkb->vb", w / w.sum(1, keepdims=True), legs[i])
    # the pack's horse has its belly held by its forelegs as far back as its hind ones, and it would swing with them
    fore = [i for i, b in enumerate(horse.bones) if b[:2] in FORE]
    loose = w[:, fore] * ease(-0.27, -0.42, V[:, 2] - at["lf_2"][2])[:, None]
    w[:, fore] -= loose
    w[:, horse.bones.index("spine")] += loose.sum(1)
    W = np.zeros((len(V), len(fig.names)))
    for b in bones:
        W[:, fig.names.index(NAME.format(b))] = w[:, horse.bones.index(b)]
    # where the flank meets a leg its neighbours hold on to different bones, and would tear apart
    near_ = coo_matrix((np.ones(len(I) * 6), (I[:, [0, 1, 1, 2, 2, 0]].ravel(), I[:, [1, 0, 2, 1, 0, 2]].ravel())), (len(V),) * 2).tocsr()
    near_ = near_.multiply(1 / np.maximum(near_.sum(1), 1)).tocsr()
    for _ in range(30):
        W = 0.5 * W + 0.5 * (near_ @ W)
    d, i = cKDTree(P[rim]).query(V, 8, workers=4)
    upper = np.zeros_like(W)
    k = np.flatnonzero(rim)[i]
    np.add.at(upper, (np.arange(len(V))[:, None, None], body["J"][k]), body["W"][k] / 8)
    low = ease(0.02, 0.16, waist - V[:, 1])[:, None]
    upper = upper * (1 - low)
    upper[:, fig.names.index("pelvis")] += low[:, 0]
    W = (1 - mine) * W / np.maximum(W.sum(1, keepdims=True), 1e-6) + mine * upper
    J = np.argsort(-W, 1)[:, :4]
    W = np.take_along_axis(W, J, 1)
    q = beast.sheet(dict(P=V, N=normals(V, I), I=I, J=J, W=W / W.sum(1, keepdims=True)), 2048)
    q["N"] = np.where(np.isfinite(q["N"]) & (np.linalg.norm(q["N"], axis=1, keepdims=True) > 0.5), q["N"], beast.UP)

    # the skin goes on down over the belly and is lost in the coat
    picture = fig.picture("Character")
    near = np.flatnonzero(rim)
    tone = picture[tuple((np.clip(body["uv"][near][:, ::-1], 0, 1) * (np.array(picture.shape[:2]) - 1)).astype(int).T)]
    hoof, horn = (srgb(linear(c)) for c in (o["hoof"], "#9a8a74"))

    def over(p, n, c):
        own = tone[skin.query(p, 24, workers=4)[1]].mean(1) * (1 + 0.10 * noise(p * 40, seed + 5))[:, None]
        rag = 0.035 * noise(p * 16, seed + 6) + 0.02 * noise(p * 60, seed + 7)
        ahead = ease(-0.02, 0.10, p[:, 2] - mid)
        edge = 0.07 + 0.11 * ahead
        k = ease(edge + 0.05, edge - 0.05, waist - p[:, 1] + rag)[:, None]
        k = k * (np.hypot(p[:, 0], p[:, 2] - mid) < 0.34)[:, None]
        c = c * (1 - k) + own * k
        foot = ease(0.088, 0.078, p[:, 1] + 0.006 * noise(p * 50, seed + 8))[:, None]
        ringed = hoof + (horn - hoof) * ease(0.05, 0.085, p[:, 1])[:, None] * 0.6 * (0.7 + 0.3 * np.sin(p[:, 1] * 700))[:, None]
        return c * (1 - foot) + ringed * (1 + 0.15 * noise(p * [90, 12, 90], seed + 9))[:, None] * foot

    coat = living.patches(fig.j, fig.names, fig.at.at, o["coat"], seed)
    way = coat.flow(q)
    fig.add("garment.bone.horse", q, beast.painted(q, way, coat, seed, 2048, over), 0.8)
    look = coat.look(q["P"], q["N"], coat.share(q))
    beast.haired(fig, [(q, way, look)], seed + 70)


def ridden(j, b, name, T, out):
    """a clip of the person's, which `out` gives for each node as retarget.carry does, set on the horse's back, with what the horse does
    meanwhile: it paces or gallops, stands, rears for the second blow and falls on its side in death"""
    horse = Horse()
    n, R0, P0, par = retarget.world(j, b)
    at = {x[len("steed_") :]: P0[i][0] for x, i in n.items() if x and x.startswith("steed_")}
    gait = GAIT.get(name, "Stand")
    once = next(c["duration"] for c in horse.meta["clips"] if c["name"] == gait)
    end = T[-1]
    # as many whole rounds as come nearest to the clip's length
    D, move = horse.gait(gait, T * (max(round(end / once), 1) * once / end) * 0.99999)
    u = T / end
    turn = lambda way, a: Ro.from_rotvec(np.asarray(a)[:, None] * np.radians(way))
    share = np.ones(len(T))
    up = {b: horse.bones[horse.parent[horse.bones.index(b)]] for b in at}

    def bend(b, by):
        """turns a joint and all that hangs from it"""
        for c in at:
            a = c
            while a in up and a != b:
                a = up[a]
            if a == b:
                D[c] = by * D[c]

    if name == "attack-sword-2":
        rise = ease(0.0, 0.34, u) * ease(0.74, 0.52, u)
        bend("hips", turn([-1, 0, 0], 27 * rise))
        for leg in HIND:
            bend(leg + "_1", turn([1, 0, 0], 27 * rise))
        for leg, k in zip(FORE, (1, 0.72)):
            bend(leg + "_1", turn([-1, 0, 0], 42 * k * rise))
            bend(leg + "_2", turn([1, 0, 0], 88 * k * rise))
            bend(leg + "_3", turn([1, 0, 0], 34 * k * rise))
        share = 1 - 0.55 * rise
    elif name.startswith("attack"):
        lunge = ease(0.1, 0.45, u) * ease(0.95, 0.55, u)
        bend("spine", turn([1, 0, 0], 4 * lunge))
    elif name == "hurt":
        flinch = ease(0, 0.25, u) * ease(1, 0.4, u)
        bend("hips", turn([-1, 0, 0], 4 * flinch))
        bend("lf_1", turn([-1, 0, 0], 18 * flinch))
        bend("lf_2", turn([1, 0, 0], 40 * flinch))
    if name == "death":
        kneel, down = ease(0.0, 0.22, u), ease(0.16, 0.50, u) ** 1.5
        bend("hips", turn([1, 0, 0], 11 * kneel * (1 - down)))
        for k, leg in enumerate(FORE):
            bend(leg + "_1", turn([-1, 0, 0], (38 - 14 * k) * kneel))
            bend(leg + "_2", turn([1, 0, 0], (86 - 22 * k) * kneel))
            bend(leg + "_3", turn([1, 0, 0], (30 - 10 * k) * kneel))
        for k, leg in enumerate(HIND):
            bend(leg + "_1", turn([-1, 0, 0], (16 + 12 * k) * down))
            bend(leg + "_3", turn([1, 0, 0], (24 + 14 * k) * down))
        bend("hips", turn([0, 0, 1], 84 * down))
        # the legs on top come down to the ground
        for leg in ("lf", "lh"):
            bend(leg + "_1", turn([0, 0, -1], 14 * down))

    place = {"hips": at["hips"] + move}
    for b in sorted(at, key=lambda b: horse.bones.index(b)):
        if b != "hips":
            place[b] = place[up[b]] + D[up[b]].apply(at[b] - at[up[b]])
    if name in ("attack-sword-2", "death"):
        # its feet, and in its fall its flanks, stay on the ground
        girth = [(b, x) for b in ("hips", "spine") for x in np.array([[0.33, 0, 0], [-0.33, 0, 0], [0.28, -0.3, 0], [-0.28, -0.3, 0]])]
        feet = [(f + "_4", np.array([0, -at[f + "_4"][1], 0.0])) for f in (HIND if name[0] == "a" else HIND + FORE)]
        touch = np.stack([place[b] + D[b].apply(x) for b, x in feet + (girth if name == "death" else [])])
        fix = np.zeros((len(T), 3))
        fix[:, 1] = -touch[..., 1].min(0)
        if name[0] == "a":
            fix[:, 2] = -(touch[..., 2].mean(0) - touch[:, 0, 2].mean())
        for b in place:
            place[b] = place[b] + fix

    def local(node, turned, where=None):
        """a joint's own turn and place in its clip, from those it has in the world"""
        p = par[node]
        x = next((k for k in at if n["steed_" + k] == p), None)
        above, origin = (D[x] * R0[p][0], place[x]) if x else (R0[p][0], P0[p][0])
        out[node] = [("rotation", (above.inv() * turned * R0[node][0]).as_quat())]
        if where is not None:
            out[node].append(("translation", above.inv().apply(where - origin)))

    for b in at:
        local(n["steed_" + b], D[b], place["hips"] if b == "hips" else None)
    hip = n["pelvis"]
    lean = R0[par[hip]][0] * Ro.from_quat(out[hip][0][1]) * R0[hip][0].inv()
    lean = Ro.from_rotvec(lean.as_rotvec() * (0.0 if name == "death" else 0.35))
    follow = Ro.from_rotvec(D["spine"].as_rotvec() * share[:, None])
    seat = place["spine"] + D["spine"].apply(P0[hip][0] - at["spine"])
    local(hip, follow * lean, seat)
