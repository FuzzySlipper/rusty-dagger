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


def thin(j, b, buf, want):
    """fewer triangles on the vertices there are: (primitive, triangles wanted, largest error) each"""
    e = lambda x: base64.b64encode(np.ascontiguousarray(x).tobytes()).decode()
    ps = []
    q = []
    for p, target, err in want:
        a = p["attributes"]
        P = read(j, b, a["POSITION"]).astype("<f4")
        n = read(j, b, a["NORMAL"]).astype("<f4")
        u = read(j, b, a["TEXCOORD_0"]).astype("<f4") if "TEXCOORD_0" in a else np.zeros((len(P), 2), "<f4")
        I = read(j, bytes(buf), p["indices"]).astype("<u4").ravel()
        q.append(dict(p=e(P), i=e(I), a=e(np.concatenate([n, u], 1)), target=target, error=err))
        ps.append(p)
    done = subprocess.run(
        ["node", Path(__file__).with_name("thin.mjs"), STUDIO],
        input=json.dumps(q),
        text=True,
        check=True,
        stdout=subprocess.PIPE,
    )
    r = json.loads(done.stdout)
    for p, x in zip(ps, r):
        I = np.frombuffer(base64.b64decode(x["i"]), "<u4")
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
