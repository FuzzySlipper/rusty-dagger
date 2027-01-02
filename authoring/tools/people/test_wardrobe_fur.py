"""Fur lies along the limbs away from the head, grows outward where the recipe says, and limbs of other lengths still stand on the floor."""

import os
import sys
import unittest
from pathlib import Path
from unittest import mock

import numpy as np

sys.path.insert(0, str(Path(__file__).with_name("wardrobe") / "finish"))
os.environ.setdefault("WARDROBE_CLIPS", "/nowhere")
import beast
import fur
import muzzle
from glb import append

NAMES = ["pelvis", "head", "thigh_l", "calf_l", "h_knee_l"]
AT = {"pelvis": [0, 1, 0], "head": [0, 1.6, 0], "thigh_l": [0.1, 0.95, 0], "calf_l": [0.1, 0.5, 0], "h_knee_l": [0.1, 0.5, 0.05]}
AT = {n: np.array(p, float) for n, p in AT.items()}
PARENT = {"head": "pelvis", "thigh_l": "pelvis", "calf_l": "thigh_l", "h_knee_l": "calf_l"}


def ball():
    """a round surface, all of it going with the thigh"""
    P, I = muzzle.skinned(lambda p: np.linalg.norm(p - AT["thigh_l"], axis=1) - 0.1, AT["thigh_l"] - 0.13, AT["thigh_l"] + 0.13, 0.012)
    return dict(P=P, N=beast.normals(P, I), I=I, J=np.tile([2, 0, 0, 0], (len(P), 1)), W=np.tile([1.0, 0, 0, 0], (len(P), 1)))


class FurTests(unittest.TestCase):
    def coat(self, *patches):
        return fur.Coat(list(patches), NAMES, AT, PARENT, 1)

    def test_hair_lies_along_its_bone_and_a_helper_joint_goes_with_the_bone_it_hangs_from(self):
        ways = dict(zip(NAMES, self.coat({}).ways))
        np.testing.assert_allclose(ways["thigh_l"], [0, -1, 0], atol=1e-3)
        np.testing.assert_allclose(ways["pelvis"], [0, -1, 0], atol=1e-3)
        np.testing.assert_allclose(ways["h_knee_l"], ways["calf_l"])

    def test_a_patch_changes_only_its_own_joints(self):
        coat, q = self.coat({"long": 0.02}, {"on": "calf", "long": 0.09}), ball()
        np.testing.assert_allclose(coat.look(q["P"], q["N"], coat.share(q))["long"], 0.02)
        q["J"][:, 0] = NAMES.index("calf_l")
        np.testing.assert_allclose(coat.look(q["P"], q["N"], coat.share(q))["long"], 0.09)

    def test_tufts_face_outward_and_go_with_the_skin_at_their_root(self):
        coat, q = self.coat({"long": 0.05}), ball()
        t = fur.tufts(q, coat.flow(q), coat.look(q["P"], q["N"], coat.share(q)), 3)
        a, b, c = (t["P"][t["I"][:, k]] for k in range(3))
        out = (np.cross(b - a, c - a) * t["N"][t["I"]].mean(1)).sum(1)
        self.assertGreater((out > 0).mean(), 0.99)
        self.assertTrue((t["J"][:, 0] == NAMES.index("thigh_l")).all())
        self.assertGreater(np.linalg.norm(t["P"] - AT["thigh_l"], axis=1).max(), 0.105)

    def test_no_tuft_grows_on_bare_skin(self):
        coat, q = self.coat({"long": 0.05}, {"facing": [[0, 0, 1], -0.1, 0.0], "bare": 1, "rough": 0}), ball()
        t = fur.tufts(q, coat.flow(q), coat.look(q["P"], q["N"], coat.share(q)), 3)
        roots = t["P"][t["uv"][:, 1] < 0.03] - AT["thigh_l"]
        self.assertGreater(len(roots), 20)
        self.assertLess(roots[:, 2].max(), 0.03)


class LimbTests(unittest.TestCase):
    def test_shorter_legs_bring_the_body_down_and_leave_the_feet_on_the_floor(self):
        names = ["root", "pelvis", "thigh_l", "calf_l", "foot_l"]
        at = dict(zip(names, np.array([[0, 0, 0], [0, 1, 0], [0.1, 0.9, 0], [0.1, 0.5, 0], [0.1, 0.1, 0]], float)))
        j, b = {"bufferViews": [], "accessors": []}, bytearray()
        bind = np.tile(np.eye(4), (5, 1, 1))
        bind[:, :3, 3] = list(at.values())
        up = [0, *range(4)]
        j["nodes"] = [{"name": n, "translation": (at[n] - at[names[u]] if k else at[n]).tolist()} for k, (n, u) in enumerate(zip(names, up))]
        for k in range(4):
            j["nodes"][k]["children"] = [k + 1]
        j["nodes"].append({"name": "Character", "mesh": 0})
        j["skins"] = [{"joints": list(range(5)), "inverseBindMatrices": append(j, b, np.linalg.inv(bind).transpose(0, 2, 1).reshape(-1, 16).astype("<f4"), 5126, "MAT4")}]
        q = dict(P=np.array([[0.1, 0, 0.05], [0, 1.1, 0]]), N=np.array([[0, 1.0, 0], [0, 1, 0]]), J=np.array([[4, 0, 0, 0], [1, 0, 0, 0]]), W=np.tile([1.0, 0, 0, 0], (2, 1)))
        fig = mock.Mock(j=j, b=b, names=names, at=mock.Mock(at=at), part=lambda n: q)
        beast.stretched(fig, {"thigh": [0.5, 1]})
        (_, P, _), _ = fig.move.call_args
        np.testing.assert_allclose(P, [[0.1, 0, 0.05], [0, 0.9, 0]], atol=1e-6)
        height = np.cumsum([n["translation"][1] for n in j["nodes"][:5]])
        np.testing.assert_allclose(height, [0, 0.8, 0.7, 0.5, 0.1], atol=1e-6)


if __name__ == "__main__":
    unittest.main()
