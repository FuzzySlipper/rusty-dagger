"""A fighter's right hand closes on what it holds, a staff stands upright in it whichever way the chest turns, and a tall
figure is the same figure larger."""

import sys
import unittest
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation as Ro

sys.path.insert(0, str(Path(__file__).with_name("wardrobe") / "finish"))
import retarget
from glb import append, grown, read

# A right arm held out from the body, its fingers pointing away from it and its palm down.
REST = {
    "spine_04": (0, 1.3, 0),
    "upperarm_r": (-0.2, 1.4, 0),
    "lowerarm_r": (-0.45, 1.4, 0),
    "hand_r": (-0.7, 1.4, 0),
} | {
    f"{finger}_0{k}_r": (-0.76 - 0.03 * k if finger != "thumb" else -0.7 - 0.03 * k, 1.4, z)
    for finger, z in (("index", 0.03), ("middle", 0.01), ("ring", -0.01), ("pinky", -0.03), ("thumb", 0.05))
    for k in (1, 2, 3)
}


class FightTests(unittest.TestCase):
    def setUp(self):
        self.names = {name: i for i, name in enumerate(REST)}
        self.parents = {self.names[name]: self.names["hand_r"] for name in REST if "_0" in name and name != "spine_04"}
        self.parents |= {self.names["hand_r"]: self.names["lowerarm_r"], self.names["lowerarm_r"]: self.names["upperarm_r"]}
        self.places = {self.names[name]: np.array([at], float) for name, at in REST.items()}
        self.rests = {i: Ro.identity() for i in self.places}

    def posed(self, yaws):
        turns = Ro.from_euler("y", np.array(yaws)[:, None], degrees=True)
        want = {i: (turns, None) for i in self.places}
        retarget.staff(want, self.names, self.parents, self.rests, self.places, {"upper": [-0.3, -0.94, 0.1], "fore": [-0.4, 0.05, 0.85]})
        return want

    def test_a_staff_stands_upright_however_the_chest_turns(self):
        want = self.posed([0, 50, -120])
        _, frame = retarget.fist(self.places, self.names)
        along = want[self.names["hand_r"]][0].apply(frame[:, 2])
        np.testing.assert_allclose(along, [[0, 1, 0]] * 3, atol=1e-6)

    def test_the_fingers_close_round_the_middle_of_the_fist(self):
        want = self.posed([0])
        retarget.grip(want, self.names, self.rests, self.places)
        middle, frame = retarget.fist(self.places, self.names)
        tip = self.names["middle_03_r"]
        bend = want[self.names["hand_r"]][0].inv() * want[tip][0]
        points = bend.apply(frame[:, 0])[0]
        self.assertLess(points @ frame[:, 0], 0, "the last joint points back at the wrist")
        self.assertGreater((middle - self.places[self.names["middle_01_r"]][0]) @ frame[:, 1], 0, "what it holds lies on the palm's side")

    def test_claws_are_hooked_but_open(self):
        left = {name.replace("_r", "_l"): (-x, y, z) for name, (x, y, z) in REST.items() if name.endswith("_r")}
        names = {name: i for i, name in enumerate(REST | left)}
        places = {names[name]: np.array([at], float) for name, at in (REST | left).items()}
        rests = {i: Ro.identity() for i in places}
        want = {i: (Ro.identity(1), None) for i in places}
        retarget.clawed(want, names, rests, places)
        for side, out in (("r", -1), ("l", 1)):
            last = want[names["middle_03_" + side]][0].apply([out, 0, 0])[0]
            self.assertLess(last[1], -0.5, "the tips hook toward the palm")
            self.assertGreater(last[0] * out, 0, "and no further than a right angle")
            spread = [want[names[f"{f}_01_{side}"]][0].apply([out, 0, 0])[0][2] for f in ("index", "pinky")]
            self.assertGreater(spread[0], spread[1], "the fingers fan apart")

    def test_a_taller_figure_moves_as_it_did_only_larger(self):
        j, buf = {"bufferViews": [], "accessors": []}, bytearray()
        points, steps = np.array([[0, 1, 2], [3, 4, 5]], "<f4"), np.array([[0, 1, 0], [0, 1.5, 0]], "<f4")
        turns = np.array([[0, 0, 0, 1]] * 2, "<f4")
        bind = np.eye(4, dtype="<f4")[None].copy()
        bind[0, 3, :3] = [0, -1, 0]
        surface, moved, turned = (append(j, buf, v, 5126, kind) for v, kind in ((points, "VEC3"), (steps, "VEC3"), (turns, "VEC4")))
        j["nodes"] = [{"translation": [0, 1, 0]}]
        j["meshes"] = [{"primitives": [{"attributes": {"POSITION": surface}}]}]
        j["skins"] = [{"inverseBindMatrices": append(j, buf, bind.reshape(1, 16), 5126, "MAT4")}]
        channels = [{"sampler": k, "target": {"node": 0, "path": path}} for k, path in enumerate(("translation", "rotation"))]
        j["animations"] = [{"samplers": [{"output": moved}, {"output": turned}], "channels": channels}]
        grown(j, buf, 2)
        self.assertEqual([0, 2, 0], j["nodes"][0]["translation"])
        np.testing.assert_array_equal(read(j, bytes(buf), surface), points * 2)
        np.testing.assert_array_equal(read(j, bytes(buf), moved), steps * 2)
        np.testing.assert_array_equal(read(j, bytes(buf), turned), turns)
        np.testing.assert_array_equal(read(j, bytes(buf), j["skins"][0]["inverseBindMatrices"]).reshape(4, 4)[3], [0, -2, 0, 1])


if __name__ == "__main__":
    unittest.main()
