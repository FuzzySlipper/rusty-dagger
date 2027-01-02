"""Skins that live: the game's `living.wgsl` moves them, over any figure with a skeleton. What is made here is what it goes by: where
each point is on the figure at rest, so that what flows over the skin stays with it (of a tongue of flame, where its root is, with an
alpha of 1), and how hot each place is, which goes in the picture's alpha."""

import io

import numpy as np
from PIL import Image
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components

import fur
from glb import append, read
from light import Body, noise, raster, srgb, unit
from remains import linear, spread

# the shader takes a place from a colour: metres, in a box of four about the feet
BOX = 4.0


def bared(fig, closed, colour, seed):
    """a figure with nothing on, its skin one plain stuff; `closed` is the surface under what it wore"""
    fig.drop(["garment", "teeth", "hair"])
    body = fig.part("Character")
    stuff = srgb(linear(colour))
    fig.picture("Character", plain(body, stuff, seed, 2048))
    fig.add("garment.bone.hips", closed, plain(closed, stuff, seed, 1024), 0.9)
    return [body, closed]


def plain(q, stuff, seed, size):
    at, tri, a, b = raster(q["uv"], q["I"], size)
    p = np.einsum("tk,tkc->tc", np.stack([a, b, 1 - a - b], 1), q["P"][q["I"][tri]])
    out = np.tile(stuff, (size * size, 1))
    out[at] *= (1 + 0.10 * noise(p * 14, seed) + 0.08 * noise(p * 60, seed + 1))[:, None]
    return out.reshape(size, size, 3)


def patches(j, names, at, o, seed):
    """a list of patches over a figure's skeleton: its joints' names, and where each rests"""
    ids = {i: n.get("name") for i, n in enumerate(j["nodes"])}
    parent = {ids[c]: ids[i] for i, n in enumerate(j["nodes"]) for c in n.get("children", []) if ids[i] in names}
    return fur.Coat(o, names, at, parent, seed)


def tongues(fig, grown, coat, seed):
    """flames that stand from the skin, as the tufts of a coat do"""
    for n, q in enumerate(grown):
        t = fur.tufts(q, coat.flow(q), coat.look(q["P"], q["N"], coat.share(q)), seed + n)
        if t:
            # each point of a tongue knows where its root is, so that the whole of it leaps as one
            count, own = connected_components(coo_matrix((np.ones(len(t["I"]) * 2), (t["I"][:, [0, 0]].ravel(), t["I"][:, 1:].ravel())), (len(t["P"]),) * 2))
            low = t["uv"][:, 1] < 0.03
            root = np.stack([np.bincount(own[low], t["P"][low, c], count) for c in range(3)], 1) / np.bincount(own[low], minlength=count)[:, None]
            t["C"] = root[own] / BOX + 0.5
            fig.add(f"garment.flame.{n}", t, None, 1.0)


def alive(j, buf, spans, hot, seed):
    """gives a packed figure what the living skin goes by; `spans` are its parts, as `pack` put them
    together, and `hot` the patches that say how hot each place is"""
    p = next(p for m in j["meshes"] for p in m["primitives"] if j["materials"][p["material"]]["name"] == "packed")
    a = p["attributes"]
    get = lambda k: read(j, bytes(buf), a[k])
    P, N, uv = get("POSITION").astype(float), unit(get("NORMAL").astype(float)), get("TEXCOORD_0").astype(float)
    q = dict(J=get("JOINTS_0").astype(int), W=get("WEIGHTS_0").astype(float))
    place = np.c_[P / BOX + 0.5, np.zeros(len(P))]
    for name, lo, hi, _ in spans:
        if name.startswith("garment.flame"):
            place[lo:hi] = get("COLOR_0")[lo:hi]
    a["COLOR_0"] = append(j, buf, place.astype("<f4"), 5126, "VEC4")

    t = j["materials"][p["material"]]["pbrMetallicRoughness"]["baseColorTexture"]
    image = j["images"][j["textures"][t["index"]]["source"]]
    v = j["bufferViews"][image["bufferView"]]
    sheet = Image.open(io.BytesIO(bytes(buf[v["byteOffset"] : v["byteOffset"] + v["byteLength"]]))).convert("RGB")
    size = sheet.size[0] // 2
    I = read(j, bytes(buf), p["indices"]).astype(int).reshape(-1, 3)
    at, tri, wa, wb = raster(uv, I, size)
    w = np.stack([wa, wb, 1 - wa - wb], 1)
    take = lambda v: np.einsum("tk,tk...->t...", w, v[I[tri]])
    joints = [j["nodes"][i].get("name") for i in j["skins"][0]["joints"]]
    where = patches(j, joints, Body(j, bytes(buf)).at, hot, seed)
    heat = where.look(take(P), unit(take(N)), where.share(q, take), dict(heat=0.5))["heat"]
    full = np.zeros(len(P))
    for name, lo, hi, _ in spans:
        full[lo:hi] = name.startswith(("eye", "iris", "garment.flame"))
    heat = np.where(take(full) > 0.5, 1, heat)
    life = (np.clip(spread(size, at, heat[:, None])[..., 0], 0, 1) * 255 + 0.5).astype("u1")
    sheet.putalpha(Image.fromarray(life).resize(sheet.size, Image.BILINEAR))
    f = io.BytesIO()
    sheet.save(f, "PNG")
    while len(buf) % 4:
        buf.append(0)
    j["bufferViews"].append({"buffer": 0, "byteOffset": len(buf), "byteLength": len(f.getvalue())})
    buf.extend(f.getvalue())
    image["bufferView"] = len(j["bufferViews"]) - 1
