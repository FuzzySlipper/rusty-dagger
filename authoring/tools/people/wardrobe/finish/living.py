"""Skins that live: the game's `living.wgsl` moves them, over any figure with a skeleton. What is made here is what it goes by: where
each point is on the figure at rest, so that what flows over the skin stays with it (of a tongue of flame, where its root is, with an
alpha of 1), and how hot each place is, which goes in the picture's alpha."""

import io
import re

import numpy as np
from PIL import Image
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components
from scipy.spatial import cKDTree

import fur
from glb import append, read
from light import Body, ease, line, noise, raster, srgb, unit
from remains import linear, spread

# the shader takes a place from a colour: metres, in a box of four about the feet
BOX = 4.0


# what a figure without clothes may still wear
GEAR = re.compile(r"garment\.(plate|strap|belt|collar)|hair\.(belt|cuffs|pelt)")


def bared(fig, closed, paint):
    """a figure with only its gear on, its skin coloured by paint(places, ways); `closed` is the surface under what it wore"""
    clothes = [n["name"] for n in fig.j["nodes"] if "mesh" in n and n["name"].startswith(("garment", "teeth", "hair")) and not GEAR.match(n["name"])]
    fig.drop(clothes)
    body = fig.part("Character")
    fig.picture("Character", coloured(body, paint, 2048))
    fig.add("garment.bone.hips", closed, coloured(closed, paint, 1024), 0.9)
    return [body, closed]


def coloured(q, paint, size):
    """a surface's picture, by what paint(places, ways) says of each of its texels"""
    at, tri, a, b = raster(q["uv"], q["I"], size)
    w = np.stack([a, b, 1 - a - b], 1)
    p, n = (np.einsum("tk,tkc->tc", w, q[k][q["I"][tri]]) for k in ("P", "N"))
    return spread(size, at, paint(p, unit(n)))


def plain(colour, seed):
    """one stuff all over, a little mottled"""
    stuff = srgb(linear(colour))
    return lambda p, n: stuff * (1 + 0.10 * noise(p * 14, seed) + 0.08 * noise(p * 60, seed + 1))[:, None]


class Cells:
    """a figure's surfaces shared out among places spread over them, each place having what is nearest to it and faces as it does"""

    def __init__(s, surfaces, size, seed):
        """`size` tells how far apart the places are about each point of a surface"""
        P, N = [], []
        for n, q in enumerate(surfaces):
            t, w = fur.planted(q["P"], q["N"], q["I"], size(q), seed + n)
            P.append(np.einsum("tk,tkc->tc", w, q["P"][q["I"][t]]))
            N.append(unit(np.einsum("tk,tkc->tc", w, q["N"][q["I"][t]])))
        s.P, s.N = np.concatenate(P), np.concatenate(N)
        s.tree = cKDTree(s.P)
        s.apart = s.tree.query(s.P, 2)[0][:, 1]

    def near(s, p, n):
        """for each place the two it is nearest to, and how much nearer the first is, in metres"""
        d, i = s.tree.query(p, min(10, len(s.P)), workers=4)
        d = d + 0.05 * (1 - np.einsum("vkc,vc->vk", s.N[i], n))
        o = np.argsort(d, 1)[:, :2]
        d, i = np.take_along_axis(d, o, 1), np.take_along_axis(i, o, 1)
        return i[:, 0], i[:, 1], d[:, 1] - d[:, 0]


class Hems:
    """the edges a surface ends at, each a loop round a limb or the waist"""

    def __init__(s, q):
        _, k = np.unique(q["P"].round(5), axis=0, return_inverse=True)
        k = k.ravel()
        P = np.zeros((k.max() + 1, 3))
        P[k] = q["P"]
        e = np.sort(k[q["I"]][:, [0, 1, 1, 2, 2, 0]].reshape(-1, 2), 1)
        e, many = np.unique(e, axis=0, return_counts=True)
        e = e[many == 1]
        count, own = connected_components(coo_matrix((np.ones(len(e)), (e[:, 0], e[:, 1])), (len(P),) * 2), False)
        on = np.unique(e)
        s.P, s.own = P[on], own[on]
        s.mid = np.stack([np.bincount(own[on], P[on, c], count) for c in range(3)], 1) / np.maximum(np.bincount(own[on], minlength=count), 1)[:, None]
        s.tree = cKDTree(s.P)

    def near(s, p):
        """how far each place is from one, and how far round that it is, in metres"""
        d, i = s.tree.query(p, 3, workers=4)
        v = p - s.mid[s.own[i[:, 0]]]
        return d.mean(1), np.arctan2(v[:, 0], v[:, 2]) * np.hypot(v[:, 0], v[:, 2]).mean()


def patchwork(surfaces, o, paint, seed):
    """skin sewn together of many: each piece in one of the `skins`, a colour and how much of the whole it takes, with a dark seam
    round it and stitches across that in `thread`"""
    cells = Cells(surfaces, lambda q: np.full(len(q["P"]), o["size"]), seed)
    hems = Hems(surfaces[-1])
    r = np.random.default_rng(seed + 5)
    dye = np.array([srgb(linear(c)) for c, _ in o["skins"]])
    much = np.array([m for _, m in o["skins"]], float)
    # the pieces beside one another are seldom of one skin
    kind = np.full(len(cells.P), -1)
    for i in r.permutation(len(kind)):
        beside = kind[cells.tree.query(cells.P[i], min(6, len(kind)))[1]]
        odds = much / much.sum() * np.where(np.isin(np.arange(len(much)), beside) & (np.arange(len(much)) > 0), 0.05, 1)
        kind[i] = r.choice(len(much), p=odds / odds.sum())
    tone = r.uniform(0.86, 1.14, (len(kind), 1))
    thread = srgb(linear(o["thread"]))

    def sewn(p, n):
        # a seam wanders
        q = p + 0.016 * np.stack([noise(p * 17, seed + k) for k in (11, 12, 13)], 1)
        a, b, far = cells.near(q, n)
        edge, round_ = hems.near(p)
        base = paint(p, n)
        c = dye[kind[a]] * tone[a] * (base / np.maximum(base.mean(0), 1e-3))
        # old hurts and the grain of the skin
        grain = noise(p * [90, 30, 90], seed + 14) * 0.10 + noise(p * 220, seed + 15) * 0.06
        pit = ease(0.30, 0.50, noise(q * 90, seed + 16) * noise(p * 31, seed + 17) * 2)
        c = c * (1 + grain - 0.25 * pit)[:, None]
        across = cells.P[b] - cells.P[a]
        across = across - n * (across * n).sum(1, keepdims=True)
        # where the next piece lies behind this one there is nothing to sew
        plain = np.linalg.norm(across, axis=1) / o["size"]
        across = unit(across + 1e-9)
        along = np.cross(n, across)
        one = np.minimum(a, b) * 7.31 + np.maximum(a, b) * 3.17
        mid = (cells.P[a] + cells.P[b]) / 2
        t = ((p - mid) * along).sum(1) * np.where(a < b, 1, -1) / 0.026 + one
        # the hem is a seam as well
        hem = 2 * edge < far
        t = np.where(hem, round_ / 0.026, t)
        far = np.where(hem, 2 * edge, far)
        sewed = np.where(hem, 1, ease(0.35, 0.6, plain))
        # puckered and sore beside the seam, and black in it
        c = c * (1 - 0.38 * ease(0.020, 0.004, far))[:, None] * (1 - ease(0.016, 0.006, far)[:, None] * [0.0, 0.22, 0.18])
        c = c * (1 - 0.88 * ease(0.0045, 0.0020, far))[:, None]
        # a stitch every so far along the seam, a little askew
        off = np.abs(t - np.round(t) + 0.12 * np.sin(np.round(t) * 12.9 + one)) * 0.026
        reach = far + 0.004 * np.sin(np.round(t) * 7.7)
        held = ease(0.0175, 0.0155, reach) * sewed
        c = c * (1 - 0.55 * held * ease(0.0052, 0.0028, off))[:, None]
        k = (held * ease(0.0027, 0.0017, off))[:, None]
        return c * (1 - k) + k * thread * (0.92 + 0.3 * (1 - off / 0.0027))[:, None].clip(0.6, 1.2)

    return sewn


def scaled(surfaces, o, paint, share, at, seed):
    """hide in scales, each darker at its edge and lit at its top, paler and broader over the belly in `pale`"""
    cells = Cells(surfaces, lambda q: o["size"] * (1 - 0.5 * np.maximum(share(q, "hands"), share(q, "feet"))), seed)
    tone = np.random.default_rng(seed + 5).uniform(0.80, 1.18, (len(cells.P), 1))
    pale = srgb(linear(o["pale"]))
    low, high = at["pelvis"][1], at["head"][1] + 0.05

    def hide(p, n):
        a, _, far = cells.near(p + 0.004 * np.stack([noise(p * 60, seed + k) for k in (1, 2, 3)], 1), n)
        wide = np.maximum(cells.apart[a], 1e-3)
        belly = ease(0.25, 0.75, n[:, 2]) * ease(0.19, 0.11, np.abs(p[:, 0])) * ease(low - 0.02, low + 0.05, p[:, 1]) * ease(high, high - 0.06, p[:, 1])
        c = paint(p, n)
        c = c * (1 - belly[:, None]) + belly[:, None] * pale * (c / np.maximum(c.mean(0), 1e-3))
        high_up = ((p - cells.P[a]) * [0, 1, 0]).sum(1) / wide
        lit = 1 + 0.45 * np.clip(high_up, -0.6, 0.6)
        edge = ease(0.24, 0.02, far / wide)
        return c * tone[a] * (lit * (1 - 0.58 * edge))[:, None]

    return hide


def weathered(surfaces, o, paint, seed):
    """old carved stone: cracked through about every `size` metres, its tops washed `pale` and its damp places grown with `lichen`"""
    cells = Cells(surfaces, lambda q: np.full(len(q["P"]), o["size"]), seed)
    pale, lichen = (srgb(linear(o[c])) for c in ("pale", "lichen"))

    def old(p, n):
        # a crack wanders, and is not open all along
        q = p + 0.022 * np.stack([noise(p * 13, seed + k) for k in (1, 2, 3)], 1) + 0.006 * np.stack([noise(p * 60, seed + k) for k in (4, 5, 6)], 1)
        _, _, far = cells.near(q, n)
        open_ = ease(-0.35, 0.05, noise(p * 9, seed + 7))
        crack = ease(0.0070, 0.0020, far) * open_
        lip = ease(0.016, 0.008, far) * open_ * (1 - crack)
        c = paint(p, n)
        grain = 0.16 * noise(p * 130, seed + 8) + 0.14 * noise(p * 38, seed + 9)
        pit = ease(0.42, 0.62, noise(p * 75, seed + 10))
        c = c * (1 + grain - 0.45 * pit)[:, None]
        top = ease(0.1, 0.9, n[:, 1] + 0.5 * noise(p * 20, seed + 11))[:, None] * 0.35
        c = c * (1 - top) + pale * top
        moss = (ease(0.18, 0.55, noise(p * 6.5, seed + 12) + 0.35 * noise(p * 50, seed + 13)) * 0.6)[:, None]
        c = c * (1 - moss) + lichen * (1 + 0.5 * grain[:, None]) * moss
        return c * (1 + 0.35 * lip - 0.85 * crack)[:, None]

    return old


class Cut:
    """a figure cut into flat faces, as crystal is"""

    def __init__(s, surfaces, size, share, seed):
        """`size` of a face, in metres, smaller on hands and feet; `share(q, part)` tells how much of each point goes with a part"""
        fine = s.fine = lambda q: np.maximum(share(q, "hands"), share(q, "feet"))
        s.cells = Cells(surfaces, lambda q: size * (1 - 0.68 * fine(q)), seed)
        P, N, own = [], [], []
        for q in surfaces:
            use = np.unique(q["I"])
            own.append(s.cells.near(q["P"][use], q["N"][use])[0])
            P.append(q["P"][use])
            N.append(q["N"][use])
        P, N, own = np.concatenate(P), np.concatenate(N), np.concatenate(own)
        many = np.maximum(np.bincount(own, minlength=len(s.cells.P)), 1)[:, None]
        mean = lambda v: np.stack([np.bincount(own, v[:, c], len(many)) for c in range(3)], 1) / many
        s.mid, s.way = mean(P), unit(mean(N) + 1e-9)
        s.seed = seed

    def flat(s, q):
        """a surface with its points brought onto the faces they belong to"""
        a, _, _ = s.cells.near(q["P"], q["N"])
        n = s.way[a]
        off = ((q["P"] - s.mid[a]) * n).sum(1)
        k = 1 - 0.85 * s.fine(q)[:, None]
        return q | dict(P=q["P"] - k * n * np.clip(0.9 * off, -0.014, 0.014)[:, None], N=unit((1.12 - k) * q["N"] + k * n))

    def paint(s, under):
        r = np.random.default_rng(s.seed + 3)
        tone = np.exp(r.normal(0, 0.15, (len(s.mid), 1))) * (1 + r.normal(0, 0.02, (len(s.mid), 3)))

        def cut(p, n):
            a, _, far = s.cells.near(p, n)
            # scored across each face, and worn white along its edges
            score = ease(0.30, 0.75, line((p * r_way[a]).sum(1) * 260, a * 3.1, s.seed + 4)) * ease(0.1, 0.5, noise(p * 20, s.seed + 5))
            c = under(p, n) * tone[a] * (1 - 0.16 * score)[:, None]
            edge = np.minimum(0.0075, 0.13 * s.cells.apart[a])
            k = (ease(edge, 0.2 * edge, far) * (0.75 + 0.25 * noise(p * 50, s.seed + 6)))[:, None]
            return c * (1 - k) + k * np.array([0.93, 0.98, 1.0])

        r_way = unit(r.normal(0, 1, (len(s.mid), 3)))
        return cut


def shards(part, grown, coat, seed, kind=0):
    """spikes of crystal that stand from the skin where a coat's patches say, as `long` and `wide` as they say"""
    r = np.random.default_rng(seed)
    for n, q in enumerate(grown):
        o = coat.look(q["P"], q["N"], coat.share(q))
        with np.errstate(divide="ignore"):
            room = o["wide"] * 1.15 / np.sqrt(o["dense"] * np.maximum(1 - o["bare"], 0) * (o["long"] > 0.03))
        t, w = fur.planted(q["P"], q["N"], q["I"], np.where(o["bare"] > 0.6, np.inf, room), seed + n)
        if not len(t):
            continue
        at = lambda v: np.einsum("tk,tk...->t...", w, v[q["I"][t]])
        p, out, way, long, wide, lift = (at(v) for v in (q["P"], q["N"], coat.led(q["N"], q), o["long"], o["wide"], o["lift"]))
        way = unit(unit(out) * lift[:, None] + unit(way + 1e-9) * (1 - lift)[:, None] + r.normal(0, 0.10, (len(t), 3)))
        best = q["I"][t, w.argmax(1)]
        for i in range(len(t)):
            k = r.choice([0.45, 0.7, 1.0, 1.2], p=[0.25, 0.3, 0.3, 0.15])
            shard(part, kind, p[i] - 0.25 * wide[i] * out[i], way[i], long[i] * k, 0.30 * wide[i] * k**0.5, (q["J"][best[i]][None], q["W"][best[i]][None]), r)


def shard(part, kind, root, way, long, thick, JW, r):
    """one crystal: five flat sides, a shoulder below its point"""
    side = unit(np.cross(way, [0.3, 1, 0.2]))
    up = np.cross(way, side)
    turn = r.uniform(0, 2 * np.pi) + np.linspace(0, 2 * np.pi, 6)[:-1] + r.normal(0, 0.16, 5)
    ring = np.cos(turn)[:, None] * side + np.sin(turn)[:, None] * up
    rows = [(0.0, 1.0), (r.uniform(0.32, 0.55), 0.86)]
    R = np.array([root + way * long * h + ring * thick * f for h, f in rows])
    tip = root + way * long + side * thick * r.normal(0, 0.3)
    for a in range(5):
        b = (a + 1) % 5
        P = np.array([R[0, a], R[0, b], R[1, b], R[1, a], tip])
        I = np.array([[0, 1, 2], [0, 2, 3], [3, 2, 4]])
        wide = np.linalg.norm(P[1] - P[0])
        flat = np.array([[0, 0], [wide, 0], [wide, rows[1][0] * long], [0, rows[1][0] * long], [wide / 2, long]])
        st = np.array([[0, 0], [0, 1], [rows[1][0], 1], [rows[1][0], 0], [1, 0.5]])
        face = np.cross(P[1] - P[0], P[2] - P[0])
        if face @ (ring[a] + ring[b]) < 0:
            I = I[:, ::-1]
            face = -face
        part.add(kind, P, I, flat, st, (np.repeat(JW[0], 5, 0), np.repeat(JW[1], 5, 0)), np.tile(unit(face), (5, 1)))


def blade(part, at, hand, o, JW, seed):
    """a long crystal held in a fist as a sword is, with splinters of itself about its root"""
    r = np.random.default_rng(seed)
    for long, thick, aside, palm in ((1, 1, 0, 0), (0.50, 0.75, 0.16, 0.05), (0.36, 0.65, -0.14, 0.10), (0.24, 0.6, 0.05, -0.22)):
        way = unit(hand @ [0.47 + aside, 0.12 + palm, 0.87])
        shard(part, 0, at - 0.05 * way, way, o["long"] * long, 0.5 * o["wide"] * thick, JW, r)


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


def alive(j, buf, spans, o, seed):
    """gives a packed figure what the living skin goes by; `spans` are its parts, as `pack` put them
    together; the skin's `heat` is patches that say how hot each place is, and `parts` how hot those are whose names it gives: nothing
    of the skin shows in one at 0, which is worn over it"""
    p = next(p for m in j["meshes"] for p in m["primitives"] if j["materials"][p["material"]]["name"] == "packed")
    a = p["attributes"]
    get = lambda k: read(j, bytes(buf), a[k])
    P, N, uv = get("POSITION").astype(float), unit(get("NORMAL").astype(float)), get("TEXCOORD_0").astype(float)
    q = dict(J=get("JOINTS_0").astype(int), W=get("WEIGHTS_0").astype(float))
    place = np.c_[P / BOX + 0.5, np.zeros(len(P))]
    dyed = []
    for name, lo, hi, slot in spans:
        if name.startswith("garment.flame"):
            place[lo:hi] = get("COLOR_0")[lo:hi]
        if name == "weapon":
            # its points' colours go on the sheet, a column for each and down it from dark to light
            c = get("COLOR_0")[lo:hi, :3].astype(float)
            light = np.maximum(c.max(1), 1e-3)
            hue, own = np.unique((c / light[:, None] * 8).round() / 8, axis=0, return_inverse=True)
            dyed.append((*slot, hue))
            uv[lo:hi] = slot[:2] + slot[2] * (1 / 32 + 15 / 16 * np.stack([(own.ravel() + 0.5) / len(hue), light], 1))
    a["COLOR_0"] = append(j, buf, place.astype("<f4"), 5126, "VEC4")

    t = j["materials"][p["material"]]["pbrMetallicRoughness"]["baseColorTexture"]
    image = j["images"][j["textures"][t["index"]]["source"]]
    v = j["bufferViews"][image["bufferView"]]
    sheet = Image.open(io.BytesIO(bytes(buf[v["byteOffset"] : v["byteOffset"] + v["byteLength"]]))).convert("RGB")
    for x, y, s, hue in dyed:
        n = round(s * sheet.size[0])
        down = np.clip(((np.arange(n) + 0.5) / n - 1 / 32) * 16 / 15, 0, 1)[:, None, None]
        across = np.clip((((np.arange(n) + 0.5) / n - 1 / 32) * 16 / 15 * len(hue)).astype(int), 0, len(hue) - 1)
        sheet.paste(Image.fromarray((255 * srgb(hue[across][None] * down)).astype("u1")), (round(x * sheet.size[0]), round(y * sheet.size[0])))
    if dyed:
        a["TEXCOORD_0"] = append(j, buf, uv.astype("<f4"), 5126, "VEC2")
    size = sheet.size[0] // 2
    I = read(j, bytes(buf), p["indices"]).astype(int).reshape(-1, 3)
    at, tri, wa, wb = raster(uv, I, size)
    w = np.stack([wa, wb, 1 - wa - wb], 1)
    take = lambda v: np.einsum("tk,tk...->t...", w, v[I[tri]])
    joints = [j["nodes"][i].get("name") for i in j["skins"][0]["joints"]]
    where = patches(j, joints, Body(j, bytes(buf)).at, o["heat"], seed)
    heat = where.look(take(P), unit(take(N)), where.share(q, take), dict(heat=0.5))["heat"]
    full, own = np.zeros(len(P)), np.full(len(P), -1.0)
    for name, lo, hi, _ in spans:
        full[lo:hi] = name.startswith(("eye", "iris", "garment.flame"))
        own[lo:hi] = next((v for k, v in o.get("parts", {}).items() if re.search(k, name)), -1)
    own = take(own)
    heat = np.where(take(full) > 0.5, 1, np.where(own > -0.5, own, np.maximum(heat, 0.05)))
    life = (np.clip(spread(size, at, heat[:, None])[..., 0], 0, 1) * 255 + 0.5).astype("u1")
    sheet.putalpha(Image.fromarray(life).resize(sheet.size, Image.BILINEAR))
    f = io.BytesIO()
    sheet.save(f, "PNG")
    while len(buf) % 4:
        buf.append(0)
    j["bufferViews"].append({"buffer": 0, "byteOffset": len(buf), "byteLength": len(f.getvalue())})
    buf.extend(f.getvalue())
    image["bufferView"] = len(j["bufferViews"]) - 1
