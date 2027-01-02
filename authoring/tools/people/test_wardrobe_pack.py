"""Packed on one sheet, a part keeps to its own colours at its very edge, however far off it is seen."""

import io
import sys
import unittest
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).with_name("wardrobe") / "finish"))
import pack
from glb import append, read


class PackTests(unittest.TestCase):
    def test_a_seam_shows_nothing_of_the_neighbour(self):
        j = {k: [] for k in ("bufferViews", "accessors", "images", "textures", "materials", "nodes", "meshes")}
        j |= {"scenes": [{"nodes": [0]}]}
        buf = bytearray()
        for name, colour in (("garment.shirt", (0, 160, 0)), ("garment.plate", (255, 255, 255))):
            file = io.BytesIO()
            Image.new("RGB", (1024, 1024), colour).save(file, "PNG")
            j["bufferViews"].append({"buffer": 0, "byteOffset": len(buf), "byteLength": len(file.getvalue())})
            buf += file.getvalue() + b"\0" * (-len(file.getvalue()) % 4)
            n = len(j["images"])
            j["images"].append({"bufferView": len(j["bufferViews"]) - 1, "mimeType": "image/png"})
            j["textures"].append({"source": n})
            j["materials"].append({"pbrMetallicRoughness": {"baseColorTexture": {"index": n}}})
            floats = {
                "POSITION": ([[0, 0, 0], [1, 0, 0], [0, 1, 0]], "VEC3"),
                "NORMAL": ([[0, 0, 1]] * 3, "VEC3"),
                "TEXCOORD_0": ([[0, 0], [1, 0], [0, 1]], "VEC2"),
                "WEIGHTS_0": ([[1, 0, 0, 0]] * 3, "VEC4"),
            }
            attributes = {k: append(j, buf, np.array(v, "<f4"), 5126, kind) for k, (v, kind) in floats.items()}
            attributes["JOINTS_0"] = append(j, buf, np.zeros((3, 4), "<u2"), 5123, "VEC4")
            indices = append(j, buf, np.array([0, 1, 2], "<u4"), 5125, "SCALAR")
            j["meshes"].append({"primitives": [{"attributes": attributes, "indices": indices, "material": n}]})
            j["nodes"].append({"name": name, "mesh": n, "skin": 0})
        j["skins"] = [{"joints": [0]}]
        j, b, _ = pack.pack(j, bytes(buf))
        mesh = next(p for m in j["meshes"] for p in m["primitives"] if j["materials"][p["material"]].get("name") == "packed")
        at = read(j, b, mesh["attributes"]["TEXCOORD_0"])[:3]
        view = j["bufferViews"][
            j["images"][j["textures"][j["materials"][mesh["material"]]["pbrMetallicRoughness"]["baseColorTexture"]["index"]]["source"]]["bufferView"]
        ]
        sheet = Image.open(io.BytesIO(b[view["byteOffset"] :][: view["byteLength"]]))
        afar = np.asarray(sheet.resize((256, 256), Image.BOX))
        for u, v in at:
            np.testing.assert_array_equal(afar[int(v * 256), int(u * 256)], [0, 160, 0])


if __name__ == "__main__":
    unittest.main()
