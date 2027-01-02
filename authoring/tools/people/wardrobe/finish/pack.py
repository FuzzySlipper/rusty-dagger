"""One figure on one sheet: every part thinned, and all but the hair drawn at once."""

import io

import numpy as np
from PIL import Image, ImageOps

from glb import append, compact, read, thin


# what the finer parts of the dead (remains.py) may have at most
MOST = {"Character": 12000, "garment.bone": 18000, "garment.boots.lining.flesh": 3500, "garment.strap.bandage": 11000}
MOST |= {"garment.collar": 5000}
# and cloth the living wear torn
TORN = 5000


def lean(j, b, most={}):
    """thins each part to its share of the figure's triangles, and to no more than `most` says"""
    buf = bytearray(b)
    want = []
    share = {
        "Character": 0.23,
        "teeth": 0.05,
        "eye": 1,
        "hair.main": 0.42,
        "hair.scalp": 0.5,
        "hair.beard": 1,
        "hair.mane": 1,
        "hair.pelt": 1,
        "hair.crest": 0.35,
        "hair.lining": 1,
        "hair.cuffs": 1,
        "hair.belt": 1,
        "garment.collar": 0.7,
        "garment.collar.sleevelets": 0.3,
        "garment.collar.tails": 0.4,
        "garment.plate": 0.5,
        "garment.bone": 0.75,
        "garment.bone.head": 0.22,
        "garment.bone.hips": 0.4,
        "garment.bone.eye": 1,
        "garment.fur": 1,
        "garment.flame": 1,
        "iris": 1,
        "garment.boots.lining.flesh": 0.12,
        "garment.strap.bandage": 0.6,
        "garment.hose": 0.2,
        "garment.shirt": 0.12,
        "garment.trousers": 0.15,
        "garment.boots": 0.22,
        "garment.tunic": 0.12,
        "garment.skirt": 0.12,
        "garment.longskirt": 0.12,
        "garment.shorts": 0.06,
        "garment.under": 0.1,
        "garment.strap.gloves": 0.14,
        "garment.collar.cloak": 0.18,
        "garment.collar.mantle": 0.55,
        "garment.collar.hood": 0.55,
    }
    of = lambda table, name, other: table.get(max((k for k in table if name.startswith(k)), key=len, default=None), other)
    for n in j["nodes"]:
        if "mesh" in n:
            p = j["meshes"][n["mesh"]]["primitives"][0]
            if n["name"].startswith("eye"):
                # the pupil and the iris are painted on the vertices, so the front stays whole and the back goes
                z = read(j, b, p["attributes"]["POSITION"])[:, 2]
                tri = read(j, b, p["indices"]).reshape(-1, 3)
                seen = tri[(z[tri] > (z.min() + z.max()) / 2).all(1)]
                p["indices"] = append(j, buf, seen.astype("<u4").ravel(), 5125, "SCALAR")
            want.append(
                (
                    p,
                    min(j["accessors"][p["indices"]]["count"] // 3 * of(share, n["name"], 0.30), of(most, n["name"], 1e9)),
                    0.03
                    if n["name"].startswith("hair")
                    else 0.0012
                    if n["name"].startswith("garment.collar")
                    else 0.004
                    if n["name"].startswith("garment")
                    else 0.01,
                )
            )
    thin(j, b, buf, want)
    [compact(j, buf, p) for p, *_ in want]
    return j, bytes(buf)


def pack(j, b, floor=0, glow={}):
    """garments, skin and eyes as one primitive on one 4096 sheet; hair keeps its own. Gives the figure and where each part went: its
    name, its first point and the one after its last, and its place on the sheet. `floor` is the share of its paint that
    shows however dark it is; the parts in `glow` shine in the colour given there."""
    buf = bytearray(b)
    S = 4096
    C = 512
    free = np.ones((S // C, S // C), bool)
    slot = {}
    atlas = Image.new("RGB", (S, S), (128, 128, 128))
    orm = Image.new("RGB", (512, 512))
    parts = []

    def img(t):
        v = j["bufferViews"][j["images"][j["textures"][t["index"]]["source"]]["bufferView"]]
        o = v.get("byteOffset", 0)
        return Image.open(io.BytesIO(b[o : o + v["byteLength"]])).convert("RGB")

    for n in j["nodes"]:
        if "mesh" not in n or n["name"].startswith("hair"):
            continue
        p = j["meshes"][n["mesh"]]["primitives"][0]
        m = j["materials"][p["material"]]
        q = m.get("pbrMetallicRoughness", {})
        t = q.get("baseColorTexture")
        r = q.get("roughnessFactor", 1)
        im = img(t) if t else Image.new("RGB", (C, C), "white")
        im = (
            im.resize((C, C), Image.LANCZOS)
            if any(q_ in n["name"] for q_ in ("lining", "under", "rim", "sole", "teeth")) and im.size[0] > C
            else im
        )
        parts.append((im.size[0], n, p, q, (j["textures"][t["index"]]["source"] if t else None, r), im, r))

    # one sheet for all: when it would run over, a fighter's small pieces and leg plates give way first, then the shirt, boots
    # and collars, and at the last everything worn
    def cells():
        return sum((max(s_, C) // C) ** 2 for s_ in {x[4]: x[0] for x in sorted(parts, key=lambda x: x[0])}.values())

    small = tuple("garment." + k for k in ("plate.tasset", "plate.crest", "plate.binding", "strap"))
    legs = ("garment.plate.cuisses", "garment.plate.cops", "garment.hose", "garment.plate.bracers")
    for name in (*small, *legs, "garment.shirt", "garment.boots", "garment.collar", "garment.shorts", "garment.plate", "garment"):
        if cells() > (S // C) ** 2:
            hit = {x[4] for x in parts if x[1]["name"].startswith(name)}
            parts = [
                (x[0] // 2, *x[1:5], x[5].resize((x[0] // 2,) * 2, Image.LANCZOS), x[6])
                if x[4] in hit and x[0] > C
                else x
                for x in parts
            ]
            print("   tight sheet,", name, "halved")
    for size, n, p, q, key, im, r in sorted(parts, key=lambda x: -x[0]):
        if key in slot:
            continue
        im, size = (im, size) if size >= C else (im.resize((C, C), Image.LANCZOS), C)
        k = size // C
        at = next(
            (
                (y, x)
                for y in range(0, S // C - k + 1)
                for x in range(0, S // C - k + 1)
                if free[y : y + k, x : x + k].all()
            ),
            None,
        )
        if at is None:
            print("   no room for", n["name"], size)
            im = im.resize((C, C), Image.LANCZOS)
            size = C
            k = 1
            at = tuple(np.argwhere(free)[0])
        y, x = at
        free[y : y + k, x : x + k] = False
        # a border of its own colours, so that from afar nothing of its neighbour shows at a seam
        m = size // 64
        atlas.paste(ImageOps.expand(im.resize((size - 2 * m,) * 2, Image.LANCZOS), m), (x * C, y * C))
        for a, c in (((m, 0, m + 1, size), (0, 0)), ((size - m - 1, 0, size - m, size), (size - m, 0))):
            atlas.paste(atlas.crop((a[0] + x * C, y * C, a[2] + x * C, y * C + size)).resize((m, size)), (c[0] + x * C, y * C))
        for a, c in ((m, 0), (size - m - 1, size - m)):
            atlas.paste(atlas.crop((x * C, a + y * C, x * C + size, a + 1 + y * C)).resize((size, m)), (x * C, c + y * C))
        orm.paste((255, int(r * 255), 0), (x * 64, y * 64, (x + k) * 64, (y + k) * 64))
        slot[key] = (x * C / S, y * C / S, size / S)

    def add(im):
        f = io.BytesIO()
        im.save(f, "PNG")
        while len(buf) % 4:
            buf.append(0)
        j["bufferViews"].append({"buffer": 0, "byteOffset": len(buf), "byteLength": len(f.getvalue())})
        buf.extend(f.getvalue())
        j["images"].append({"mimeType": "image/png", "bufferView": len(j["bufferViews"]) - 1})
        j["textures"].append({"source": len(j["images"]) - 1})
        return {"index": len(j["textures"]) - 1}

    lit = {}
    if floor:
        dim = atlas.resize((1024, 1024), Image.LANCZOS)
        # what has its colour in its points instead shows the middle of that
        bare = {}
        for _, _, p, _, key, _, _ in parts:
            if "COLOR_0" in p["attributes"]:
                bare.setdefault(key, []).append(read(j, bytes(buf), p["attributes"]["COLOR_0"])[:, :3].astype(float))
        for key, c in bare.items():
            x, y, s = (round(v * 1024) for v in slot[key])
            tone = np.concatenate(c).mean(0) ** (1 / 2.2)
            # and what has a picture besides, that picture in those colours
            own = dim.crop((x, y, x + s, y + s)).point([int(v * k) for k in tone for v in range(256)])
            dim.paste(own, (x, y))
        if glow:
            # the share goes into the picture itself, beside what shines in full
            dim = dim.point([round(255 * (v / 255) * floor ** (1 / 2.2)) for v in range(256)] * 3)
            for _, n, _, _, key, _, _ in parts:
                if n["name"] in glow:
                    x, y, s = (round(v * 1024) for v in slot[key])
                    dim.paste(glow[n["name"]], (x, y, x + s, y + s))
        lit = {"emissiveFactor": [1 if glow else floor] * 3, "emissiveTexture": add(dim)}
    j["materials"].append(
        {
            **lit,
            "name": "packed",
            "doubleSided": True,
            "pbrMetallicRoughness": {
                "baseColorTexture": add(atlas),
                "metallicRoughnessTexture": add(orm),
                "metallicFactor": 0,
            },
        }
    )
    mi = len(j["materials"]) - 1
    A = {k: [] for k in ("POSITION", "NORMAL", "TEXCOORD_0", "COLOR_0", "JOINTS_0", "WEIGHTS_0")}
    I, spans = [], []
    base_ = 0
    host = j["nodes"][j["scenes"][j.get("scene", 0)]["nodes"][0]]
    rd = lambda a: read(j, bytes(buf), a)
    for size, n, p, q, key, im, r in parts:
        a = p["attributes"]
        P = rd(a["POSITION"])
        N = len(P)
        x, y, s = slot[key]
        u = np.clip(rd(a["TEXCOORD_0"]) if "TEXCOORD_0" in a else np.zeros((N, 2)), 0, 1) * s * (31 / 32) + [x + s / 64, y + s / 64]
        c = np.ones((N, 4), "f4")
        if "COLOR_0" in a:
            v = rd(a["COLOR_0"]).astype("f4")
            v = v / (65535 if v.max() > 255 else 255 if v.max() > 1.01 else 1)
            c[:, : v.shape[1]] = v
        f = np.array(q.get("baseColorFactor", [1, 1, 1, 1]))
        c[:, :3] *= f[:3]
        c[:, 3] = 1
        W = rd(a["WEIGHTS_0"]).astype("f4")
        W /= W.sum(1, keepdims=True)
        for k, v in zip(
            A,
            (
                P,
                rd(a["NORMAL"]),
                u,
                c,
                rd(a["JOINTS_0"]),
                W,
            ),
        ):
            A[k].append(np.asarray(v))
        I.append(rd(p["indices"]).astype(int).ravel() + base_)
        spans.append((n["name"], base_, base_ + N, slot[key]))
        base_ += N
        n.pop("mesh")
        n.pop("skin", None)
    at = {
        k: append(
            j,
            buf,
            np.concatenate(v).astype("<u2" if k == "JOINTS_0" else "<f4"),
            5123 if k == "JOINTS_0" else 5126,
            {
                "POSITION": "VEC3",
                "NORMAL": "VEC3",
                "TEXCOORD_0": "VEC2",
                "COLOR_0": "VEC4",
                "JOINTS_0": "VEC4",
                "WEIGHTS_0": "VEC4",
            }[k],
            with_bounds=k == "POSITION",
        )
        for k, v in A.items()
    }
    I = append(j, buf, np.concatenate(I).astype("<u4"), 5125, "SCALAR")
    j["meshes"].append({"primitives": [{"attributes": at, "indices": I, "material": mi, "mode": 4}]})
    host |= {"mesh": len(j["meshes"]) - 1, "skin": 0}
    print("   draws", sum("mesh" in n for n in j["nodes"]), "verts", base_, "atlas cells free", int(free.sum()))
    return j, bytes(buf), spans
