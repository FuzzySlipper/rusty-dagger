#!/usr/bin/env python3
"""The beasts that are no kind of person, as plain painted meshes: authoring/specs/people/critters.json says what each is made of.

  critter.py make ID...     sculpt -> bound body -> Studio's paint -> fur and painted light -> paracritter's clips -> OUT/ID/ID.glb

A build keeps the paintings it has; delete OUT/ID/paint to have a beast painted anew."""

import io
import json
import os
import subprocess
import sys
from pathlib import Path

import numpy as np
from PIL import Image
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components
from scipy.spatial import cKDTree
from scipy.spatial.transform import Rotation

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
sys.path[:0] = [str(HERE.parent / "wardrobe/finish"), str(HERE.parent / "wardrobe")]
from wardrobe import CLIPS  # noqa: E402

os.environ.setdefault("WARDROBE_CLIPS", str(CLIPS))
import beast  # noqa: E402
import body  # noqa: E402
import fur  # noqa: E402
import light  # noqa: E402
from glb import STUDIO, append, open_glb, read, simplify, write  # noqa: E402
from remains import spread  # noqa: E402

BOOK = ROOT / "authoring/specs/people/critters.json"
SCULPTS = ROOT / "local/art/generated/people/dagger-characters"
OUT = ROOT / "local/art/generated/people/critters"
VIEWS = ("front", "left", "back")
# the lights were set for figures about so large
TALL = 2.4
# how far ahead of where it stands a beast's nose rests at the most: the game stops it a stride short of whoever it strikes,
# and a longer one's head would pass through them
NOSE = 0.8


def paracritter(src, moves, folder):
    """the sculpt on paracritter's joints, and its clips made for that"""
    rig, clips = folder / "rig.glb", folder / "clips.glb"
    run = lambda *a: subprocess.run(["studio", *a], cwd=STUDIO, capture_output=True, text=True)
    # the audit fails a sculpt for its many triangles, which are still to be thinned
    done = run("paracritter", "convert", src, "--to", "conformant", "--adapter", "asset-pipeline-wolf", "--species", folder.name, "--out", rig, "--manifest-out", folder / "rig.json", "--json")
    if not rig.exists():
        raise SystemExit(done.stdout[-2000:] + done.stderr[-2000:])
    j, b = open_glb(rig)
    buf, ids = bytearray(b), {n.get("name"): i for i, n in enumerate(j["nodes"])}
    j["animations"] = []
    # a species has one way to strike, so another blow may be another's: `species:clip`
    asked = {name: was.split(":") if ":" in was else (moves["species"], was) for name, was in moves["clips"].items()}
    for species in sorted({s for s, _ in asked.values()}):
        mine = {was: name for name, (s, was) in asked.items() if s == species}
        baked = folder / f"clips-{species}.glb"
        done = run("motion", "creature-bake", "--backend", "procedural-animals", "--species", species, "--reference-rig", rig, "--clips", ",".join(mine), "--out", baked, "--json")
        if done.returncode:
            raise SystemExit(done.stdout[-2000:] + done.stderr[-2000:])
        loined(baked)
        o, c = open_glb(baked)
        for clip in o["animations"]:
            taken(j, buf, ids, o, c, clip, mine[clip["name"]])
    write(clips, j, bytes(buf))
    return rig, clips


def taken(j, buf, ids, o, c, clip, name):
    """a clip of another file, on the joints of the same names here"""
    for sampler in clip["samplers"]:
        for k in ("input", "output"):
            v = read(o, c, sampler[k])
            v = v.reshape(len(v), -1).astype("<f4")
            sampler[k] = append(j, buf, v, 5126, {1: "SCALAR", 3: "VEC3", 4: "VEC4"}[v.shape[1]], with_bounds=k == "input")
    for channel in clip["channels"]:
        channel["target"]["node"] = ids[o["nodes"][channel["target"]["node"]]["name"]]
    j["animations"].append(clip | {"name": name})


def loined(path):
    """Studio's bake leaves the first joint of the spine on the pelvis and has the second make up for it, which pulls the loins back:
    puts the first where it belongs between the two"""
    j, b = open_glb(path)
    buf, ids = bytearray(b), {n.get("name"): i for i, n in enumerate(j["nodes"])}
    one, two = ids["spine_01"], ids["spine_02"]
    r1, r2 = (np.array(j["nodes"][i]["translation"], float) for i in (one, two))
    turn = Rotation.from_quat(j["nodes"][one].get("rotation", [0, 0, 0, 1]))
    share = np.linalg.norm(r1) / (np.linalg.norm(r1) + np.linalg.norm(r2))
    off = r1 - share * (r1 + turn.apply(r2))
    for clip in j["animations"]:
        of = {(c["target"]["node"], c["target"]["path"]): clip["samplers"][c["sampler"]] for c in clip["channels"]}
        t1, q1, t2 = (read(j, b, of[k]["output"]).astype(float) for k in ((one, "translation"), (one, "rotation"), (two, "translation")))
        q1 = Rotation.from_quat(q1)
        end = t1 + q1.apply(t2)
        t1 = share * end + off
        for k, v in ((one, t1), (two, q1.inv().apply(end - t1))):
            of[k, "translation"]["output"] = append(j, buf, v.astype("<f4"), 5126, "VEC3")
    write(path, j, bytes(buf))


def kept(src, man, who, folder):
    """the sculpt on its own joints, as large as it is in the game, with the clips made for it there"""
    clips = folder / "clips.glb"
    j, b = open_glb(src)
    buf, size = bytearray(b), man["size"]
    grown = lambda v: np.asarray(v, float) * size
    ids = {n.get("name"): i for i, n in enumerate(j["nodes"])}
    for n in j["nodes"]:
        if "translation" in n:
            n["translation"] = grown(n["translation"]).tolist()
    s = j["skins"][0]
    bind = read(j, b, s["inverseBindMatrices"]).copy().reshape(-1, 16)
    bind[:, 12:15] *= size
    s["inverseBindMatrices"] = append(j, buf, bind.astype("<f4"), 5126, "MAT4")
    a = next(n for n in j["nodes"] if "mesh" in n)["mesh"]
    a = j["meshes"][a]["primitives"][0]["attributes"]
    a["POSITION"] = append(j, buf, grown(read(j, b, a["POSITION"])).astype("<f4"), 5126, "VEC3", with_bounds=True)
    j |= {"animations": [], "materials": [{"name": "clay"}]}
    for name in man["clips"]:
        o, c = open_glb(ROOT / "local/build/animations/splat-enemies" / who / f"{name}.glb")
        taken(j, buf, ids, o, c, o["animations"][0], name)
    write(clips, j, bytes(buf))
    return clips, clips


def painted(folder, sculpt, head, places, man, src):
    """Studio's painter's colours for places on the sculpt, which are kept until those or the paintings change"""
    asked, skin = folder / "sculpt.npz", folder / "paint/skin.npy"
    q = dict(P=sculpt[0], I=sculpt[1], head=head, p=places[0], n=places[1])
    if skin.exists() and skin.stat().st_mtime > max(f.stat().st_mtime for f in [asked, *skin.parent.glob("*.png")]):
        was = np.load(asked)
        if all(np.array_equal(was[k], v) for k, v in q.items()):
            return np.load(skin).astype(float)
    np.savez(asked, **q)
    refs = [str(src / "01-concept/approved" / f"{v}.png") for v in VIEWS]
    (folder / "brief.json").write_text(json.dumps({"who": man["who"], "refs": refs, "note": man.get("note", "")}))
    python = STUDIO / ".runtime/tools/splat-mesh/bin/python"
    subprocess.run([python, HERE / "paint.py", asked, folder / "brief.json", folder / "paint"], check=True)
    return np.load(skin).astype(float)


def shone(P, N, occ, seed, want=0.46):
    return light.toned(N, P + N * 0.010, occ, np.random.default_rng(seed + 9).normal(0, 1, (10, 3)), want)


def stood(P, I, r, each=3e-6):
    """points all over a surface, which throw the shadows"""
    T = P[I]
    a = np.linalg.norm(np.cross(T[:, 1] - T[:, 0], T[:, 2] - T[:, 0]), axis=1) / 2
    k = r.choice(len(T), int(a.sum() / each), p=a / a.sum())
    return np.einsum("tk,tkc->tc", r.dirichlet([1, 1, 1], len(k)), T[k]).astype("f4")


def grown(q, joints, names, man):
    """tufts all over the skin, each wearing the painted skin it lies on, darker at the root"""
    coat = fur.Coat(man["coat"], names, {n: p for n, (p, _) in joints.items()}, {n: u for n, (_, u) in joints.items() if u}, man["seed"])
    nose = max(joints[man.get("nose", "head_tip")][0], q["P"][q["P"][:, 2].argmax()], key=lambda p: p[2])
    way = coat.flow(q, nose)
    n = len(q["P"])
    hair = fur.tufts(q, way, coat.look(q["P"], q["N"], coat.share(q)) | {"color": np.full((n, 3), 0.5), "tip": np.ones((n, 3))}, man["seed"] + 20)
    I = q["I"][hair.pop("from")]
    a, u, v = q["P"][I[:, 0]], q["P"][I[:, 1]] - q["P"][I[:, 0]], q["P"][I[:, 2]] - q["P"][I[:, 0]]
    d = hair["P"] - a
    uu, uv, vv, du, dv = (np.einsum("pc,pc->p", x, y) for x, y in ((u, u), (u, v), (v, v), (d, u), (d, v)))
    k = np.maximum(uu * vv - uv * uv, 1e-12)
    s, t = (vv * du - uv * dv) / k, (uu * dv - uv * du) / k
    w = np.stack([1 - s - t, s, t], 1)
    piece = connected_components(coo_matrix((np.ones(len(q["I"]) * 2), (q["I"][:, [0, 0]].ravel(), q["I"][:, 1:].ravel())), (n, n)))[1]
    tuft = connected_components(coo_matrix((np.ones(len(hair["I"]) * 2), (hair["I"][:, [0, 0]].ravel(), hair["I"][:, 1:].ravel())), (len(a),) * 2))[1]
    small = 1024
    at, tri, *_ = light.raster(q["uv"], q["I"], small)
    whose = np.full(small * small, -1)
    whose[at] = piece[q["I"][tri, 0]]
    # exactly the paint it lies over; one that would reach past its own piece of the sheet reaches less far over it
    uv = q["uv"][I].mean(1)
    left = np.ones(len(a), bool)
    for reach in (1, 0.6, 0.35, 0.15):
        to = np.einsum("pk,pkc->pc", reach * w + (1 - reach) / 3, q["uv"][I])
        x = np.clip((to * small).astype(int), 0, small - 1)
        off = (whose[x[:, 1] * small + x[:, 0]] != piece[I[:, 0]]) | (np.abs(to - 0.5).max(1) > 0.5)
        fits = (np.bincount(tuft, off) == 0)[tuft] & left
        uv[fits] = to[fits]
        left &= ~fits
    return hair | {"uv": uv}


def make(who, man):
    src, folder = SCULPTS / who, OUT / who
    folder.mkdir(parents=True, exist_ok=True)
    rig, clips = paracritter(src / man["sculpt"], man["moves"], folder) if "moves" in man else kept(src / man["sculpt"], man, who, folder)
    P, I, joints, W = body.sculpt(rig)
    j, b = open_glb(clips)
    names = [j["nodes"][i]["name"] for i in j["skins"][0]["joints"]]
    holds, W = body.held(P, I, joints, man.get("girth", {})) if "moves" in man else (list(joints), W)
    N = light.normals(P, I)

    V, T = simplify({"skin": (P, I)}, {"skin": man["triangles"]})["skin"]
    own = cKDTree(P).query(V)[1]
    J, w = body.four(W[own])
    q = beast.sheet(dict(P=V, N=N[own], I=T, J=np.array([names.index(n) for n in holds])[J], W=w), man["sheet"])
    size = man["sheet"]
    at, tri, a, c = light.raster(q["uv"], q["I"], size)
    take = lambda v: np.einsum("tk,tkc->tc", np.stack([a, c, 1 - a - c], 1), v[q["I"][tri]])
    skin = np.clip(painted(folder, (P, I), man["head"], (take(q["P"]), light.unit(take(q["N"]))), man, src), 0, 1)

    # fur and light are set for figures of one size
    k = TALL / np.ptp(P, axis=0).max()
    big = q | {"P": q["P"] * k}
    hair = grown(big, {n: (p * k, u) for n, (p, u) in joints.items()}, names, man) if "coat" in man else None
    occ = stood(big["P"], q["I"], np.random.default_rng(man["seed"]))
    small = size // 4
    at_, tri_, a_, c_ = light.raster(q["uv"], q["I"], small)
    mixed = lambda v: np.einsum("tk,tkc->tc", np.stack([a_, c_, 1 - a_ - c_], 1), v[q["I"][tri_]])
    shade = spread(small, at_, np.repeat(shone(mixed(big["P"]), light.unit(mixed(q["N"])), occ, man["seed"])[:, None], 3, 1))
    shade = np.asarray(Image.fromarray(shade[..., 0].astype("f4")).resize((size, size), Image.BICUBIC), float).ravel()[at]
    # the painter has shaded the folds a little already
    shade = 0.46 + (shade - 0.46) * man.get("shade", 0.8)
    skin = spread(size, at, light.warmed(skin ** man.get("dark", 1), shade, 0.7))
    parts = [q | {"C": np.ones((len(q["P"]), 3))}]
    if hair:
        hair["P"] = hair["P"] / k
        # what hangs to the ground lies on it
        hair["P"][:, 1] = np.maximum(hair["P"][:, 1], q["P"][:, 1].min())
        parts.append(hair)
    write(folder / f"{who}.glb", *assembled(j, b, parts, skin, man))


def lain(j, buf, name, P, J, W):
    """a fall that ends on the body's own flesh, which the clip knows nothing of and would sink in the floor"""
    b, s, k = bytes(buf), j["skins"][0], np.random.default_rng(0).choice(len(P), min(len(P), 6000), replace=False)
    bind = read(j, b, s["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1).astype(float)
    hips = next(i for i, n in enumerate(j["nodes"]) if n.get("name") == "pelvis")
    clip = next(a for a in j["animations"] if a["name"] == name)
    channel = next(c for c in clip["channels"] if c["target"] == {"node": hips, "path": "translation"})
    sampler = clip["samplers"][channel["sampler"]]
    at = read(j, b, sampler["output"]).astype(float).copy()
    for n, t in enumerate(read(j, b, sampler["input"]).ravel()):
        w = light.worlds(j, b, name, float(t))
        M = np.stack([w[i] @ m for i, m in zip(s["joints"], bind)])[:, 1]
        at[n, 1] += max(0, -np.einsum("vk,vkb,vb->v", W[k], M[J[k]], np.c_[P[k], np.ones(len(k))]).min())
    sampler["output"] = append(j, buf, at.astype("<f4"), 5126, "VEC3")


def assembled(j, b, parts, skin, man):
    """the body as one mesh on one sheet, with its clips by the game's names"""
    buf, size = bytearray(b), len(skin)
    whole = Image.fromarray((np.clip(skin, 0, 1) * 255).round().astype("u1"))
    first = np.cumsum([0] + [len(p["P"]) for p in parts])
    of = lambda k: np.concatenate([p[k] for p in parts])
    a = {
        "POSITION": append(j, buf, of("P").astype("<f4"), 5126, "VEC3", with_bounds=True),
        "NORMAL": append(j, buf, light.unit(of("N")).astype("<f4"), 5126, "VEC3"),
        "TEXCOORD_0": append(j, buf, of("uv").astype("<f4"), 5126, "VEC2"),
        "COLOR_0": append(j, buf, np.c_[of("C"), np.ones(first[-1])].astype("<f4"), 5126, "VEC4"),
        "JOINTS_0": append(j, buf, of("J").astype("<u2"), 5123, "VEC4"),
        "WEIGHTS_0": append(j, buf, of("W").astype("<f4"), 5126, "VEC4"),
    }
    I = append(j, buf, np.concatenate([p["I"] + n for p, n in zip(parts, first)]).astype("<u4").ravel(), 5125, "SCALAR")
    j["images"], j["textures"] = [], []

    def picture(im):
        f = io.BytesIO()
        im.save(f, "PNG")
        buf.extend(bytes(-len(buf) % 4))
        j["bufferViews"].append({"buffer": 0, "byteOffset": len(buf), "byteLength": len(f.getvalue())})
        buf.extend(f.getvalue())
        j["images"].append({"mimeType": "image/png", "bufferView": len(j["bufferViews"]) - 1})
        j["textures"].append({"source": len(j["images"]) - 1})
        return {"index": len(j["textures"]) - 1}

    j["materials"] = [
        {
            "name": "packed",
            "doubleSided": True,
            "pbrMetallicRoughness": {"baseColorTexture": picture(whole), "metallicFactor": 0, "roughnessFactor": man.get("rough", 0.85)},
            # a little of it shows however dark it is
            "emissiveFactor": [man.get("floor", 0.05)] * 3,
            "emissiveTexture": picture(whole.resize((1024, 1024), Image.LANCZOS)),
        }
    ]
    node = next(n for n in j["nodes"] if "mesh" in n)
    j["meshes"] = [{"primitives": [{"attributes": a, "indices": I, "material": 0}]}]
    node |= {"name": "Character", "mesh": 0}
    if "moves" in man:
        # it stands on its claws, by its middle or, if it is long, further forward
        lo, hi = parts[0]["P"].min(0), parts[0]["P"].max(0)
        off = np.array([0, -lo[1], min(-(lo[2] + hi[2]) / 2, NOSE - hi[2])])
        root = next(n for n in j["nodes"] if n.get("name") == "root")
        root["translation"] = (np.array(root.get("translation", [0, 0, 0])) + off).tolist()
        bind = read(j, bytes(buf), j["skins"][0]["inverseBindMatrices"]).reshape(-1, 4, 4).astype(float).copy()
        bind[:, 3] -= np.einsum("a,nac->nc", off, bind[:, :3])
        j["skins"][0]["inverseBindMatrices"] = append(j, buf, bind.reshape(-1, 16).astype("<f4"), 5126, "MAT4")
        a["POSITION"] = append(j, buf, (of("P") + off).astype("<f4"), 5126, "VEC3", with_bounds=True)
        # a ragdoll folds what goes on four legs
        j["asset"].setdefault("extras", {})["fallsByClip"] = True
        lain(j, buf, "death", parts[0]["P"] + off, parts[0]["J"], parts[0]["W"])
    return j, bytes(buf)


if __name__ == "__main__":
    book = json.loads(BOOK.read_text())
    if sys.argv[1:2] != ["make"] or not sys.argv[2:]:
        raise SystemExit(__doc__)
    for who in sys.argv[2:]:
        make(who, book[who])
