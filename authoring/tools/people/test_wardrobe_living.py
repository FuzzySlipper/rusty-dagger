"""What a living skin goes by: where each point is at rest, where a tongue of flame has its root, and how hot each place is. And the
strange stuffs such bodies are made of: many skins sewn together, crystal cut flat, a mask in place of a head."""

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
import mask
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
            living.alive(j, buf, [("Character", 0, 3, None), ("garment.flame.0", 3, 6, None)], {"heat": [dict(heat=0.25, rough=0)], "cold": "boots"}, 3)

        place = read(j, bytes(buf), a["COLOR_0"])
        np.testing.assert_allclose((place[:3, :3] - 0.5) * living.BOX, P[:3], atol=1e-6)
        np.testing.assert_allclose(place[:, 3], [0, 0, 0, 1, 1, 1])
        np.testing.assert_allclose(place[3:], root[3:])
        v = j["bufferViews"][j["images"][0]["bufferView"]]
        sheet = np.asarray(Image.open(io.BytesIO(bytes(buf[v["byteOffset"] : v["byteOffset"] + v["byteLength"]]))))
        self.assertEqual((90, 40, 20), tuple(sheet[10, 5, :3]))
        self.assertAlmostEqual(0.25, sheet[10, 5, 3] / 255, delta=0.01)
        self.assertEqual(255, sheet[20, 60, 3])

    def test_a_cut_figure_is_flat_from_edge_to_edge(self):
        q = ball(0.3)
        cut = living.Cut([q], 0.15, lambda q, part: np.zeros(len(q["P"])), 3)
        a, _, far = cut.cells.near(q["P"], q["N"])
        inside = far > 0.03
        out = lambda P: np.abs(((P - cut.mid[a]) * cut.way[a]).sum(1))[inside].mean()
        flat = cut.flat(q)
        self.assertLess(out(flat["P"]), 0.25 * out(q["P"]))
        self.assertLess(np.linalg.norm(flat["P"] - q["P"], axis=1).max(), 0.0145)

    def test_each_piece_of_patchwork_is_of_one_skin_and_sewn_to_the_next(self):
        q = ball(0.3)
        skins = [["#a96630", 0.5], ["#4c6126", 0.5]]
        plain = lambda p, n: np.full((len(p), 3), 0.5)
        # an open bowl, for its rim is a hem
        rim = q["I"][(q["P"][q["I"]][..., 1] > 0).all(1)]
        sewn = living.patchwork([q | {"I": rim}], dict(size=0.12, skins=skins, thread="#ffffff"), plain, 3)
        c = sewn(q["P"], q["N"])
        a = living.Cells([q | {"I": rim}], lambda q: np.full(len(q["P"]), 0.12), 3)
        _, _, far = a.near(q["P"], q["N"])
        middle = (far > 0.04) & (q["P"][:, 1] > 0.05)
        green = c[middle, 1] > c[middle, 0]
        self.assertTrue(0 < green.sum() < middle.sum())
        # a seam wanders, and is the black there is
        black = c.sum(1) < 0.3 * c[middle].sum(1).mean()
        self.assertGreater(black[far < 0.01].mean(), 3 * black[middle].mean())

    def test_a_blade_runs_from_the_fist_past_the_index_finger(self):
        part = mock.Mock()
        JW = np.zeros((1, 4), int), np.array([[1.0, 0, 0, 0]])
        living.blade(part, np.array([1.0, 1, 1]), np.eye(3), dict(long=0.6, wide=0.07), JW, 3)
        P = np.concatenate([c[0][1] for c in part.add.call_args_list]) - 1
        self.assertAlmostEqual(0.55, np.linalg.norm(P, axis=1).max(), delta=0.02)
        self.assertGreater(P[np.linalg.norm(P, axis=1).argmax()][2], 0.4)

    def test_a_mask_is_hollow_at_its_eyes_and_goes_down_to_the_neck(self):
        for kind, eye in (("skull", [0.030, -0.006, 0.084]), ("beak", [0.032, 0.008, 0.088])):
            head = mask.KINDS[kind](np.array([0, -0.15, -0.03]), 0.06)
            for side in (1, -1):
                self.assertGreater(head.form(np.array([eye]) * [side, 1, 1])[0], 0, kind)
            self.assertLess(head.form(np.array([[0, -0.15, -0.03], [0, 0.04, 0]])).max(), 0, kind)


def ball(r):
    u, v = np.meshgrid(np.linspace(0, 2 * np.pi, 121)[:-1], np.linspace(0.05, np.pi - 0.05, 60))
    N = np.stack([np.sin(v) * np.cos(u), np.cos(v), np.sin(v) * np.sin(u)], -1).reshape(-1, 3)
    a = (np.arange(59)[:, None] * 120 + np.arange(120)).ravel()
    b = (np.arange(59)[:, None] * 120 + (np.arange(120) + 1) % 120).ravel()
    return dict(P=r * N, N=N, I=np.concatenate([np.stack([a, b, a + 120], 1), np.stack([b, b + 120, a + 120], 1)]))


if __name__ == "__main__":
    unittest.main()
