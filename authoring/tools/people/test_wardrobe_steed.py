"""A horse's body carries the person on it through every clip, and what hangs from a chain hangs and swings."""

import os
import sys
import unittest
from pathlib import Path
from unittest import mock

import numpy as np
from scipy.spatial.transform import Rotation as Ro

sys.path.insert(0, str(Path(__file__).with_name("wardrobe") / "finish"))
os.environ.setdefault("WARDROBE_CLIPS", "/nowhere")
import arms
import beast
import glb
import retarget
import steed
from glb import append


def figure(joints):
    """joints hung one from another, each standing as the world does where `joints` puts it, under a root turned up on end"""
    j, b = {"bufferViews": [], "accessors": [], "animations": []}, bytearray()
    j["nodes"] = [{"name": "Root", "rotation": [-0.70710678, 0, 0, 0.70710678]}]
    root = np.eye(4)
    root[:3, :3] = Ro.from_quat(j["nodes"][0]["rotation"]).inv().as_matrix()
    j["skins"] = [{"joints": [0], "inverseBindMatrices": append(j, b, root.T.reshape(1, 16).astype("<f4"), 5126, "MAT4")}]
    fig = mock.Mock(j=j, b=b, names=["Root"], at=mock.Mock(at={"Root": np.zeros(3)}))
    for name, (up, at) in joints.items():
        beast.joint(fig, name, up, at)
    return fig


@unittest.skipUnless(steed.HORSE.is_file(), "needs the Studio's horse")
class Steeds(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.horse = steed.Horse()
        at = dict(zip(cls.horse.bones, cls.horse.at))
        kept = [b for b in cls.horse.bones if b != "root" and not steed.HEAD.search(b)]
        up = {b: cls.horse.bones[cls.horse.parent[cls.horse.bones.index(b)]] for b in kept}
        cls.figure = figure({"pelvis": ("Root", [0, 1.45, 0.3])} | {f"steed_{b}": ("Root" if up[b] == "root" else f"steed_{up[b]}", at[b]) for b in kept})
        j, b = cls.figure.j, cls.figure.b
        t = append(j, b, np.array([[0], [1]], "<f4"), 5126, "SCALAR")
        turned = (Ro.from_quat(j["nodes"][1]["rotation"]) * Ro.from_euler("xz", [[0, 0], [20, 30]], degrees=True)).as_quat()
        j["animations"] = [{"samplers": [{"input": t, "output": append(j, b, turned.astype("<f4"), 5126, "VEC4")}],
                            "channels": [{"sampler": 0, "target": {"node": 1, "path": "rotation"}}]}]
        cls.own = lambda: (lambda n, R, P, up: (R[1].as_matrix(), P[1]))(*retarget.world(j, bytes(b), j["animations"][0], np.linspace(0, 1, 5)))
        cls.stood = cls.own()
        steed.seated(j, b)

    def ridden(self, name, seconds=2.0):
        """where each joint is through a clip in which the person themself stands still"""
        j, b = self.figure.j, self.figure.b
        T = np.linspace(0, seconds, 61)
        hip = next(i for i, n in enumerate(j["nodes"]) if n["name"] == "pelvis")
        out = {hip: [("rotation", np.tile(j["nodes"][hip]["rotation"], (len(T), 1)))]}
        steed.ridden(j, bytes(b), name, T, out)
        clip = {"channels": [], "samplers": []}
        t = append(j, b, T.astype("<f4")[:, None], 5126, "SCALAR")
        for node, ways in out.items():
            for path, v in ways:
                clip["samplers"].append({"input": t, "output": append(j, b, v.astype("<f4"), 5126, "VEC4" if path == "rotation" else "VEC3")})
                clip["channels"].append({"sampler": len(clip["samplers"]) - 1, "target": {"node": node, "path": path}})
        n, R, P, _ = retarget.world(j, bytes(b), clip, T)
        return {k: (R[i], P[i]) for k, i in n.items()}

    def test_a_gait_goes_round_without_a_start_or_an_end(self):
        for name in ("idle", "walk", "run"):
            at = self.ridden(name)
            for k, (_, place) in at.items():
                self.assertLess(np.linalg.norm(place[-1] - place[0]), 0.03, f"{name} {k}")

    def test_the_person_keeps_their_seat_in_every_clip(self):
        for name in ("idle", "run", "hurt", "attack-sword", "attack-sword-2", "death"):
            at = self.ridden(name)
            turn, back = at["steed_spine"]
            seat = turn.inv().apply(at["pelvis"][1] - back)
            np.testing.assert_allclose(seat, np.broadcast_to(seat[0], seat.shape), atol=1e-4, err_msg=name)

    def test_the_two_hang_together_where_they_stood_so_the_dead_fall_in_one_piece(self):
        n, _, P, up = retarget.world(self.figure.j, bytes(self.figure.b))
        self.assertEqual(n["steed_spine"], up[n["pelvis"]])
        np.testing.assert_allclose(P[n["pelvis"]][0], [0, 1.45, 0.3], atol=1e-5)
        for now, before in zip(type(self).own(), self.stood):
            np.testing.assert_allclose(now, before, atol=1e-5, err_msg="a clip the person came with")

    def test_it_rears_over_its_hind_hooves_and_dies_lying_on_the_ground(self):
        up = self.ridden("attack-sword-2")
        hind = np.stack([up[f"steed_{leg}_4"][1][:, 1] for leg in steed.HIND])
        self.assertLess(np.ptp(hind), 0.12)
        self.assertGreater(up["steed_lf_4"][1][:, 1].max(), 0.6)
        down = self.ridden("death")
        self.assertLess(down["steed_spine"][1][-1, 1], 0.5)
        self.assertGreater(min(p[-1, 1] for _, p in down.values()), -0.1)


class Lifts(unittest.TestCase):
    def test_a_lifted_person_leaves_the_root_on_the_ground_for_the_horse_to_hang_from(self):
        fig = figure({"pelvis": ("Root", [0, 0.9, 0]), "head": ("pelvis", [0, 1.6, 0])})
        steed.lifted(fig, np.array([0, 0.4, 0.1]))
        beast.joint(fig, "steed_hips", "Root", [0, 1.3, -1])
        n, _, P, _ = retarget.world(fig.j, bytes(fig.b))
        bind = np.linalg.inv(glb.read(fig.j, bytes(fig.b), fig.j["skins"][0]["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1))
        for name, want in {"Root": [0, 0, 0], "pelvis": [0, 1.3, 0.1], "head": [0, 2, 0.1], "steed_hips": [0, 1.3, -1]}.items():
            np.testing.assert_allclose(P[n[name]][0], want, atol=1e-5, err_msg=name)
            np.testing.assert_allclose(bind[fig.names.index(name)][:3, 3], want, atol=1e-5, err_msg=name)


class Chains(unittest.TestCase):
    def swung(self, turns, loops):
        """which way the two lengths of a chain lie while the hand that holds it is turned"""
        fig = figure({"hand_r": ("Root", [-0.5, 1, 0]), "chain_01": ("hand_r", [-0.5, 1, 0.3]), "chain_02": ("chain_01", [-0.5, 1, 0.5])})
        j, b = fig.j, fig.b
        T = np.linspace(0, 2, 61)
        q = (Ro.from_quat(j["nodes"][1]["rotation"]) * Ro.from_euler("x", turns(T)[:, None], degrees=True)).as_quat()
        clip = {"samplers": [{"input": append(j, b, T.astype("<f4")[:, None], 5126, "SCALAR"), "output": append(j, b, q.astype("<f4"), 5126, "VEC4")}]}
        clip["channels"] = [{"sampler": 0, "target": {"node": 1, "path": "rotation"}}]
        arms.swung(j, b, clip, loops)
        n, R, P, _ = retarget.world(j, bytes(b), clip, T)
        return P[n["chain_02"]] - P[n["chain_01"]]

    def test_it_hangs_straight_down_from_a_still_hand(self):
        way = self.swung(lambda t: 0 * t, True)
        np.testing.assert_allclose(way, np.broadcast_to([0, -0.2, 0], way.shape), atol=1e-3)

    def test_it_swings_behind_a_hand_that_moves_and_a_clip_that_goes_round_closes(self):
        way = self.swung(lambda t: 40 * np.sin(np.pi * t), True)
        self.assertGreater(np.ptp(way[:, 2]), 0.03)
        np.testing.assert_allclose(way[0], way[-1], atol=5e-3)


if __name__ == "__main__":
    unittest.main()
