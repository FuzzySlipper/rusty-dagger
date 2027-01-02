"""finish.py ID BOOK DIR: the figure the game draws. DIR/lit.glb -> eyelid joints made from its blink shapes, about 50K
triangles, one packed material beside the hair, one mesh, its idle and walk -> DIR/ID.glb, a mesh final for splat-finals.py."""

import copy
import io
import json
import os
import sys
from pathlib import Path

import numpy as np
from PIL import Image
from scipy.spatial import cKDTree
from scipy.spatial.transform import Rotation as Ro

import arms
import living
import retarget
import steed
from glb import append, bare, built, grown, open_glb, prune, read, write
from pack import MOST, TORN, lean, pack

CLIPS = Path(os.environ["WARDROBE_CLIPS"])
# What a fighter plays of the clips in the file their recipe names, by the game's own names.
FIGHT = {"idle": "Standing-Idle", "walk": "Walk", "run": "Meshy-Run"} | {
    k: k
    for k in ("combat-idle", "hurt", "death", "attack-sword", "attack-sword-2", "attack-melee", "attack-cast", "attack-bow")
}
# The clips in which a staff is carried upright. Its bearer faces a fight standing, not in a swordsman's crouch.
CARRIED = ("idle", "combat-idle", "mage-idle", "walk", "run")
STAFF = FIGHT | dict.fromkeys(("combat-idle", "mage-idle"), FIGHT["idle"]) | {"attack-melee-2": "attack-melee-2"}
# The clips in a file of their own: a staff's second strike, which none of the bodies the others were made on has.
APART = {"attack-melee-2": "staff-strike"}
# What a flyer plays instead: it rests and moves beating its wings, and has a perch to come down to.
FLYER = {"idle": "walk"} | {k: k for k in ("walk", "attack-melee", "hurt", "perch", "take-off", "land")}
# What one on all but all fours plays, every clip made on a hunched body: it has no run, and falls as it is thrown.
PROWLER = {k: k for k in ("idle", "walk", "attack-melee", "hurt")}
# How many rounds of a clip make the one that ships, so its blinks do not come at every step.
TILE = {"walk": 4}
BLINKS = {"idle": (1.4, 3.7), "walk": (2.2,), "combat-idle": (1.9, 4.4), "mage-idle": (2.3, 5.1)}


def blinks(name, end):
    """when the lids of a clip `end` seconds long move and how far shut they are, with the blinks that are over before it is"""
    keys = [(0, 0)]
    for x in BLINKS.get(name, ()):
        if x + 0.2 < end:
            keys += [(x - 0.1, 0), (x, 1), (x + 0.04, 1), (x + 0.18, 0)]
    return keys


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
        keys = [*blinks(A["name"], L_), (L_, 0)]
        t = np.array([q for q, _ in keys], "f4")
        x = np.array([float(q) for _, q in keys])
        assert (np.diff(t) > 0).all(), t
        for node, turn, q0 in L.values():
            add(node, "rotation", t, (q0 * Ro.from_rotvec(x[:, None] * turn)).as_quat())
        print("   ", A["name"], "seconds", round(float(L_), 2), "blinks at", BLINKS[A["name"]])
        j["animations"].append(A)


def fight(src, b, j, buf, L, man):
    """a fighter's clips, carried from the body they were made on"""
    j["animations"] = []
    f = man["fight"]
    for name, made in (STAFF if "hold" in f else FLYER if f.get("fly") else PROWLER if f.get("prowl") else FIGHT).items():
        file, made = f.get("strikes", {}).get(name, (APART.get(name, "fight-" + f["clips"]), made))
        T, out = retarget.carry(
            src,
            b,
            CLIPS / f"{file}.glb",
            f.get("open", 0),
            name=made,
            hold=f.get("hold") if name in CARRIED else None,
            claws=f.get("claws", False),
            hunched=f.get("fly", False) or f.get("prowl", False),
            stoop=f.get("stoop", 0),
        )
        if "steed" in man.get("beast", {}):
            steed.ridden(src, b, name, T, out)
        A = {"name": name, "channels": [], "samplers": []}

        def add(node, path, t, v):
            t = append(j, buf, np.asarray(t, "<f4").reshape(-1, 1), 5126, "SCALAR", with_bounds=True)
            v = append(j, buf, v.astype("<f4"), 5126, "VEC4" if path == "rotation" else "VEC3")
            A["samplers"].append({"input": t, "output": v, "interpolation": "LINEAR"})
            A["channels"].append({"sampler": len(A["samplers"]) - 1, "target": {"node": node, "path": path}})

        for node, cs in out.items():
            for path, v in cs:
                add(node, path, T, v)
        end = float(T[-1])
        keys = blinks(name, end)
        keys += [(end * 0.5, 0), (end * 0.8, 1), (end, 1)] if name == "death" else [(end, 0)]
        for node, turn, q0 in L.values():
            add(node, "rotation", [t for t, _ in keys], (q0 * Ro.from_rotvec(np.array([[float(x)] for _, x in keys]) * turn)).as_quat())
        if man.get("beast", {}).get("arm", {}).get("kind") == "flail":
            arms.swung(j, buf, A, name in CARRIED)
        j["animations"].append(A)


def armed(j, b, fight):
    """puts the weapon of the body a fighter's clips were made on into this one's right hand, as that one holds it, or the weapon
    of another such body, `arm`, its colours darkened by `tint`"""
    wj, wb = open_glb(CLIPS / f"fight-{fight.get('arm', fight['clips'])}.glb")
    size = fight["weapon"]
    buf = bytearray(b)
    n, _, P0, _ = retarget.world(j, b)
    sn, _, sP0, _ = retarget.world(wj, wb)
    (at, F), (held, sF) = retarget.fist(P0, n), retarget.fist(sP0, sn)
    # the middle of the handle where that fist is on it
    handle = [p for p in wj["meshes"][0]["primitives"] if wj["materials"][p["material"]]["name"] == "trim"]
    shaft = np.concatenate([read(wj, wb, p["attributes"]["POSITION"]) for p in handle]).astype(float)
    mid = shaft.mean(0)
    along = np.linalg.svd(shaft - mid, full_matrices=False)[2][0]
    held = mid + along * ((held - mid) @ along)
    bone = j["skins"][0]["joints"].index(n["hand_r"])
    for m in wj["meshes"]:
        for p in m["primitives"]:
            a = p["attributes"]
            V = (read(wj, wb, a["POSITION"]).astype(float) - held) * size @ sF @ F.T + at
            N = read(wj, wb, a["NORMAL"]).astype(float) @ sF @ F.T
            I = read(wj, wb, p["indices"]).ravel().astype("<u4")
            w = np.zeros((len(V), 4), "<f4")
            w[:, 0] = 1
            view = wj["materials"][p["material"]]["pbrMetallicRoughness"]["baseColorTexture"]["index"]
            view = wj["bufferViews"][wj["images"][wj["textures"][view]["source"]]["bufferView"]]
            pic = wb[view.get("byteOffset", 0) :][: view["byteLength"]]
            pic = np.asarray(Image.open(io.BytesIO(pic)).convert("RGB"), float) / 255
            uv = (read(wj, wb, a["TEXCOORD_0"]) % 1 * [pic.shape[1] - 1, pic.shape[0] - 1]).astype(int)
            j["materials"].append({"name": "weapon", "pbrMetallicRoughness": {"metallicFactor": 0, "roughnessFactor": 0.45}})
            j["meshes"].append(
                {
                    "primitives": [
                        {
                            "attributes": {
                                "POSITION": append(j, buf, V.astype("<f4"), 5126, "VEC3", with_bounds=True),
                                "NORMAL": append(j, buf, N.astype("<f4"), 5126, "VEC3"),
                                "COLOR_0": append(j, buf, worked(V, N, pic[uv[:, 1], uv[:, 0]] ** 2.2 * fight.get("tint", 1)), 5126, "VEC4"),
                                "JOINTS_0": append(j, buf, np.array([[bone, 0, 0, 0]] * len(V), "<u2"), 5123, "VEC4"),
                                "WEIGHTS_0": append(j, buf, w, 5126, "VEC4"),
                            },
                            "indices": append(j, buf, I, 5125, "SCALAR"),
                            "material": len(j["materials"]) - 1,
                        }
                    ]
                }
            )
            j["nodes"].append({"name": "weapon", "mesh": len(j["meshes"]) - 1, "skin": 0})
    return bytes(buf)


def worked(V, N, base):
    """a weapon's own colour, lighter on its edges and mottled where it is worn"""
    _, near = cKDTree(V).query(V, min(24, len(V)))
    bend = 1 - np.einsum("vkc,vc->vk", N[near], N).mean(1)
    rough = np.sin(V @ [91, 47, 63]) * np.sin(V @ [37, 83, -59]) * np.sin(V @ [-53, 29, 101])
    k = 0.82 + 0.9 * np.clip(bend * 2.2, 0, 0.7) + 0.16 * rough + 0.14 * N[:, 1]
    return np.c_[np.clip(base * k[:, None], 0, 1), np.ones(len(V))].astype("<f4")


def onemesh(j):
    """every primitive under the body's node, the body's own first"""
    nm = [n for n in j["nodes"] if "mesh" in n]
    host = j["nodes"][j["scenes"][j.get("scene", 0)]["nodes"][0]]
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


def irises(j, b):
    """the ring of each eye between pupil and white as a part of its own, so that it can shine"""
    buf = bytearray(b)
    for n in [n for n in j["nodes"] if "mesh" in n and n["name"].startswith("eye")]:
        p = j["meshes"][n["mesh"]]["primitives"][0]
        P = read(j, b, p["attributes"]["POSITION"])[:, :2]
        tri = read(j, b, p["indices"]).reshape(-1, 3)
        lo, hi = P[tri].min((0, 1)), P[tri].max((0, 1))
        out = np.linalg.norm(P - (lo + hi) / 2, axis=1)[tri].mean(1) / ((hi[1] - lo[1]) / 2)
        ring = (out > 0.17) & (out < 0.4)
        add = lambda t: append(j, buf, t.astype("<u4").ravel(), 5125, "SCALAR")
        # a roughness no other part has gives it a place of its own on the sheet
        j["materials"].append({"name": "iris", "pbrMetallicRoughness": {"roughnessFactor": 0.31}})
        j["meshes"].append({"primitives": [p | {"indices": add(tri[ring]), "material": len(j["materials"]) - 1}]})
        p["indices"] = add(tri[~ring])
        j["nodes"].append(n | {"name": "iris." + n["name"][3], "mesh": len(j["meshes"]) - 1})
    return bytes(buf)


def main(who, book, folder):
    man = json.loads(Path(book).read_text())["people"][who]
    folder = Path(folder)
    src, blob = open_glb(folder / "lit.glb")
    if "build" in man:
        blob = built(src, blob, **man["build"])
    # the blink shapes are read off the figure before they are dropped
    shaped = copy.deepcopy(src)
    dead = man.get("remains", {})
    beast = man.get("beast", {})
    if "bones" in dead or "head" in beast or "mask" in beast:
        moved, eyelids = blob, {}
    else:
        moved, eyelids = lids(shaped, blob)
        moved = tuck(shaped, moved)
    figure = bare(shaped)
    # bones alone are all there is to see; under skin they may be fewer
    most = MOST if "flesh" in dead else MOST | {"garment.bone": 42000} if "bones" in dead else dict.fromkeys(dead.get("rags", []), TORN)
    if "head" in beast:
        # most of the skin is under fur
        most = most | {"Character": 15000}
    figure, moved = lean(figure, moved, most)
    shine = man.get("light", {}).get("iris")
    if shine:
        moved = irises(figure, moved)
    if man.get("fight", {}).get("weapon"):
        moved = armed(figure, moved, man["fight"])
    staff = man["pieces"].get("staff", {})
    glow = {"garment.strap.ball": staff["ball"]} if staff.get("glow") else {}
    glow |= {"iris.L": shine, "iris.R": shine} if shine else {}
    figure, moved, spans = pack(figure, moved, man.get("light", {}).get("floor", 0), glow)
    onemesh(figure)
    buf = bytearray(moved)
    if "living" in man:
        living.alive(figure, buf, spans, man["living"], man.get("seed") or int(who))
        # what the game's shader is told, which splat-finals.py moves into the payload
        figure["asset"].setdefault("extras", {})["living"] = {k: man["living"][k] for k in ("kind", "values", "pace")}
    if "fight" in man:
        fight(src, blob, figure, buf, eyelids, man)
    else:
        anims(src, blob, figure, buf, eyelids, man["stand"])
    if "tall" in man:
        grown(figure, buf, man["tall"])
    tidy(figure)
    write(folder / f"{who}.glb", figure, bytes(buf))


if __name__ == "__main__":
    main(*sys.argv[1:])
