"""What a living skin goes by: where each point is at rest, where a tongue of flame has its root, and how hot each place is. And the
strange stuffs such bodies are made of: many skins sewn together, scales, crystal cut flat, another head in place of a person's."""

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
import arms
import fiend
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

    def alive(self, spans, o, colours):
        """two triangles of a packed figure, one on either half of a sheet of one colour: the file, its points' colours and places on
        the sheet, and the sheet itself, as they are given to the shader"""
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
        a = {
            "POSITION": append(j, buf, P, 5126, "VEC3"),
            "NORMAL": append(j, buf, np.tile(np.array([0, 0, 1], "<f4"), (6, 1)), 5126, "VEC3"),
            "TEXCOORD_0": append(j, buf, uv, 5126, "VEC2"),
            "COLOR_0": append(j, buf, np.array(colours, "<f4"), 5126, "VEC4"),
            "JOINTS_0": append(j, buf, np.tile(np.array([1, 0, 0, 0], "<u2"), (6, 1)), 5123, "VEC4"),
            "WEIGHTS_0": append(j, buf, np.tile(np.array([1, 0, 0, 0], "<f4"), (6, 1)), 5126, "VEC4"),
        }
        j["meshes"] = [{"primitives": [{"attributes": a, "indices": append(j, buf, np.arange(6, dtype="<u4"), 5125, "SCALAR"), "material": 0}]}]

        with mock.patch.object(living, "Body", return_value=mock.Mock(at=AT)):
            living.alive(j, buf, spans, o, 3)
        v = j["bufferViews"][j["images"][0]["bufferView"]]
        sheet = np.asarray(Image.open(io.BytesIO(bytes(buf[v["byteOffset"] : v["byteOffset"] + v["byteLength"]]))))
        return P, read(j, bytes(buf), a["COLOR_0"]), read(j, bytes(buf), a["TEXCOORD_0"]), sheet

    def test_the_rest_place_is_the_colour_and_the_heat_is_the_alpha(self):
        root = np.tile([0.5, 0.9, 0.5, 1], (6, 1))
        P, place, _, sheet = self.alive([("Character", 0, 3, None), ("garment.flame.0", 3, 6, None)], {"heat": [dict(heat=0.25, rough=0)]}, root)

        np.testing.assert_allclose((place[:3, :3] - 0.5) * living.BOX, P[:3], atol=1e-6)
        np.testing.assert_allclose(place[:, 3], [0, 0, 0, 1, 1, 1])
        np.testing.assert_allclose(place[3:], root[3:], atol=1e-6)
        self.assertEqual((90, 40, 20), tuple(sheet[10, 5, :3]))
        self.assertAlmostEqual(0.25, sheet[10, 5, 3] / 255, delta=0.01)
        self.assertEqual(255, sheet[20, 60, 3])

    def test_only_what_is_worn_over_a_skin_has_none_of_it(self):
        spans = [("Character", 0, 3, None), ("garment.plate.cuirass", 3, 6, None)]
        *_, sheet = self.alive(spans, {"heat": [dict(heat=0, rough=0)], "parts": {"plate": 0}}, np.ones((6, 4)))
        # a place of the skin itself is never so cold that the shader takes it for cloth
        self.assertGreater(sheet[10, 5, 3], 8)
        self.assertEqual(0, sheet[20, 60, 3])

        *_, sheet = self.alive(spans, {"heat": [dict(heat=0, rough=0)], "parts": {"plate": 0.5}}, np.ones((6, 4)))
        self.assertAlmostEqual(0.5, sheet[20, 60, 3] / 255, delta=0.01)

    def test_a_weapons_own_colours_go_on_the_sheet(self):
        # its points' colours are linear, and give way to where they rest
        own = [[0.2, 0.1, 0.05, 1]] * 3
        spans = [("Character", 0, 3, None), ("weapon", 3, 6, (0.5, 0.0, 0.5))]
        P, place, uv, sheet = self.alive(spans, {"heat": [dict(heat=0.25, rough=0)], "parts": {"weapon": 0}}, [[1, 1, 1, 1]] * 3 + own)
        np.testing.assert_allclose((place[3:, :3] - 0.5) * living.BOX, P[3:], atol=1e-6)
        x, y = (uv[4] * 64).astype(int)
        np.testing.assert_allclose(sheet[y, x, :3] / 255, living.srgb(np.array(own[0][:3])), atol=0.04)
        self.assertEqual((90, 40, 20), tuple(sheet[10, 5, :3]))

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

    def test_scales_are_darkest_between_them_and_pale_only_on_the_belly(self):
        q = ball(0.15)
        plain = lambda p, n: np.full((len(p), 3), [0.2, 0.4, 0.1])
        at = {"pelvis": np.array([0, -0.2, 0]), "head": np.array([0, 0.3, 0])}
        none = lambda q, part: np.zeros(len(q["P"]))
        c = living.scaled([q], dict(size=0.04, pale="#c0b060"), plain, none, at, 3)(q["P"], q["N"])
        far = living.Cells([q], lambda q: np.full(len(q["P"]), 0.04), 3).near(q["P"], q["N"])[2]
        behind = q["N"][:, 2] < 0
        self.assertLess(c[behind & (far < 0.002)].mean(), 0.8 * c[behind & (far > 0.015)].mean())
        green = c[:, 1] / c[:, 0]
        self.assertAlmostEqual(2, np.median(green[behind]), delta=0.01)
        self.assertLess(np.median(green[q["N"][:, 2] > 0.9]), 1.3)

    def test_a_burning_sword_gives_back_only_its_blade(self):
        part = mock.Mock()
        JW = np.zeros((1, 4), int), np.array([[1.0, 0, 0, 0]])
        q = arms.brand(part, np.array([1.0, 1, 1]), np.eye(3), dict(long=0.8, wide=0.1), JW, 3)
        far = (q["P"] - 1) @ living.unit(np.array(arms.POINTS))
        self.assertAlmostEqual(0.855, far.max(), delta=0.01)
        self.assertGreater(far.min(), 0.04)
        out = np.cross(q["P"][q["I"][:, 1]] - q["P"][q["I"][:, 0]], q["P"][q["I"][:, 2]] - q["P"][q["I"][:, 0]])
        volume = ((q["P"][q["I"][:, 0]] - 1) * out).sum() / 6
        self.assertGreater(volume, 0)

    def test_a_demon_and_a_crocodile_have_a_mouth_to_put_teeth_in_and_eyes_that_see(self):
        for kind, make in fiend.KINDS.items():
            head = make(np.array([0, -0.15, -0.03]), 0.06)
            grown = head.teeth()
            self.assertEqual(0, len(grown) % 2, kind)
            roots = np.array([root for root, *_ in grown])
            self.assertLess(np.abs(head.whole(np.abs(roots) * [1, 0, 1] + roots * [0, 1, 0])).max(), 0.02, kind)
            # nothing lies before the eye
            front = head.lids + [[0, 0, head.eye + 0.004]]
            self.assertGreater(head.form(front)[0], 0, kind)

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
