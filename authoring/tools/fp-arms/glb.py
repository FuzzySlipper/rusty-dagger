"""Binary glTF read, sampled and written with numpy alone, for the arms' build and checks."""
import json
import struct

import numpy as np

KINDS = {5120: np.int8, 5121: np.uint8, 5122: np.int16, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
WIDTHS = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}


def read(path):
    data = open(path, "rb").read()
    size = struct.unpack_from("<I", data, 12)[0]
    return json.loads(data[20:20 + size]), data[28 + size:]


def write(path, doc, blob):
    blob = bytes(blob) + b"\0" * (-len(blob) % 4)
    doc["buffers"] = [{"byteLength": len(blob)}]
    text = json.dumps(doc, separators=(",", ":")).encode()
    text += b" " * (-len(text) % 4)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(b"glTF" + struct.pack("<II", 2, 28 + len(text) + len(blob)) + struct.pack("<I", len(text)) + b"JSON" + text
                     + struct.pack("<I", len(blob)) + b"BIN\0" + blob)


def values(doc, blob, index):
    """Accessor `index` as rows; whole numbers marked normalized come back as 0 to 1."""
    accessor = doc["accessors"][index]
    view = doc["bufferViews"][accessor["bufferView"]]
    kind, width, count = KINDS[accessor["componentType"]], WIDTHS[accessor["type"]], accessor["count"]
    start = view.get("byteOffset", 0) + accessor.get("byteOffset", 0)
    size = np.dtype(kind).itemsize
    stride = view.get("byteStride", size * width)
    raw = np.frombuffer(blob, np.uint8, stride * (count - 1) + size * width, start)
    rows = np.lib.stride_tricks.as_strided(raw, (count, size * width), (stride, 1)).copy()
    found = rows.view(kind).reshape(count, width)
    return found / np.iinfo(kind).max if accessor.get("normalized") else found


class Builder:
    """Gathers accessors into one buffer."""

    def __init__(self):
        self.blob, self.views, self.accessors, self.tracks = bytearray(), [], [], {}

    def view(self, data):
        self.blob += b"\0" * (-len(self.blob) % 4)
        self.views.append({"buffer": 0, "byteOffset": len(self.blob), "byteLength": len(data)})
        self.blob += data
        return len(self.views) - 1

    def add(self, array, kind, bounds=False):
        array = np.ascontiguousarray(array)
        accessor = {"bufferView": self.view(array.tobytes()), "count": len(array), "type": kind,
                    "componentType": next(code for code, dtype in KINDS.items() if dtype == array.dtype.type)}
        if bounds:
            rows = array.reshape(len(array), -1)
            accessor |= {"min": rows.min(axis=0).tolist(), "max": rows.max(axis=0).tolist()}
        self.accessors.append(accessor)
        return len(self.accessors) - 1

    def track(self, rows, kind, bounds=False):
        """A clip's times or turns, kept once however many clips have the same: a hand on one weapon is the same in most of them."""
        rows = np.ascontiguousarray(rows, dtype=np.float32).round(5) + 0
        key = kind, rows.tobytes()
        if key not in self.tracks:
            self.tracks[key] = self.add(rows, kind, bounds)
        return self.tracks[key]


def turn_of(q):
    """Quaternions (..., x y z w) as rotation matrices."""
    x, y, z, w = np.moveaxis(np.asarray(q, dtype=np.float64), -1, 0)
    return np.stack([np.stack([1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)], -1),
                     np.stack([2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)], -1),
                     np.stack([2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)], -1)], -2)


def quaternion_of(m):
    """One rotation matrix as x, y, z, w."""
    k = np.array([[m[0, 0] - m[1, 1] - m[2, 2], 0, 0, 0], [m[0, 1] + m[1, 0], m[1, 1] - m[0, 0] - m[2, 2], 0, 0],
                  [m[0, 2] + m[2, 0], m[1, 2] + m[2, 1], m[2, 2] - m[0, 0] - m[1, 1], 0],
                  [m[2, 1] - m[1, 2], m[0, 2] - m[2, 0], m[1, 0] - m[0, 1], m[0, 0] + m[1, 1] + m[2, 2]]])
    q = np.linalg.eigh(k / 3)[1][:, -1]
    return q if q[3] >= 0 else -q


def rest_turns(doc, blob):
    """Each joint's turn in the bind pose, by node."""
    found = {}
    for skin in doc.get("skins", []):
        binds = values(doc, blob, skin["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1).astype(np.float64)
        for joint, m in zip(skin["joints"], binds):
            turn = m[:3, :3].T
            found[joint] = turn / np.linalg.norm(turn, axis=0)
    return found


class Clips:
    """
    A GLB's nodes and clips, sampled where asked. A joint's matrices turn from its bind pose, not from its own axes: every
    joint is unturned at rest, whatever axes its skeleton gives it (UE5's point down the bone).
    """

    def __init__(self, path):
        self.doc, self.blob = read(path)
        nodes = self.doc["nodes"]
        self.names = [n.get("name", str(i)) for i, n in enumerate(nodes)]
        self.parent = {c: i for i, n in enumerate(nodes) for c in n.get("children", [])}
        self.parent_of = {self.names[c]: self.names[p] for c, p in self.parent.items()}
        self.clips = {a["name"]: a for a in self.doc.get("animations", [])}
        self.rest = rest_turns(self.doc, self.blob)
        self.tracks = {}

    def length(self, clip):
        return max(self.doc["accessors"][s["input"]]["max"][0] for s in self.clips[clip]["samplers"])

    def _tracks(self, clip):
        if clip not in self.tracks:
            animation = self.clips[clip]
            self.tracks[clip] = {}
            for channel in animation["channels"]:
                sampler = animation["samplers"][channel["sampler"]]
                self.tracks[clip][channel["target"]["node"], channel["target"]["path"]] = (
                    values(self.doc, self.blob, sampler["input"])[:, 0].astype(np.float64), values(self.doc, self.blob, sampler["output"]).astype(np.float64))
        return self.tracks[clip]

    def local(self, clip, node, path, times):
        default = self.doc["nodes"][node].get(path, {"translation": (0, 0, 0), "rotation": (0, 0, 0, 1), "scale": (1, 1, 1)}[path])
        track = self._tracks(clip).get((node, path)) if clip else None
        if track is None:
            return np.tile(np.asarray(default, dtype=np.float64), (len(times), 1))
        keys, rows = track
        if len(keys) == 1:
            return np.tile(rows, (len(times), 1))
        at = np.clip(np.searchsorted(keys, times, side="right") - 1, 0, len(keys) - 2)
        share = np.clip((times - keys[at]) / np.maximum(keys[at + 1] - keys[at], 1e-9), 0, 1)[:, None]
        a, b = rows[at], rows[at + 1]
        if path != "rotation":
            return a + (b - a) * share
        dot = (a * b).sum(axis=1, keepdims=True)
        b, dot = np.where(dot < 0, -b, b), np.minimum(np.abs(dot), 1)
        angle = np.arccos(dot)
        near = angle < 1e-4
        sine = np.where(near, 1, np.sin(angle))
        q = np.where(near, a + (b - a) * share, (np.sin((1 - share) * angle) * a + np.sin(share * angle) * b) / sine)
        return q / np.linalg.norm(q, axis=1, keepdims=True)

    def world(self, clip, times):
        """Every named node's matrices (times, 4, 4) at `times` seconds into `clip`, or at rest with no clip."""
        times = np.atleast_1d(np.asarray(times, dtype=np.float64))
        found = {}

        def place(node):
            if node not in found:
                m = np.tile(np.eye(4), (len(times), 1, 1))
                m[:, :3, :3] = turn_of(self.local(clip, node, "rotation", times)) * self.local(clip, node, "scale", times)[:, None, :]
                m[:, :3, 3] = self.local(clip, node, "translation", times)
                found[node] = place(self.parent[node]) @ m if node in self.parent else m
            return found[node]

        def unturned(node):
            m = place(node)
            if node in self.rest:
                m = m.copy()
                m[:, :3, :3] = m[:, :3, :3] @ self.rest[node].T
            return m

        return {name: unturned(i) for i, name in enumerate(self.names)}


# How far a dropped key may be from a straight blend of those kept: about a twentieth of a degree, and a twentieth of a millimetre.
CLOSE = {"rotation": 4e-4, "translation": 5e-5, "scale": 1e-4}


def kept(times, rows, path):
    """Which of a track's keys a straight blend between the others can't give: one alone for a track that never moves."""
    close = CLOSE[path]
    if np.abs(rows - rows[0]).max() < close:
        return [0]
    found, stack = {0, len(rows) - 1}, [(0, len(rows) - 1)]
    while stack:
        a, b = stack.pop()
        if b - a < 2:
            continue
        share = ((times[a + 1:b] - times[a]) / (times[b] - times[a]))[:, None]
        off = np.linalg.norm(rows[a + 1:b] - rows[a] - (rows[b] - rows[a]) * share, axis=1)
        if off.max() > close:
            middle = a + 1 + int(off.argmax())
            found.add(middle)
            stack += [(a, middle), (middle, b)]
    return sorted(found)


def thinned(path):
    """Drops the keys a clip pack can do without, and anything no clip uses, in place."""
    doc, blob = read(path)
    if doc.get("meshes") or doc.get("images"):
        raise SystemExit(f"{path}: only a clip pack is thinned")
    builder = Builder()
    copied = {skin["inverseBindMatrices"]: builder.add(values(doc, blob, skin["inverseBindMatrices"]), "MAT4") for skin in doc.get("skins", [])}
    for clip in doc["animations"]:
        for channel in clip["channels"]:
            sampler = clip["samplers"][channel["sampler"]]
            times, rows = values(doc, blob, sampler["input"])[:, 0], values(doc, blob, sampler["output"]).astype(np.float64)
            if channel["target"]["path"] == "rotation":
                for k in range(1, len(rows)):
                    rows[k] *= 1 if rows[k] @ rows[k - 1] >= 0 else -1
            keep = kept(times.astype(np.float64), rows, channel["target"]["path"])
            when = tuple(keep), sampler["input"]
            if when not in copied:
                copied[when] = builder.track(times[keep, None], "SCALAR", bounds=True)
            sampler["input"], sampler["output"] = copied[when], builder.track(rows[keep], doc["accessors"][sampler["output"]]["type"])
    for skin in doc.get("skins", []):
        skin["inverseBindMatrices"] = copied[skin["inverseBindMatrices"]]
    doc["bufferViews"], doc["accessors"] = builder.views, builder.accessors
    write(path, doc, builder.blob)


def resized(source, out, size, about):
    """Writes a skinned GLB and its clips at `size` times their size, grown about a point."""
    doc, blob = read(source)
    about = np.asarray(about, dtype=np.float64)
    joints = {j for skin in doc.get("skins", []) for j in skin["joints"]}
    # A joint under a plain node (an armature) is as much a root as one under nothing.
    parent = {c for j in joints for c in doc["nodes"][j].get("children", [])}
    move = lambda rows, root: (rows - about) * size + about if root else rows * size
    placed, binds, moved = set(), set(), {}
    for mesh in doc.get("meshes", []):
        placed |= {p["attributes"]["POSITION"] for p in mesh["primitives"]}
    for skin in doc.get("skins", []):
        binds.add(skin["inverseBindMatrices"])
    for index in joints:
        node = doc["nodes"][index]
        node["translation"] = move(np.array(node.get("translation", (0, 0, 0))), index not in parent).tolist()
    for clip in doc.get("animations", []):
        for channel in clip["channels"]:
            if channel["target"]["path"] == "translation" and channel["target"]["node"] in joints:
                moved[clip["samplers"][channel["sampler"]]["output"]] = channel["target"]["node"] not in parent
    builder = Builder()
    images = {i["bufferView"]: i for i in doc.get("images", []) if "bufferView" in i}
    for index, accessor in enumerate(doc["accessors"]):
        rows = values(doc, blob, index)
        if accessor.get("normalized"):
            raise SystemExit(f"{source}: accessor {index} is normalized, which resizing would lose")
        if index in placed or index in moved:
            rows = move(rows, moved.get(index, True)).astype(np.float32)
        elif index in binds:
            rest = np.linalg.inv(rows.reshape(-1, 4, 4).transpose(0, 2, 1).astype(np.float64))
            rest[:, :3, 3] = move(rest[:, :3, 3], True)
            rows = np.linalg.inv(rest).transpose(0, 2, 1).reshape(-1, 16).astype(np.float32)
        builder.add(rows, accessor["type"], bounds="min" in accessor)
    for index, image in images.items():
        view = doc["bufferViews"][index]
        start = view.get("byteOffset", 0)
        image["bufferView"] = builder.view(blob[start:start + view["byteLength"]])
    doc["bufferViews"], doc["accessors"] = builder.views, builder.accessors
    write(out, doc, builder.blob)


def carrying(source, out, model, joint, at, turn, size):
    """Writes a GLB whose joint carries another GLB's meshes, as the game seats a shield on a hand."""
    doc, blob = read(source)
    other, data = read(model)
    builder = Builder()
    builder.blob, builder.views, builder.accessors = bytearray(blob), doc["bufferViews"], doc["accessors"]
    lists = {k: len(doc.setdefault(k, [])) for k in ("samplers", "images", "textures", "materials", "meshes", "nodes")}
    for image in other.get("images", []):
        view = other["bufferViews"][image["bufferView"]]
        start = view.get("byteOffset", 0)
        doc["images"].append({**image, "bufferView": builder.view(data[start:start + view["byteLength"]])})
    doc["samplers"] += other.get("samplers", [])
    doc["textures"] += [{k: v + lists[{"source": "images", "sampler": "samplers"}[k]] for k, v in t.items() if k in ("source", "sampler")} for t in other.get("textures", [])]
    for material in other.get("materials", []):
        for holder in (material, material.get("pbrMetallicRoughness", {})):
            for key, value in holder.items():
                if key.endswith("Texture"):
                    value["index"] += lists["textures"]
        doc["materials"].append(material)
    copied = {}

    def copy(index):
        if index not in copied:
            copied[index] = builder.add(values(other, data, index), other["accessors"][index]["type"], bounds="min" in other["accessors"][index])
        return copied[index]

    for mesh in other["meshes"]:
        doc["meshes"].append({"primitives": [{"attributes": {k: copy(v) for k, v in p["attributes"].items()}, "indices": copy(p["indices"]),
                                              **({"material": p["material"] + lists["materials"]} if "material" in p else {})} for p in mesh["primitives"]]})
    seat = {"name": "carried", "translation": list(at), "rotation": quaternion_of(turn).tolist(), "scale": [size] * 3,
            "children": list(range(lists["nodes"] + 1, lists["nodes"] + 1 + len(other["meshes"])))}
    doc["nodes"] += [seat, *({"mesh": lists["meshes"] + i} for i in range(len(other["meshes"])))]
    hand = next(n for n in doc["nodes"] if n.get("name") == joint)
    hand["children"] = [*hand.get("children", []), lists["nodes"]]
    write(out, {k: v for k, v in doc.items() if v != []}, builder.blob)
