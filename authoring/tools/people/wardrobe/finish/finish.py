"""finish.py ID BOOK DIR: the figure the game draws. DIR/lit.glb -> eyelid joints made from its blink shapes, about 50K
triangles, one packed material beside the hair, one mesh, its idle and walk -> DIR/ID.glb, a mesh final for splat-finals.py."""

import copy
import json
import os
import sys
from pathlib import Path

import numpy as np
from scipy.spatial import cKDTree
from scipy.spatial.transform import Rotation as Ro

import retarget
from glb import append, bare, open_glb, prune, read, write
from pack import lean, pack

CLIPS = Path(os.environ["WARDROBE_CLIPS"])
# How many rounds of a clip make the one that ships, so its blinks do not come at every step.
TILE = {"walk": 4}
BLINKS = {"idle": (1.4, 3.7), "walk": (2.2,)}


def rest(j):
    """each node's place in the figure at rest"""
    par = {c: i for i, n in enumerate(j["nodes"]) for c in n.get("children", [])}
    W = {}

    def w(i):
        if i not in W:
            n = j["nodes"][i]
            L = np.eye(4)
            L[:3, :3] = Ro.from_quat(n.get("rotation", [0, 0, 0, 1])).as_matrix() * np.array(n.get("scale", [1, 1, 1]))
            L[:3, 3] = n.get("translation", [0, 0, 0])
            W[i] = (w(par[i]) if i in par else np.eye(4)) @ L
        return W[i]

    return [w(i) for i in range(len(j["nodes"]))]


def lids(j, b):
    """a joint a lid at each eye's middle, moved by what the blink shape turns; returns each side's (joint node, turn, rest)"""
    buf = bytearray(b)
    nid = {n.get("name"): i for i, n in enumerate(j["nodes"])}
    W = rest(j)
    sk = j["skins"][0]
    m = j["meshes"][j["nodes"][nid["Character"]]["mesh"]]
    p = m["primitives"][0]
    names = m["extras"]["targetNames"]
    P = read(j, b, p["attributes"]["POSITION"]).astype(float)
    J = read(j, b, p["attributes"]["JOINTS_0"]).astype(int)
    Wt = read(j, b, p["attributes"]["WEIGHTS_0"]).astype(float)
    Wt /= Wt.sum(1, keepdims=True)
    ibm = read(j, b, sk["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1).astype(float)
    h = nid["head"]
    M = W[h] @ ibm[sk["joints"].index(h)]
    out = {}
    for s in "LR":
        d = read(j, b, p["targets"][names.index("blink_" + s)]["POSITION"]).astype(float)
        c = (np.linalg.inv(M) @ W[nid["eye." + s]])[:3, 3]
        r = np.linalg.norm(d, axis=1)
        up = (d[:, 1] < 0) & (r > 0.5 * r.max())
        a = P[up] - c
        q = a + d[up]
        R, _ = Ro.align_vectors(q, a, weights=r[up])
        v = R.as_rotvec()
        full = np.percentile(
            [
                np.degrees(np.arccos(np.clip(np.dot(x, y) / np.linalg.norm(x) / np.linalg.norm(y), -1, 1)))
                for x, y in zip(a, q)
            ],
            95,
        )
        ax = v / np.linalg.norm(v)
        T = Ro.from_rotvec(ax * np.radians(full))
        t = T.apply(P - c) - (P - c)
        w = np.clip((d * t).sum(1) / np.maximum((t * t).sum(1), 1e-12), 0, 1) * (r > 1e-5)
        w[w < 0.03] = 0
        hit = w > 0
        res = np.linalg.norm(w[:, None] * t - d, axis=1)
        print(
            "  lid",
            s,
            "verts",
            int(hit.sum()),
            "turn",
            round(full, 1),
            "axis",
            ax.round(2),
            "blink moves mm",
            round(1000 * r.max(), 1),
            "residual mm",
            np.round(1000 * np.percentile(res[r > 0.2 * r.max()], [50, 95]), 2),
            "lower-lid mm",
            round(1000 * float(d[:, 1].max()), 1),
        )
        n = len(j["nodes"])
        G = M.copy()
        G[:3, 3] = (M @ np.r_[c, 1])[:3]
        L = np.linalg.inv(W[h]) @ G
        j["nodes"].append(
            {
                "name": "Eyelid_" + s,
                "translation": L[:3, 3].tolist(),
                "rotation": Ro.from_matrix(L[:3, :3]).as_quat().tolist(),
            }
        )
        j["nodes"][h].setdefault("children", []).append(n)
        sk["joints"].append(n)
        ibm = np.concatenate([ibm, (np.linalg.inv(G) @ M)[None]])
        k = np.argmin(Wt, 1)
        i = np.where(hit)[0]
        Wt[i, k[i]] = 0
        Wt[i] *= ((1 - w[i]) / Wt[i].sum(1))[:, None]
        J[i, k[i]] = len(sk["joints"]) - 1
        Wt[i, k[i]] = w[i]
        out[s] = (n, ax * np.radians(full), Ro.from_matrix(L[:3, :3]))
    p["attributes"]["JOINTS_0"] = append(j, buf, J.astype("<u2"), 5123, "VEC4")
    p["attributes"]["WEIGHTS_0"] = append(j, buf, Wt.astype("<f4"), 5126, "VEC4")
    sk["inverseBindMatrices"] = append(j, buf, ibm.transpose(0, 2, 1).reshape(-1, 16).astype("<f4"), 5126, "MAT4")
    return bytes(buf), out


def tuck(j, b):
    """draws the skin that cloth covers inward, most away from the cloth's edges, so a bent arm keeps inside its loose sleeve"""
    G = []
    for n in j["nodes"]:
        if (
            "mesh" in n
            and n["name"].startswith("garment.")
            and not any(k in n["name"] for k in ("boots", "belt", "strap", "hose"))
        ):
            p = j["meshes"][n["mesh"]]["primitives"][0]
            q = read(j, b, p["attributes"]["POSITION"]).astype(float)
            t = read(j, b, p["indices"]).astype(int).reshape(-1, 3)
            G += [q, q[t].mean(1)]
    p = j["meshes"][next(n for n in j["nodes"] if n.get("name") == "Character")["mesh"]]["primitives"][0]
    P = read(j, b, p["attributes"]["POSITION"]).astype(float)
    N = read(j, b, p["attributes"]["NORMAL"]).astype(float)
    g = cKDTree(np.concatenate(G))
    cov = np.zeros(len(P), bool)
    for r in np.arange(0, 0.10, 0.008):
        d, _ = g.query(P + N * r, workers=4)
        cov |= d < 0.009
    bare = cKDTree(P[~cov])
    d, _ = bare.query(P, workers=4)
    k = np.where(cov, 0.034 * np.clip(d / 0.045, 0, 1), 0)
    names = [j["nodes"][i]["name"] for i in j["skins"][0]["joints"]]
    J = read(j, b, p["attributes"]["JOINTS_0"]).astype(int)
    W = read(j, b, p["attributes"]["WEIGHTS_0"]).astype(float)
    arm = np.isin(
        J,
        [
            i
            for i, x in enumerate(names)
            if any(
                q in x
                for q in (
                    "upperarm",
                    "lowerarm",
                    "h_bicep",
                    "h_elbow",
                    "h_delt",
                    "h_armtop",
                    "h_forearm",
                    "clavicle",
                    "h_armpit",
                    "h_scap",
                )
            )
        ],
    )
    k *= np.clip((W * arm).sum(1) / W.sum(1) * 1.5, 0, 1)
    buf = bytearray(b)
    p["attributes"]["POSITION"] = append(j, buf, (P - N * k[:, None]).astype("<f4"), 5126, "VEC3", with_bounds=True)
    print("   tucked", int((k > 0.002).sum()), "of", len(P))
    return bytes(buf)


def anims(src, b, j, buf, L, stand):
    """the idle, carried over from the classic villagers' own, and the walk, four rounds long, each with its blinks"""
    j["animations"] = []
    end = {a["name"]: max(read(src, b, s["input"]).max() for s in a["samplers"]) for a in src["animations"]}
    for a in src["animations"]:
        if a["name"] not in ("Standing-Idle", "Walk"):
            continue
        A = {"name": {"Standing-Idle": "idle", "Walk": "walk"}[a["name"]], "channels": [], "samplers": []}
        memo = {}

        def put(x, t, **k):
            key = x.tobytes() + t.encode()
            if key not in memo:
                memo[key] = append(j, buf, x.astype("<f4"), 5126, t, **k)
            return memo[key]

        def add(node, path, t, v, interp="LINEAR"):
            A["samplers"].append(
                {
                    "input": put(np.asarray(t).reshape(-1, 1), "SCALAR", with_bounds=True),
                    "output": put(v, "VEC4" if path == "rotation" else "VEC3"),
                    "interpolation": interp,
                }
            )
            A["channels"].append({"sampler": len(A["samplers"]) - 1, "target": {"node": node, "path": path}})

        carried = a["name"] == "Standing-Idle"
        if carried:
            T_, out = retarget.carry(
                src, b, CLIPS / f"{stand['clip']}.glb", stand.get("open", 0), stand.get("close", 0)
            )
            end[a["name"]] = float(T_[-1])
            for node, cs in out.items():
                for path, v in cs:
                    add(node, path, T_, v)
        for c in [] if carried else a["channels"]:
            s = a["samplers"][c["sampler"]]
            t = read(src, b, s["input"]).ravel()
            v = read(src, b, s["output"])
            if c["target"]["path"] == "weights":
                continue
            if TILE.get(A["name"], 1) > 1:
                n = TILE[A["name"]]
                T = float(end[a["name"]])
                o = len(t)
                assert abs(t[-1] - T) < 1e-4 or o < 3, (t[-1], T)
                t = np.concatenate([t if q == 0 else t[1:] + q * T for q in range(n)]) if o > 2 else t
                v = np.concatenate([v if q == 0 else v[1:] for q in range(n)]) if o > 2 else v
            add(c["target"]["node"], c["target"]["path"], t, v, s.get("interpolation", "LINEAR"))
        n = TILE.get(A["name"], 1)
        L_ = end[a["name"]] * n
        keys = [(0, 0)]
        for x in [x for x in BLINKS[A["name"]] if x + 0.2 < L_]:
            keys += [(x - 0.1, 0), (x, 1), (x + 0.04, 1), (x + 0.18, 0)]
        keys.append((L_, 0))
        t = np.array([q for q, _ in keys], "f4")
        x = np.array([float(q) for _, q in keys])
        assert (np.diff(t) > 0).all(), t
        for node, turn, q0 in L.values():
            add(node, "rotation", t, (q0 * Ro.from_rotvec(x[:, None] * turn)).as_quat())
        print("   ", A["name"], "seconds", round(float(L_), 2), "blinks at", BLINKS[A["name"]])
        j["animations"].append(A)


def onemesh(j):
    """every primitive under the body's node, the body's own first"""
    nm = [n for n in j["nodes"] if "mesh" in n]
    host = next(n for n in nm if n["name"] == "Character")
    ps = []
    for n in nm:
        if n is host:
            continue
        ps += j["meshes"][n["mesh"]]["primitives"]
    for n in nm:
        if n is not host:
            n.pop("mesh")
            n.pop("skin", None)
    j["meshes"][host["mesh"]]["primitives"] += ps
    prune(j)


def tidy(j):
    """a plain root over the skeleton and the mesh, so a clip pack keeps a scene; nodes nothing uses go"""
    N = j["nodes"]
    r = j["scenes"][j.get("scene", 0)]["nodes"]
    assert len(r) == 1 and "mesh" in N[r[0]], r
    r = r[0]
    N.append({"name": "Character", "mesh": N[r].pop("mesh"), "skin": N[r].pop("skin")})
    N[r]["name"] = "Parahuman"
    N[r].setdefault("children", []).append(len(N) - 1)
    use = (
        set(j["skins"][0]["joints"])
        | {len(N) - 1}
        | {c["target"]["node"] for a in j.get("animations", []) for c in a["channels"]}
    )

    def keep(i):
        k = [c for c in N[i].get("children", []) if keep(c)]
        N[i].pop("children", None)
        k and N[i].__setitem__("children", k)
        return bool(k) or i in use

    keep(r)
    live = set()
    st = [r]
    while st:
        i = st.pop()
        live.add(i)
        st += N[i].get("children", [])
    m = {o: n for n, o in enumerate(sorted(live))}
    print("   nodes", len(N), "->", len(m), "dropped", [N[i].get("name") for i in range(len(N)) if i not in live][:30])
    j["nodes"] = [N[o] for o in sorted(live)]
    for n in j["nodes"]:
        if "children" in n:
            n["children"] = [m[c] for c in n["children"]]
    s = j["skins"][0]
    s["joints"] = [m[x] for x in s["joints"]]
    if "skeleton" in s:
        s["skeleton"] = m[s["skeleton"]]
    for a in j.get("animations", []):
        for c in a["channels"]:
            c["target"]["node"] = m[c["target"]["node"]]
    j["scenes"] = [{"nodes": [m[r]]}]
    j["scene"] = 0


def main(who, book, folder):
    man = json.loads(Path(book).read_text())["people"][who]
    folder = Path(folder)
    src, blob = open_glb(folder / "lit.glb")
    # the blink shapes are read off the figure before they are dropped
    shaped = copy.deepcopy(src)
    moved, eyelids = lids(shaped, blob)
    moved = tuck(shaped, moved)
    figure = bare(shaped)
    figure, moved = lean(figure, moved)
    figure, moved = pack(figure, moved)
    onemesh(figure)
    buf = bytearray(moved)
    anims(src, blob, figure, buf, eyelids, man["stand"])
    tidy(figure)
    write(folder / f"{who}.glb", figure, bytes(buf))


if __name__ == "__main__":
    main(*sys.argv[1:])
