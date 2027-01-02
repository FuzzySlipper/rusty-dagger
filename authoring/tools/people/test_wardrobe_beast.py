"""What no human body has still moves with the figure it is put on."""

import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import numpy as np

sys.path.insert(0, str(Path(__file__).with_name("wardrobe") / "finish"))
os.environ.setdefault("WARDROBE_CLIPS", "/nowhere")
import beast
from glb import append, read


def figure():
    """a spine and a bone on it, both where they stand in the world, the second turned over"""
    j, b = {"bufferViews": [], "accessors": []}, bytearray()
    turned = np.diag([1.0, -1, -1, 1])
    turned[:3, 3] = [0, 1.5, 0.1]
    spine = np.eye(4)
    spine[1, 3] = 1
    j["nodes"] = [{"name": "spine_04", "translation": [0, 1, 0]}]
    ibm = np.array([np.linalg.inv(m).T for m in (spine, turned)], "<f4").reshape(-1, 16)
    j["nodes"] += [{"name": "neck_01", "translation": [0, 0.5, 0.1], "rotation": [1, 0, 0, 0]}]
    j["nodes"][0]["children"] = [1]
    j["skins"] = [{"joints": [0, 1], "inverseBindMatrices": append(j, b, ibm, 5126, "MAT4")}]
    return mock.Mock(j=j, b=b, names=["spine_04", "neck_01"], at=mock.Mock(at={}))


class BeastTests(unittest.TestCase):
    def test_a_new_joint_rests_where_it_was_put_whatever_it_hangs_from(self):
        fig = figure()
        beast.joint(fig, "wing_01_l", "neck_01", [0.3, 1.7, -0.2])
        beast.joint(fig, "wing_02_l", "wing_01_l", [0.9, 2.2, -0.3])
        nodes, skin = fig.j["nodes"], fig.j["skins"][0]
        binds = read(fig.j, bytes(fig.b), skin["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1)
        self.assertEqual(["spine_04", "neck_01", "wing_01_l", "wing_02_l"], [nodes[i]["name"] for i in skin["joints"]])
        self.assertEqual(fig.names, [nodes[i]["name"] for i in skin["joints"]])
        from scipy.spatial.transform import Rotation as Ro

        world = np.eye(4)
        for n, inverse in zip(nodes, binds):
            own = np.eye(4)
            own[:3, :3], own[:3, 3] = Ro.from_quat(n.get("rotation", [0, 0, 0, 1])).as_matrix(), n["translation"]
            world = world @ own
            np.testing.assert_allclose(world @ inverse, np.eye(4), atol=1e-6)
        np.testing.assert_allclose(world[:3, 3], [0.9, 2.2, -0.3], atol=1e-6)

    def test_locks_hang_from_the_scalp_outside_the_head_and_not_over_the_face(self):
        u, v = np.meshgrid(np.linspace(0, 2 * np.pi, 81)[:-1], np.linspace(0.05, np.pi - 0.05, 40))
        N = np.stack([np.sin(v) * np.cos(u), np.cos(v), np.sin(v) * np.sin(u)], -1).reshape(-1, 3)
        a = (np.arange(39)[:, None] * 80 + np.arange(80)).ravel()
        b = (np.arange(39)[:, None] * 80 + (np.arange(80) + 1) % 80).ravel()
        mid = np.array([0, 1.675, 0.01])
        head = dict(P=mid + N * [0.08, 0.11, 0.09], N=N, I=np.concatenate([np.stack([a, b, a + 80], 1), np.stack([b, b + 80, a + 80], 1)]))
        # two ears, each of one point
        ears = [[0.09, 1.675, 0], [-0.09, 1.675, 0]]
        head["P"], head["N"] = np.concatenate([head["P"], ears]), np.concatenate([N, [[1, 0, 0], [-1, 0, 0]]])
        fig = mock.Mock(j={"nodes": [{"name": "Character", "mesh": 0}]}, at={"head": np.array([0, 1.6, 0]), "neck_01": np.array([0, 1.5, 0]), "spine_04": np.array([0, 1.3, 0])})
        fig.part.return_value = head
        with mock.patch.object(beast, "Part") as part:
            beast.locks(fig, dict(long=0.3, thick=0.01, apart=0.03, root="#201008", color="#604020"), 3)
        lines = np.array([c[0][1] for c in part.return_value.tube.call_args_list])
        self.assertGreater(len(lines), 20)
        inside = np.linalg.norm((lines - mid) / [0.08, 0.11, 0.09], axis=-1)
        self.assertGreater(inside[:, 3:].min(), 1)
        self.assertLess(np.median(lines[:, -1, 1]), np.median(lines[:, 0, 1]) - 0.1)
        face = (np.abs(lines[..., 0]) < 0.03) & (lines[..., 2] > 0.06) & (lines[..., 1] < 1.68)
        self.assertLess(face.mean(), 0.02)

    def laid(self, **own):
        """which of its parts a recipe's figure is given, in order"""
        made = ["Figure", "bare", "coated", "bark", "horns", "armed", "seat", "prune", "write"]
        with tempfile.TemporaryDirectory() as folder, mock.patch.multiple(beast, **{k: mock.DEFAULT for k in made}) as on:
            book = Path(folder) / "book.json"
            book.write_text(json.dumps({"people": {"1": {"beast": own}}}))
            on["Figure"].return_value.b = bytearray()
            on["seat"].return_value = (0, 1)
            order = mock.Mock()
            for k in ("bare", "coated", "bark", "horns", "armed"):
                order.attach_mock(on[k], k)
            beast.main("1", book, folder)
            return [c[0] for c in order.mock_calls]

    def test_horns_and_a_weapon_go_on_after_whatever_takes_the_place_of_clothes(self):
        grown = dict(arm={"kind": "star"}, horns=[])
        self.assertEqual(["armed", "horns"], self.laid(**grown))
        self.assertEqual(["coated", "armed", "horns"], self.laid(coat=[], head={"kind": "boar"}, **grown))
        self.assertEqual(["bark", "armed", "horns"], self.laid(bark={}, **grown))
        # the bare are given theirs with their skin, which may burn on it
        self.assertEqual(["bare", "horns"], self.laid(bare="#803020", **grown))

    def test_a_curve_goes_through_its_points(self):
        points = np.array([[0, 0, 0], [1, 2, 0], [2, 1, 1]], float)
        np.testing.assert_allclose(beast.curve(points, 9)[[0, 4, 8]], points, atol=1e-9)


if __name__ == "__main__":
    unittest.main()
