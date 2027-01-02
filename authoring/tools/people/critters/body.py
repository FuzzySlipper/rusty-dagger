"""A beast's sculpt bound to its joints. The sculpts come with each part held hard by the nearest bone, which tears them at the hips and
shoulders once they stride. Here the joints hold what is near them through the flesh, not across the gap between a leg and the belly, and
let go of it gradually."""

import re

import numpy as np
from scipy.ndimage import binary_fill_holes
from scipy.sparse import coo_matrix, diags
from scipy.sparse.csgraph import dijkstra
from scipy.spatial import cKDTree

from glb import open_glb, read

# how far each joint's hold reaches beside the others': a trunk is thicker than the legs that lie against it
GIRTH = {
    "pelvis|spine|chest": 1.0,
    "neck": 0.8,
    "head$": 0.8,
    "thigh": 0.62,
    "upperarm|scapula": 0.55,
    "shin|forearm": 0.4,
    "metacarpus|metatarsus|paw": 0.34,
    "tail": 0.3,
}


def sculpt(path):
    """points, triangles, the joints they hang from, {name: (place, parent's name)}, and how much of each point each of those holds"""
    j, b = open_glb(path)
    node = next(n for n in j["nodes"] if "skin" in n)
    p = j["meshes"][node["mesh"]]["primitives"][0]
    s = j["skins"][node["skin"]]
    up = {c: i for i, n in enumerate(j["nodes"]) for c in n.get("children", [])}
    at = np.linalg.inv(read(j, b, s["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1).astype(float))[:, :3, 3]
    joints = {j["nodes"][i]["name"]: (at[k], j["nodes"][up[i]]["name"] if up.get(i) in s["joints"] else None) for k, i in enumerate(s["joints"])}
    P, I = read(j, b, p["attributes"]["POSITION"]).astype(float), read(j, b, p["indices"]).astype(int).reshape(-1, 3)
    J, w = (read(j, b, p["attributes"][k]) for k in ("JOINTS_0", "WEIGHTS_0"))
    W = np.zeros((len(P), len(joints)))
    np.add.at(W, (np.arange(len(P))[:, None], J.astype(int)), w)
    _, first, same = np.unique(P.round(6), axis=0, return_index=True, return_inverse=True)
    return P[first], same.ravel()[I], joints, W[first]


def bones(joints):
    """the stretch of flesh each joint moves: to the joints that hang from it, or on as its own bone went"""
    out = {}
    for n, (p, up) in joints.items():
        ends = [q for q, u in joints.values() if u == n]
        if up is None or n == "head_tip":
            continue
        if not ends:
            ends = [p + 0.7 * (p - joints[up][0])] if "paw" not in n else [p + [0, -0.5 * p[1], 0.9 * p[1]]]
        out[n] = [(p, e) for e in ends]
    return out


def held(P, I, joints, girth={}, soft=0.035, fine=170, seed=1):
    """how much of each point each joint holds: names and a table"""
    size = np.ptp(P, axis=0).max()
    h = size / fine
    r = np.random.default_rng(seed)
    T = P[I]
    area = np.linalg.norm(np.cross(T[:, 1] - T[:, 0], T[:, 2] - T[:, 0]), axis=1)
    k = r.choice(len(I), int(area.sum() / 2 / h**2 * 30), p=area / area.sum())
    skin = np.einsum("tk,tkc->tc", r.dirichlet([1, 1, 1], len(k)), T[k])
    lo = P.min(0) - 2 * h
    full = np.zeros(np.ceil(np.ptp(P, axis=0) / h).astype(int) + 5, bool)
    full[tuple(((np.concatenate([skin, P]) - lo) / h).astype(int).T)] = True
    full = binary_fill_holes(full)
    cell = np.argwhere(full)
    number = np.full(full.shape, -1)
    number[full] = np.arange(len(cell))
    step = np.array([(a, b, c) for a in (-1, 0, 1) for b in (-1, 0, 1) for c in (-1, 0, 1) if (a, b, c) > (0, 0, 0)])
    a, b, d = [], [], []
    for s in step:
        to = number[tuple((cell + s).T)]
        on = to >= 0
        a.append(np.flatnonzero(on)), b.append(to[on]), d.append(np.full(on.sum(), h * np.linalg.norm(s)))
    a, b, d = (np.concatenate(x) for x in (a, b, d))
    near = coo_matrix((np.r_[d, d], (np.r_[a, b], np.r_[b, a])), (len(cell),) * 2).tocsr()
    C = lo + (cell + 0.5) * h
    tree = cKDTree(C)

    names, far = [], []
    table = GIRTH | girth
    for n, stretch in bones(joints).items():
        line = np.concatenate([p + (e - p) * np.linspace(0, 1, 24)[:, None] for p, e in stretch])
        off, i = tree.query(line)
        i = np.unique(i[off < 4 * h + off.min()])
        reach = next(v for k, v in table.items() if re.search(k, n))
        names.append(n)
        far.append(dijkstra(near, indices=i, min_only=True) / reach)
    far = np.stack(far, 1)
    far = np.where(np.isfinite(far), far, 1e3)
    W = np.exp(-(far - far.min(1, keepdims=True)) / (0.03 * size))
    W /= W.sum(1, keepdims=True)
    link = coo_matrix((np.ones(len(a) * 2), (np.r_[a, b], np.r_[b, a])), (len(cell),) * 2).tocsr()
    link = diags(1 / np.maximum(np.asarray(link.sum(1)).ravel(), 1)) @ link
    for _ in range(int((soft * size / h) ** 2 / 0.7)):
        W = link @ W
    d, i = tree.query(P, 8)
    w = 1 / (d + 0.3 * h) ** 2
    return names, np.einsum("vk,vkb->vb", w / w.sum(1, keepdims=True), W[i])


def four(W):
    """the four joints that hold most of each point, and how much"""
    J = np.argsort(-W, 1)[:, :4]
    w = np.take_along_axis(W, J, 1)
    return J, w / w.sum(1, keepdims=True)
