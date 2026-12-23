"""Tests of splat-finals' own rules: whose billboards a final stands in for, and which joint carries what a helper moves."""
import importlib.util
import json
import tempfile
import unittest
from pathlib import Path
from unittest import mock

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


class Carriers(unittest.TestCase):
    def test_a_helper_gives_what_it_moves_to_the_nearest_joint_that_is_none(self):
        names = ['pelvis', 'thigh_l', 'h_knee_l', 'hand_l', 'thumb_01_l', 'thumb_02_l', 'Skirt0_U']
        nodes = [{'children': [1, 3, 6]}, {'children': [2]}, {}, {'children': [4]}, {'children': [5]}, {}, {}]
        self.assertEqual([0, 1, 1, 3, 3, 3, 6], list(splat_hit_body.carriers({'nodes': nodes}, list(range(7)), names)))


if __name__ == '__main__':
    unittest.main()
