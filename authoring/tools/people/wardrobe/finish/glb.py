"""Reading, thinning and writing the GLBs a villager passes through."""

import base64
import copy
import json
import os
import struct
import subprocess
import sys
from pathlib import Path

import numpy as np

STUDIO = Path(os.environ.get("ASSET_STUDIO") or Path.home() / "dev/asset-studio")
sys.path.insert(0, str(STUDIO / "workers/py/bbsplat"))
from bbsplat_gsplat.pack_engine_glb import _append_accessor as append  # noqa: E402
from bbsplat_gsplat.rig_hybrid import _read_accessor as read  # noqa: E402
from bbsplat_gsplat.rig_hybrid import _read_glb  # noqa: E402


def open_glb(path):
    j, b = _read_glb(Path(path))
    return j, bytes(b)


def write(path, j, blob):
    """a GLB of what its meshes, skins, clips and pictures use, and nothing else"""
    used = set()
    for m in j["meshes"]:
        for p in m["primitives"]:
            used |= set(p["attributes"].values()) | ({p["indices"]} if "indices" in p else set())
            used |= {a for t in p.get("targets", []) for a in t.values()}
    for s in j["skins"]:
        used.add(s["inverseBindMatrices"])
    samplers = [s for a in j.get("animations", []) for s in a["samplers"]]
    used |= {s[k] for s in samplers for k in ("input", "output")}
    amap = {a: i for i, a in enumerate(sorted(used))}
    views = []
    out = bytearray()
    vm = {}

    def view(v):
        if v not in vm:
            b = j["bufferViews"][v]
            out.extend(bytes(-len(out) % 4))
            nb = {k: x for k, x in b.items() if k != "byteOffset"}
            nb["byteOffset"] = len(out)
            o = b.get("byteOffset", 0)
            out.extend(blob[o : o + b["byteLength"]])
            vm[v] = len(views)
            views.append(nb)
        return vm[v]

    acc = []
    for a in sorted(used):
        q = dict(j["accessors"][a])
        q["bufferView"] = view(q["bufferView"])
        acc.append(q)
    for m in j["meshes"]:
        for p in m["primitives"]:
            p["attributes"] = {k: amap[v] for k, v in p["attributes"].items()}
            if "indices" in p:
                p["indices"] = amap[p["indices"]]
            if "targets" in p:
                p["targets"] = [{k: amap[v] for k, v in t.items()} for t in p["targets"]]
    for s in j["skins"]:
        s["inverseBindMatrices"] = amap[s["inverseBindMatrices"]]
    for s in samplers:
        s["input"], s["output"] = amap[s["input"]], amap[s["output"]]
    for i in j.get("images", []):
        i["bufferView"] = view(i["bufferView"])
    j["accessors"], j["bufferViews"], j["buffers"] = acc, views, [{"byteLength": len(out)}]
    h = json.dumps(j, separators=(",", ":")).encode()
    h += b" " * (-len(h) % 4)
    out.extend(bytes(-len(out) % 4))
    path.write_bytes(
        struct.pack("<4sII", b"glTF", 2, 28 + len(h) + len(out))
        + struct.pack("<I4s", len(h), b"JSON")
        + h
        + struct.pack("<I4s", len(out), b"BIN\0")
        + out
    )
    print(
        path.name,
        "tris",
        sum(acc[p["indices"]]["count"] // 3 for m in j["meshes"] for p in m["primitives"] if "indices" in p),
        "materials",
        len(j["materials"]),
        "MB",
        round(len(out) / 1e6, 1),
    )


def bare(j):
    """a copy without clips, face shapes or hair sheen"""
    j = copy.deepcopy(j)
    j.pop("animations", None)
    j["extensionsUsed"] = ["KHR_materials_specular"]
    for m in j["materials"]:
        m.get("extensions", {}).pop("KHR_materials_anisotropy", None)
    for m in j["meshes"]:
        m.pop("weights", None)
        for p in m["primitives"]:
            p.pop("targets", None)
    for n in j["nodes"]:
        n.pop("weights", None)
    return j


def fewer(q):
    """the triangles left of each mesh thin.mjs is given"""
    e = lambda x, t: base64.b64encode(np.ascontiguousarray(x, t).tobytes()).decode()
    q = [x | {"p": e(x["p"], "<f4"), "i": e(x["i"], "<u4"), "a": e(x["a"], "<f4")} for x in q]
    done = subprocess.run(
        ["node", Path(__file__).with_name("thin.mjs"), STUDIO],
        input=json.dumps(q),
        text=True,
        check=True,
        stdout=subprocess.PIPE,
    )
    return [np.frombuffer(base64.b64decode(x["i"]), "<u4") for x in json.loads(done.stdout)]


def simplify(meshes, want):
    """{name: (points, triangles)} with no more triangles each than `want` says"""
    q = [dict(p=P, i=T, a=np.zeros((len(P), 5)), target=want[k], error=0.05) for k, (P, T) in meshes.items()]
    out = {}
    for (k, (P, _)), T in zip(meshes.items(), fewer(q)):
        use, T = np.unique(T, return_inverse=True)
        out[k] = P[use], T.reshape(-1, 3)
    return out


def thin(j, b, buf, want):
    """fewer triangles on the vertices there are: (primitive, triangles wanted, largest error) each"""
    q = []
    for p, target, err in want:
        a = p["attributes"]
        P = read(j, b, a["POSITION"])
        n = read(j, b, a["NORMAL"])
        u = read(j, b, a["TEXCOORD_0"]) if "TEXCOORD_0" in a else np.zeros((len(P), 2))
        I = read(j, bytes(buf), p["indices"]).ravel()
        q.append(dict(p=P, i=I, a=np.concatenate([n, u], 1), target=target, error=err))
    for (p, *_), I in zip(want, fewer(q)):
        p["indices"] = append(j, buf, I, 5125, "SCALAR")


def compact(j, buf, p):
    """drops the vertices no triangle uses"""
    I = read(j, bytes(buf), p["indices"]).astype(int).ravel()
    k, inv = np.unique(I, return_inverse=True)
    for n, v in list(p["attributes"].items()):
        x = read(j, bytes(buf), v)[k]
        c = j["accessors"][v]
        p["attributes"][n] = append(
            j, buf, x, c["componentType"], c["type"], normalized=c.get("normalized", False), with_bounds=n == "POSITION"
        )
    p["indices"] = append(j, buf, inv.astype("<u4").ravel(), 5125, "SCALAR")


def prune(j):
    """drops the meshes, materials and pictures no node leads to"""
    used = sorted({n["mesh"] for n in j["nodes"] if "mesh" in n})
    mm = {o: i for i, o in enumerate(used)}
    j["meshes"] = [j["meshes"][o] for o in used]
    for n in j["nodes"]:
        if "mesh" in n:
            n["mesh"] = mm[n["mesh"]]
    ps = [p for m in j["meshes"] for p in m["primitives"]]
    used = sorted({p["material"] for p in ps})
    mm = {o: i for i, o in enumerate(used)}
    j["materials"] = [j["materials"][o] for o in used]
    for p in ps:
        p["material"] = mm[p["material"]]
    refs = []

    def walk(o):
        if isinstance(o, dict):
            for k, v in o.items():
                if k.endswith("Texture") and isinstance(v, dict) and "index" in v:
                    refs.append(v)
                walk(v)
        elif isinstance(o, list):
            [walk(x) for x in o]

    walk(j["materials"])
    used = sorted({r["index"] for r in refs})
    mm = {o: i for i, o in enumerate(used)}
    j["textures"] = [j["textures"][o] for o in used]
    for r in refs:
        r["index"] = mm[r["index"]]
    used = sorted({t["source"] for t in j["textures"]})
    mm = {o: i for i, o in enumerate(used)}
    j["images"] = [j["images"][o] for o in used]
    for t in j["textures"]:
        t["source"] = mm[t["source"]]


def grown(j, buf, k):
    """makes a finished figure `k` times as large: its surface, its joints and every clip that moves them"""
    for n in j["nodes"]:
        if "translation" in n:
            n["translation"] = [v * k for v in n["translation"]]
    places = {p["attributes"]["POSITION"] for m in j["meshes"] for p in m["primitives"]}
    places |= {
        a["samplers"][c["sampler"]]["output"]
        for a in j["animations"]
        for c in a["channels"]
        if c["target"]["path"] == "translation"
    }
    for i in places | {s["inverseBindMatrices"] for s in j["skins"]}:
        a = j["accessors"][i]
        v = read(j, bytes(buf), i).astype("<f4")
        v[:, slice(None) if i in places else slice(12, 15)] *= k
        at = j["bufferViews"][a["bufferView"]].get("byteOffset", 0) + a.get("byteOffset", 0)
        buf[at : at + v.nbytes] = v.tobytes()
        for side in ("min", "max"):
            if side in a and i in places:
                a[side] = getattr(v, side)(0).tolist()


def built(j, b, broad=1.0, head=1.0, legs=1.0, hands=1.0, feet=1.0):
    """a dressed figure made `broad` times as wide and deep, its legs `legs` times as long, and its head, hands and feet that many
    times as large, as no human skeleton is: its surface, joints and clips. Joints keep their turns, so a clip plays as it did, on limbs as much longer as they lean out."""
    buf = bytearray(b)
    nodes, skin = j["nodes"], j["skins"][0]
    par = {c: i for i, n in enumerate(nodes) for c in n.get("children", [])}
    bind = np.linalg.inv(read(j, b, skin["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1).astype(float))
    at = {n: bind[k].copy() for k, n in enumerate(skin["joints"])}
    named = {n.get("name"): i for i, n in enumerate(nodes)}
    wide = np.diag([broad, 1, broad])
    # the parts with a size of their own: the joint each hangs from, and how it grows about it
    grow = {named["head"]: head * np.diag([broad**0.4, 1, broad**0.4])}
    for name, k in (("hand", hands), ("foot", feet)):
        if k != 1:
            grow |= {named[f"{name}_{s}"]: k * np.diag([broad**0.4, 1, broad**0.4]) for s in "lr"}
    # how high a place ends up: on feet of their own height, and legs of their own length
    sole, hip = (0, 1) if legs == feet == 1 else (at[named[n]][1, 3] for n in ("foot_l", "thigh_l"))
    steps = [0, sole, hip, hip + 9], np.cumsum([0, sole * feet, (hip - sole) * legs, 9])

    def under(i):
        """the part with a size of its own that a node belongs to"""
        while i is not None and i not in grow:
            i = par.get(i)
        return i

    def risen(p):
        return np.c_[p[:, 0], np.interp(p[:, 1], *steps) + np.minimum(p[:, 1], 0), p[:, 2]] if legs != 1 or feet != 1 else p

    def put(i, v):
        a = j["accessors"][i]
        v = v.astype("<f4")
        o = j["bufferViews"][a["bufferView"]].get("byteOffset", 0) + a.get("byteOffset", 0)
        buf[o : o + v.nbytes] = v.tobytes()
        for side in ("min", "max"):
            if side in a:
                a[side] = getattr(v, side)(0).tolist()

    def moved(p, w):
        """places, each with its share in every part that has a size of its own"""
        out = (1 - sum(w.values()))[:, None] * (risen(p) @ wide)
        for c, k in w.items():
            joint = at[c][:3, 3]
            out = out + k[:, None] * (risen(joint[None]) @ wide + (p - joint) @ grow[c])
        return out

    def turned(d, w, by):
        return (1 - sum(w.values()))[:, None] * (d @ by(wide)) + sum(k[:, None] * (d @ by(grow[c])) for c, k in w.items())

    done = set()
    for p in (p for m in j["meshes"] for p in m["primitives"]):
        a = p["attributes"]
        if a["POSITION"] in done:
            continue
        done.add(a["POSITION"])
        w = read(j, b, a["WEIGHTS_0"]).astype(float)
        w /= w.sum(1, keepdims=True)
        part = np.array([-1 if under(n) is None else under(n) for n in skin["joints"]])[read(j, b, a["JOINTS_0"]).astype(int)]
        w = {c: (w * (part == c)).sum(1) for c in grow}
        put(a["POSITION"], moved(read(j, b, a["POSITION"]).astype(float), w))
        n = turned(read(j, b, a["NORMAL"]).astype(float), w, np.linalg.inv)
        put(a["NORMAL"], n / np.linalg.norm(n, axis=1, keepdims=True))
        for t in p.get("targets", []):
            put(t["POSITION"], turned(read(j, b, t["POSITION"]).astype(float), w, lambda m: m))
    for k, n in enumerate(skin["joints"]):
        bind[k, :3, 3] = moved(bind[k, :3, 3][None], {c: np.array([float(under(n) == c)]) for c in grow})[0]
    # what a joint's offset from the one it hangs from becomes, in that one's frame, at rest and in its clips
    now = {n: bind[k, :3, 3] for k, n in enumerate(skin["joints"])} | {None: np.zeros(3)}
    shift = {}
    for i, n in enumerate(nodes):
        up = par.get(i)
        R = at[up][:3, :3] if up in at else np.eye(3)
        shift[i] = R.T @ grow.get(under(up), wide) @ R
        if "translation" in n:
            old = np.array(n["translation"], float)
            new = R.T @ (now[i] - now[up]) if i in now and up in now else shift[i] @ old
            n["translation"], shift[i] = new.tolist(), (shift[i], old, new)
    for a in j["animations"]:
        for c in a["channels"]:
            i = a["samplers"][c["sampler"]]["output"]
            if c["target"]["path"] == "translation" and i not in done:
                done.add(i)
                k, old, new = shift[c["target"]["node"]]
                put(i, (read(j, b, i).astype(float) - old) @ k.T + new)
    put(skin["inverseBindMatrices"], np.linalg.inv(bind).transpose(0, 2, 1).reshape(-1, 16))
    return bytes(buf)
