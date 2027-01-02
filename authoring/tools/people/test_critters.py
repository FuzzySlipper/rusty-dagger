import os
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE / "critters"), str(HERE / "wardrobe/finish")]
os.environ.setdefault("WARDROBE_CLIPS", "/nowhere")
import body  # noqa: E402
import critter  # noqa: E402
import light  # noqa: E402
from glb import append, open_glb, write  # noqa: E402


def box(lo, hi, n=10):
    """a closed box of small triangles"""
    lo, hi = np.array(lo, float), np.array(hi, float)
    P, I = [], []
    for axis in range(3):
        for end in (0, 1):
            g = np.stack(np.meshgrid(np.linspace(0, 1, n + 1), np.linspace(0, 1, n + 1), indexing="ij"), -1).reshape(-1, 2)
            p = np.insert(g, axis, end, axis=1)
            k = np.arange((n + 1) ** 2).reshape(n + 1, n + 1) + len(P) * (n + 1) ** 2
            a, b, c, d = (v.ravel() for v in (k[:-1, :-1], k[1:, :-1], k[:-1, 1:], k[1:, 1:]))
            P.append(lo + p * (hi - lo)), I.append(np.concatenate([np.stack([a, b, c], 1), np.stack([b, d, c], 1)]))
    return np.concatenate(P), np.concatenate(I)


class Held(unittest.TestCase):
    def setUp(self):
        # a trunk along z on two thin legs that come down a hair's breadth apart
        parts = [box([-0.2, 0.5, -0.6], [0.2, 0.9, 0.6]), box([0.03, 0, -0.1], [0.18, 0.52, 0.1]), box([-0.18, 0, -0.1], [-0.03, 0.52, 0.1])]
        first = np.cumsum([0] + [len(p) for p, _ in parts])
        self.P, self.I = np.concatenate([p for p, _ in parts]), np.concatenate([i + n for (_, i), n in zip(parts, first)])
        self.part = np.repeat([0, 1, 2], [len(p) for p, _ in parts])
        leg = lambda x, s: {f"hind_thigh_{s}": (np.array([x, 0.6, 0]), "pelvis"), f"hind_shin_{s}": (np.array([x, 0.3, 0]), f"hind_thigh_{s}")}
        self.joints = {"root": (np.zeros(3), None), "pelvis": (np.array([0, 0.7, -0.5]), "root"), "chest": (np.array([0, 0.7, 0.5]), "pelvis"), **leg(0.1, "l"), **leg(-0.1, "r")}
        self.names, self.W = body.held(self.P, self.I, self.joints, fine=90)

    def of(self, pattern, where):
        return self.W[where][:, [i for i, n in enumerate(self.names) if pattern in n]].sum(1)

    def test_every_point_is_held_wholly_and_the_root_holds_nothing(self):
        np.testing.assert_allclose(1, self.W.sum(1), atol=1e-9)
        self.assertNotIn("root", self.names)

    def test_a_leg_is_not_held_across_the_gap_by_the_other(self):
        self.assertLess(self.of("_r", (self.part == 1) & (self.P[:, 1] < 0.3)).max(), 0.01)

    def test_a_trunk_keeps_its_back_from_the_legs_under_it(self):
        self.assertLess(self.of("hind", (self.part == 0) & (self.P[:, 1] > 0.89)).max(), 0.15)

    def test_the_hold_passes_from_trunk_to_leg_gradually(self):
        side = (self.part == 1) & (self.P[:, 0] > 0.17)
        y, w = self.P[side][:, 1], self.of("hind", side)
        rows = [w[np.abs(y - v) < 1e-6].mean() for v in np.unique(y.round(6))]
        self.assertLess(np.abs(np.diff(rows)).max(), 0.35)

    def test_four_joints_at_most_hold_a_point(self):
        J, w = body.four(self.W)
        self.assertEqual((len(self.P), 4), J.shape)
        np.testing.assert_allclose(1, w.sum(1))



class Clips(unittest.TestCase):
    def beast(self, moves):
        """four joints along z, a metre apart, with a clip that gives some of them these places"""
        names = ["pelvis", "spine_01", "spine_02", "chest"]
        nodes = [{"name": n, "children": [i + 1], "translation": [0, 1, 0] if not i else [0, 0, 1]} for i, n in enumerate(names)]
        del nodes[-1]["children"]
        j, buf = {"asset": {"version": "2.0"}, "nodes": nodes, "meshes": [], "materials": [], "accessors": [], "bufferViews": [], "buffers": [{}]}, bytearray()
        bind = np.tile(np.eye(4), (4, 1, 1))
        bind[:, 3, :3] = [[0, -1, -i] for i in range(4)]
        j["skins"] = [{"joints": [0, 1, 2, 3], "inverseBindMatrices": append(j, buf, bind.reshape(4, 16).astype("<f4"), 5126, "MAT4")}]
        t = append(j, buf, np.array([[0], [1]], "<f4"), 5126, "SCALAR", with_bounds=True)
        clip = {"name": "death", "samplers": [], "channels": []}
        for (n, path), v in moves.items():
            clip["channels"].append({"sampler": len(clip["samplers"]), "target": {"node": names.index(n), "path": path}})
            clip["samplers"].append({"input": t, "output": append(j, buf, np.array(v, "<f4"), 5126, "VEC4" if path == "rotation" else "VEC3")})
        j["animations"] = [clip]
        return j, buf

    def test_the_first_joint_of_the_spine_goes_back_between_its_neighbours_and_the_rest_stays(self):
        bent = [0, np.sin(0.2), 0, np.cos(0.2)]
        j, buf = self.beast({("spine_01", "translation"): [[0, 0, 0]] * 2, ("spine_01", "rotation"): [[0, 0, 0, 1], bent], ("spine_02", "translation"): [[0, 0, 2]] * 2})
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "a.glb"
            write(path, j, bytes(buf))
            was = [light.worlds(*open_glb(path), "death", t) for t in (0, 1)]
            critter.loined(path)
            now = [light.worlds(*open_glb(path), "death", t) for t in (0, 1)]
        for a, b in zip(was, now):
            np.testing.assert_allclose(a[3], b[3], atol=1e-5)
            np.testing.assert_allclose(b[1][:3, 3], (a[0][:3, 3] + a[2][:3, 3]) / 2, atol=1e-5)

    def test_a_body_that_falls_lies_on_its_skin_and_not_in_the_floor(self):
        j, buf = self.beast({("pelvis", "translation"): [[0, 1, 0], [0, 0.1, 0]]})
        P = np.array([[0, 0.5, 1], [0, 0.0, 2], [0, 1.5, 3]])
        critter.lain(j, buf, "death", P, np.tile([1, 0, 0, 0], (3, 1)), np.tile([1.0, 0, 0, 0], (3, 1)))
        high = [light.worlds(j, bytes(buf), "death", t)[0][1, 3] for t in (0, 1)]
        np.testing.assert_allclose(high, [1, 1], atol=1e-5)


if __name__ == "__main__":
    unittest.main()
