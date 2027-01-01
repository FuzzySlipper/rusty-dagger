"""What rots or tears is cut cleanly out of a surface and still moves with it."""

import os
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).with_name("wardrobe") / "finish"))
os.environ.setdefault("WARDROBE_CLIPS", "/nowhere")
import remains
from glb import append, open_glb, read, write


def sheet(n):
    """a metre of cloth in n by n squares, its left side moving with joint 0 and its right with joint 1"""
    x, y = (v.ravel() / n for v in np.meshgrid(np.arange(n + 1), np.arange(n + 1)))
    P = np.stack([x, y, 0 * x], 1)
    a = np.arange((n + 1) ** 2).reshape(n + 1, n + 1)
    a, b, c, d = (v.ravel() for v in (a[:-1, :-1], a[:-1, 1:], a[1:, :-1], a[1:, 1:]))
    J, W = np.tile([0, 1, 0, 0], (len(P), 1)), np.stack([1 - x, x, 0 * x, 0 * x], 1)
    return dict(P=P, P0=P, N=np.tile([0, 0, 1.0], (len(P), 1)), uv=P[:, :2], J=J, W=W, I=np.concatenate([np.stack(t, 1) for t in ((a, b, c), (b, d, c))]))


def area(q):
    a, b, c = (q["P"][q["I"][:, k]] for k in range(3))
    return np.cross(b - a, c - a)[:, 2].sum() / 2


class RemainsTests(unittest.TestCase):
    def moves_with(self, q):
        right = (q["W"] * (q["J"] == 1)).sum(1)
        np.testing.assert_allclose(right, q["P"][:, 0], atol=1e-9)

    def test_a_cut_follows_its_line_through_the_triangles(self):
        q = sheet(8)
        q = remains.cut_along(q, 0.43 - q["P"][:, 0])
        self.assertAlmostEqual(0.43, area(q))
        self.assertAlmostEqual(0.43, q["P"][:, 0].max())
        self.moves_with(q)

    def test_a_finer_surface_is_the_same_surface(self):
        q = sheet(3)
        fine = remains.halved(q)
        self.assertEqual(4 * len(q["I"]), len(fine["I"]))
        self.assertAlmostEqual(1, area(fine))
        self.moves_with(fine)

    def test_pieces_lie_apart_on_their_sheet(self):
        pieces = [np.array([[0, 0], [w, h]]) for w, h in ((0.3, 0.1), (0.2, 0.2), (0.05, 0.4), (0.3, 0.3))]
        placed, _ = remains.laid_out(pieces, 256)
        self.assertTrue(all((p >= 0).all() and (p <= 1).all() for p in placed))
        for i, (a, b) in enumerate(placed):
            for c, d in placed[:i]:
                self.assertTrue((b < c).any() or (d < a).any())

    def test_a_face_keeps_its_blink_through_a_file(self):
        j = dict(asset={"version": "2.0"}, bufferViews=[], accessors=[], materials=[], skins=[{"inverseBindMatrices": 3}])
        buf = bytearray()
        rng = np.random.default_rng(1)
        # one array nothing uses comes first, so every number moves when the file is written
        unused, face, blink, _ = (append(j, buf, rng.random((n, k)).astype("<f4"), 5126, t) for n, k, t in ((9, 3, "VEC3"), (5, 3, "VEC3"), (5, 3, "VEC3"), (1, 16, "MAT4")))
        j["meshes"] = [{"primitives": [{"attributes": {"POSITION": face}, "targets": [{"POSITION": blink}]}]}]
        want = read(j, bytes(buf), blink)
        with tempfile.TemporaryDirectory() as d:
            write(Path(d) / "face.glb", j, bytes(buf))
            k, b = open_glb(Path(d) / "face.glb")
        np.testing.assert_array_equal(want, read(k, b, k["meshes"][0]["primitives"][0]["targets"][0]["POSITION"]))


if __name__ == "__main__":
    unittest.main()
