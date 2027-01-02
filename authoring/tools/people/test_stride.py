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

    def test_a_foot_swung_low_is_not_planted(self):
        """Two feet take turns: each slides back at 1 m/s for 0.4 s, then swings on for longer, a centimetre off the ground."""
        def foot(*keys):
            keys = np.array(keys)
            return keys[:, :1], np.c_[np.zeros(len(keys)), keys[:, 1:]]

        data = [*foot((0, -1, 0.2), (0.4, -1, -0.2), (0.45, -0.99, -0.17), (1, -0.99, 0.2)),
                *foot((0, -0.99, -0.13), (0.45, -0.99, 0.17), (0.5, -1, 0.2), (0.9, -1, -0.2), (0.95, -0.99, -0.17), (1, -0.99, -0.13))]
        gltf = {'nodes': [{'name': 'hips', 'children': [1, 2]}, {'name': 'left'}, {'name': 'right'}]}
        animation = {'samplers': [{'input': 0, 'output': 1}, {'input': 2, 'output': 3}],
                     'channels': [{'sampler': at, 'target': {'node': at + 1, 'path': 'translation'}} for at in (0, 1)]}
        self.assertAlmostEqual(1.0, stride.travel(gltf, data.__getitem__, animation, ('left', 'right'), 'hips'))

    def test_a_foot_lowest_as_it_swings_forward_is_planted_where_it_slides_back(self):
        """A trotting hoof, whose joint dips 3 cm under where it is planted as it lands."""
        gltf, data, animation, feet, hips = clip(-1.0)
        keys = [np.array([[0.0], [0.6], [0.8], [1.0]]), np.array([[0.0, -1.0, 0.3], [0.0, -1.0, -0.3], [0.0, -1.03, 0.0], [0.0, -1.0, 0.3]])]
        animation['samplers'][1] = {'input': 3, 'output': 4}
        stands = np.array([[0.0], [1.0]]), np.array([[0.0, -1.0, 1.0], [0.0, -1.0, 0.0]])
        gltf['nodes'][0]['children'], gltf['nodes'][1:] = [1, 2, 3], [{'name': 'hoof'}, {'name': 'other'}, {'name': 'third'}]
        animation['samplers'] += [{'input': 5, 'output': 6}]
        animation['channels'] += [{'sampler': 2, 'target': {'node': at, 'path': 'translation'}} for at in (2, 3)]
        every = [*(data(at) for at in range(3)), *keys, *stands]
        self.assertAlmostEqual(1.0, stride.travel(gltf, every.__getitem__, animation, ('hoof', 'other', 'third'), hips))


if __name__ == '__main__':
    unittest.main()
