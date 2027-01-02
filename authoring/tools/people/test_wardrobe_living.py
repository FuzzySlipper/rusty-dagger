"""What a living skin goes by: where each point is at rest, where a tongue of flame has its root, and how hot each place is."""

import io
import os
import sys
import unittest
from pathlib import Path
from unittest import mock

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).with_name("wardrobe") / "finish"))
os.environ.setdefault("WARDROBE_CLIPS", "")
import living
from glb import append, read

JOINTS = ["pelvis", "head"]
AT = {"pelvis": np.array([0.0, 1, 0]), "head": np.array([0.0, 2, 0])}
NODES = [{"name": "pelvis", "children": [1]}, {"name": "head"}]


class LivingTests(unittest.TestCase):
    def test_every_point_of_a_tongue_is_given_the_place_of_its_own_root(self):
        # two tongues, each a strip from its root to a tip
        roots = np.array([[0.1, 1, 0], [-0.3, 1.5, 0]])
        P = np.concatenate([r + [[-0.01, 0, 0], [0.01, 0, 0], [0, 0.2, 0.05]] for r in roots])
        tufts = dict(P=P, I=np.arange(6).reshape(2, 3), uv=np.array([[0, 0], [1, 0], [0.5, 1]] * 2))
        fig, coat = mock.Mock(), mock.Mock()
        with mock.patch.object(living.fur, "tufts", return_value=tufts):
            living.tongues(fig, [dict(P=P, N=P)], coat, 1)
        name, given = fig.add.call_args[0][:2]
        self.assertEqual("garment.flame.0", name)
        np.testing.assert_allclose((given["C"] - 0.5) * living.BOX, np.repeat(roots, 3, 0), atol=1e-9)

    def test_the_rest_place_is_the_colour_and_the_heat_is_the_alpha(self):
        j = {"bufferViews": [], "accessors": [], "nodes": NODES, "skins": [{"joints": [0, 1]}]}
        buf, file = bytearray(), io.BytesIO()
        Image.new("RGB", (64, 64), (90, 40, 20)).save(file, "PNG")
        j["bufferViews"].append({"buffer": 0, "byteOffset": 0, "byteLength": len(file.getvalue())})
        buf += file.getvalue() + b"\0" * (-len(file.getvalue()) % 4)
        j |= {
            "images": [{"bufferView": 0}],
            "textures": [{"source": 0}],
            "materials": [{"name": "packed", "pbrMetallicRoughness": {"baseColorTexture": {"index": 0}}}],
        }
        # the head's triangle on the left half of the sheet, a flame's on the right
        P = np.array([[0, 2, 0], [0.1, 2, 0], [0, 2.1, 0], [0, 2.2, 0], [0.1, 2.2, 0], [0, 2.4, 0]], "<f4")
        uv = np.array([[0, 0], [0.45, 0], [0, 1], [0.55, 0], [1, 0], [1, 1]], "<f4")
        root = np.tile(np.array([0.5, 0.9, 0.5, 1], "<f4"), (6, 1))
        a = {
            "POSITION": append(j, buf, P, 5126, "VEC3"),
            "NORMAL": append(j, buf, np.tile(np.array([0, 0, 1], "<f4"), (6, 1)), 5126, "VEC3"),
            "TEXCOORD_0": append(j, buf, uv, 5126, "VEC2"),
            "COLOR_0": append(j, buf, root, 5126, "VEC4"),
            "JOINTS_0": append(j, buf, np.tile(np.array([1, 0, 0, 0], "<u2"), (6, 1)), 5123, "VEC4"),
            "WEIGHTS_0": append(j, buf, np.tile(np.array([1, 0, 0, 0], "<f4"), (6, 1)), 5126, "VEC4"),
        }
        j["meshes"] = [{"primitives": [{"attributes": a, "indices": append(j, buf, np.arange(6, dtype="<u4"), 5125, "SCALAR"), "material": 0}]}]

        with mock.patch.object(living, "Body", return_value=mock.Mock(at=AT)):
            living.alive(j, buf, [("Character", 0, 3, None), ("garment.flame.0", 3, 6, None)], [dict(heat=0.25, rough=0)], 3)

        place = read(j, bytes(buf), a["COLOR_0"])
        np.testing.assert_allclose((place[:3, :3] - 0.5) * living.BOX, P[:3], atol=1e-6)
        np.testing.assert_allclose(place[:, 3], [0, 0, 0, 1, 1, 1])
        np.testing.assert_allclose(place[3:], root[3:])
        v = j["bufferViews"][j["images"][0]["bufferView"]]
        sheet = np.asarray(Image.open(io.BytesIO(bytes(buf[v["byteOffset"] : v["byteOffset"] + v["byteLength"]]))))
        self.assertEqual((90, 40, 20), tuple(sheet[10, 5, :3]))
        self.assertAlmostEqual(0.25, sheet[10, 5, 3] / 255, delta=0.01)
        self.assertEqual(255, sheet[20, 60, 3])


if __name__ == "__main__":
    unittest.main()
