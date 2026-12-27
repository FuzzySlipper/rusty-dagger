"""Tests of splat-finals' own rules: whose billboards a final stands in for, and which joint carries what a helper moves."""
import importlib.util
import json
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import numpy as np

import splat_hit_body

spec = importlib.util.spec_from_file_location('splat_finals', Path(__file__).with_name('splat-finals.py'))
finals = importlib.util.module_from_spec(spec)
spec.loader.exec_module(finals)


class References(unittest.TestCase):
    def test_a_keeper_takes_the_billboards_of_the_ids_merged_into_it(self):
        with tempfile.TemporaryDirectory() as scratch:
            folder = Path(scratch)
            (folder / 'NpcReferenceIds.txt').write_text(
                '# comment\n\n172 npc-flat-23331 npc-281\n340 npc-flat-45700\n128 npc-flat-23300\n553 town-witch-finder-male | Witch-finder (male)\n')
            (folder / 'NpcReferenceMerges.json').write_text(json.dumps({'npc-340': 'npc-172', 'npc-128': None}))
            names, flats = finals.references(folder)
        self.assertEqual([(182, 35), (357, 4)], flats['npc-172'])
        self.assertNotIn('npc-340', flats)
        self.assertNotIn('npc-128', flats)
        self.assertEqual('Witch-finder (male)', names['npc-553'])


class Drops(unittest.TestCase):
    def test_a_drop_folder_inside_the_art_pack_is_refused_before_anything_is_written(self):
        inside = finals.PACK / 'media/splat-people/bbsplat'
        with mock.patch('sys.argv', ['splat-finals.py', '--finals', str(inside)]), \
                mock.patch.object(finals.people, 'owned_container', side_effect=AssertionError('went on')):
            with self.assertRaisesRegex(SystemExit, 'inside the art pack'):
                finals.main()


class Strikes(unittest.TestCase):
    def clip(self, folder, way):
        """A pack of one clip that moves the pelvis by way, under a root that rests turned up on end as the finals' do."""
        times, places = np.linspace(0, 1, len(way)).astype('<f4'), np.array(way, '<f4')
        pack = Path(folder) / 'attack-sword-2.glb'
        finals.people.write_glb(pack, {
            'asset': {'version': '2.0'},
            'nodes': [{'name': 'Root', 'rotation': [-0.70710678, 0, 0, 0.70710678], 'children': [1]}, {'name': 'pelvis'}],
            'skins': [{'joints': [0, 1]}],
            'animations': [{'name': 'attack-sword-2', 'channels': [{'sampler': 0, 'target': {'node': 1, 'path': 'translation'}}],
                            'samplers': [{'input': 0, 'output': 1}]}],
            'accessors': [{'bufferView': 0, 'componentType': 5126, 'count': len(way), 'type': 'SCALAR'},
                          {'bufferView': 1, 'componentType': 5126, 'count': len(way), 'type': 'VEC3'}],
            'bufferViews': [{'buffer': 0, 'byteOffset': 0, 'byteLength': times.nbytes},
                            {'buffer': 0, 'byteOffset': times.nbytes, 'byteLength': places.nbytes}],
            'buffers': [{'byteLength': times.nbytes + places.nbytes}]}, times.tobytes() + places.tobytes())
        return pack

    def test_a_strike_that_walks_off_is_held_over_its_spot_and_keeps_its_rise_and_fall(self):
        # The root's turn makes the pelvis's own z the height, and its own -y the way forward.
        with tempfile.TemporaryDirectory() as folder:
            pack = self.clip(folder, [(0, .1, .9), (.4, -1, .8), (.9, -2.4, .95)])
            self.assertTrue(finals.held_in_place(pack))
            _, held = finals.strikes.joint_positions(*finals.strikes.read_glb(pack.read_bytes()))
        np.testing.assert_allclose(held[:, 1, [0, 2]], np.broadcast_to([0, -.1], (len(held), 2)), atol=1e-6)
        np.testing.assert_allclose([held[0, 1, 1], held[:, 1, 1].min(), held[-1, 1, 1]], [.9, .8, .95], atol=1e-6)

    def test_a_strike_that_lunges_and_comes_back_is_left_as_made(self):
        with tempfile.TemporaryDirectory() as folder:
            pack = self.clip(folder, [(0, 0, .9), (0, -.5, .9), (0, -.02, .9)])
            made = pack.read_bytes()
            self.assertFalse(finals.held_in_place(pack))
            self.assertEqual(made, pack.read_bytes())


class Carriers(unittest.TestCase):
    def test_a_helper_gives_what_it_moves_to_the_nearest_joint_that_is_none(self):
        names = ['pelvis', 'thigh_l', 'h_knee_l', 'hand_l', 'thumb_01_l', 'thumb_02_l', 'Skirt0_U']
        nodes = [{'children': [1, 3, 6]}, {'children': [2]}, {}, {'children': [4]}, {'children': [5]}, {}, {}]
        self.assertEqual([0, 1, 1, 3, 3, 3, 6], list(splat_hit_body.carriers({'nodes': nodes}, list(range(7)), names)))


if __name__ == '__main__':
    unittest.main()
