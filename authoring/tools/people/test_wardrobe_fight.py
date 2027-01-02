"""A fighter's right hand closes on what it holds, a staff stands upright in it whichever way the chest turns, a tall
figure is the same figure larger, and a broad one still stands on its own joints."""

import os
import sys
import unittest
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation as Ro

sys.path.insert(0, str(Path(__file__).with_name("wardrobe") / "finish"))
os.environ.setdefault("WARDROBE_CLIPS", ".")
import finish
import retarget
from glb import append, built, grown, read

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

    def test_a_broad_figure_still_rests_on_its_joints(self):
        j, buf = {"bufferViews": [], "accessors": []}, bytearray()
        turn = Ro.from_euler("xyz", [20, 30, 40], degrees=True)
        hip, head = np.eye(4), np.eye(4)
        hip[:3, :3], hip[:3, 3], head[:3, 3] = turn.as_matrix(), [0.2, 1, 0], [0.2, 1.6, 0.1]
        local = np.linalg.inv(hip) @ head
        points = np.array([[0.5, 1, 0.3], [0.2, 1.8, 0.1]], "<f4")
        binds = np.array([np.linalg.inv(m).T for m in (hip, head)], "<f4").reshape(2, 16)
        still = np.array([local[:3, 3]] * 2, "<f4")
        surface, normal, bind, moved = (
            append(j, buf, v, 5126, kind) for v, kind in ((points, "VEC3"), (np.eye(3, dtype="<f4")[:2], "VEC3"), (binds, "MAT4"), (still, "VEC3"))
        )
        weights = append(j, buf, np.array([[1, 0, 0, 0]] * 2, "<f4"), 5126, "VEC4")
        joints = append(j, buf, np.array([[0, 0, 0, 0], [1, 0, 0, 0]], "<u2"), 5123, "VEC4")
        j["nodes"] = [
            {"name": "pelvis", "children": [1], "translation": [0.2, 1, 0], "rotation": turn.as_quat().tolist()},
            {"name": "head", "translation": local[:3, 3].tolist(), "rotation": turn.inv().as_quat().tolist()},
        ]
        attributes = {"POSITION": surface, "NORMAL": normal, "WEIGHTS_0": weights, "JOINTS_0": joints}
        j["meshes"] = [{"primitives": [{"attributes": attributes}]}]
        j["skins"] = [{"joints": [0, 1], "inverseBindMatrices": bind}]
        j["animations"] = [{"samplers": [{"output": moved}], "channels": [{"sampler": 0, "target": {"node": 1, "path": "translation"}}]}]
        b = built(j, bytes(buf), broad=1.5, head=1.2)
        world = np.eye(4)
        for n, inverse in zip(j["nodes"], read(j, b, bind).reshape(2, 4, 4).transpose(0, 2, 1)):
            own = np.eye(4)
            own[:3, :3], own[:3, 3] = Ro.from_quat(n["rotation"]).as_matrix(), n["translation"]
            world = world @ own
            np.testing.assert_allclose(world @ inverse, np.eye(4), atol=1e-5)
        out = read(j, b, surface)
        np.testing.assert_allclose(out[0], [0.75, 1, 0.45], atol=1e-5)
        np.testing.assert_allclose(out[1], [0.3, 1.6 + 0.2 * 1.2, 0.15], atol=1e-5, err_msg="the head grows from the neck")
        np.testing.assert_allclose(read(j, b, moved)[0], j["nodes"][1]["translation"], atol=1e-5)

    def test_short_legs_lower_the_figure_and_its_hands_grow_from_the_wrist(self):
        places = {"pelvis": (0, 1, 0), "thigh_l": (0.1, 0.9, 0), "calf_l": (0.1, 0.5, 0), "foot_l": (0.1, 0.1, 0)}
        places |= {"hand_l": (0.6, 1.4, 0), "hand_r": (-0.6, 1.4, 0), "foot_r": (-0.1, 0.1, 0), "head": (0, 1.6, 0)}
        up = {"calf_l": "thigh_l", "foot_l": "calf_l", "pelvis": None}
        names, j, buf = list(places), {"bufferViews": [], "accessors": [], "animations": []}, bytearray()
        points = np.array([[0.1, 0, 0.1], [0.1, 0.5, 0], [0.7, 1.4, 0], [0, 1, 0.2]], "<f4")
        owners = np.array([[names.index(n), 0, 0, 0] for n in ("foot_l", "calf_l", "hand_l", "pelvis")], "<u2")
        binds = np.tile(np.eye(4, dtype="<f4"), (len(names), 1, 1))
        binds[:, 3, :3] = -np.array(list(places.values()))
        surface, normal = (append(j, buf, v.astype("<f4"), 5126, "VEC3") for v in (points, np.tile([0, 1.0, 0], (4, 1))))
        weights = append(j, buf, np.array([[1, 0, 0, 0]] * 4, "<f4"), 5126, "VEC4")
        bind = append(j, buf, binds.reshape(-1, 16), 5126, "MAT4")
        j["nodes"] = [{"name": n, "children": []} for n in names]
        for i, n in enumerate(names):
            above = up.get(n, "pelvis")
            j["nodes"][i]["translation"] = np.subtract(places[n], places[above] if above else (0, 0, 0)).tolist()
            if above:
                j["nodes"][names.index(above)]["children"].append(i)
        attributes = {"POSITION": surface, "NORMAL": normal, "WEIGHTS_0": weights, "JOINTS_0": append(j, buf, owners, 5123, "VEC4")}
        j["meshes"] = [{"primitives": [{"attributes": attributes}]}]
        j["skins"] = [{"joints": list(range(len(names))), "inverseBindMatrices": bind}]
        b = built(j, bytes(buf), legs=0.5, hands=2, feet=1.5)
        out = read(j, b, surface)
        np.testing.assert_allclose(out[0], [0.1, 0, 0.15], atol=1e-5, err_msg="a larger foot still stands on the floor")
        np.testing.assert_allclose(out[2] - out[3], [0.8, 0.4, -0.2], atol=1e-5, err_msg="above the hips only the hand grows")
        self.assertAlmostEqual(0.15 + 0.4 + 0.1, out[3][1], places=5)
        rests, above = -read(j, b, bind).reshape(-1, 4, 4)[:, 3, :3], {c: i for i, n in enumerate(j["nodes"]) for c in n["children"]}
        for i, n in enumerate(j["nodes"]):
            np.testing.assert_allclose(n["translation"], rests[i] - (rests[above[i]] if i in above else 0), atol=1e-5)

    def test_a_blink_that_does_not_fit_its_clip_is_left_out(self):
        for name in finish.BLINKS:
            for end in (1, 2.35, 3.042, 3.8, 6):
                times = [t for t, _ in finish.blinks(name, end)] + [end]
                self.assertTrue((np.diff(times) > 0).all(), (name, end, times))
        self.assertEqual(2, sum(shut for _, shut in finish.blinks("idle", 3.042)), "a flyer's short idle keeps its first blink")


if __name__ == "__main__":
    unittest.main()
