"""What no human body has still moves with the figure it is put on."""

import os
import sys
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

    def test_a_curve_goes_through_its_points(self):
        points = np.array([[0, 0, 0], [1, 2, 0], [2, 1, 1]], float)
        np.testing.assert_allclose(beast.curve(points, 9)[[0, 4, 8]], points, atol=1e-9)


if __name__ == "__main__":
    unittest.main()
