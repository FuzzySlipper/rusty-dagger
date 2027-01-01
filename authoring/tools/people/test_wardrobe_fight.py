"""A fighter's right hand closes on what it holds, and a staff stands upright in it whichever way the chest turns."""

import sys
import unittest
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation as Ro

sys.path.insert(0, str(Path(__file__).with_name("wardrobe") / "finish"))
import retarget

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


if __name__ == "__main__":
    unittest.main()
