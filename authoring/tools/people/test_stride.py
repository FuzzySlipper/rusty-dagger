"""Tests of stride: how fast a clip travels, and that one travelling backwards is refused."""
import unittest

import numpy as np

import stride


def clip(sweep, carried=0.0):
    """A body whose one foot is planted for a second, sweeping sweep metres along z under hips that go carried metres."""
    data = [np.array([[0.0], [1.0]]), np.array([[0.0, 1.0, 0.0], [0.0, 1.0, carried]]), np.array([[0.0, -1.0, 0.0], [0.0, -1.0, sweep]])]
    gltf = {'nodes': [{'name': 'hips', 'children': [1]}, {'name': 'foot'}]}
    animation = {'samplers': [{'input': 0, 'output': 1}, {'input': 0, 'output': 2}],
                 'channels': [{'sampler': 0, 'target': {'node': 0, 'path': 'translation'}},
                              {'sampler': 1, 'target': {'node': 1, 'path': 'translation'}}]}
    return gltf, data.__getitem__, animation, ('foot',), 'hips'


class Travel(unittest.TestCase):
    def test_a_foot_sliding_back_carries_the_body_forward(self):
        self.assertAlmostEqual(2.0, stride.travel(*clip(-2.0)))

    def test_hips_that_go_along_do_not_change_what_the_foot_says(self):
        self.assertAlmostEqual(2.0, stride.travel(*clip(-2.0, carried=2.0)))

    def test_a_foot_sliding_forward_is_a_backwards_clip(self):
        with self.assertRaisesRegex(stride.Backwards, 'backwards'):
            stride.travel(*clip(2.0, carried=-2.0))


if __name__ == '__main__':
    unittest.main()
