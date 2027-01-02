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


class LivingSkins(unittest.TestCase):
    def test_a_living_skin_takes_its_paint_out_of_the_body_and_the_rest_reads_as_before(self):
        sheet = finals.Image.new('RGBA', (64, 64), (200, 100, 0, 90))
        picture = finals.io.BytesIO()
        sheet.save(picture, 'PNG')
        picture = picture.getvalue()
        before, after = np.arange(5, dtype='<f4').tobytes(), np.arange(7, dtype='<f4').tobytes()
        data = before + picture + b'\0' * (-len(picture) % 4) + after
        views = [{'buffer': 0, 'byteOffset': 0, 'byteLength': 20}, {'buffer': 0, 'byteOffset': 20, 'byteLength': len(picture)},
                 {'buffer': 0, 'byteOffset': len(data) - 28, 'byteLength': 28}]
        stated = {'kind': 'fire', 'values': [], 'pace': [1, 1, 1]}
        gltf = {'asset': {'version': '2.0', 'extras': {'living': stated}}, 'meshes': [{'primitives': [{'attributes': {}, 'material': 0}]}],
                'materials': [{'pbrMetallicRoughness': {'baseColorTexture': {'index': 0}}}], 'textures': [{'source': 0}],
                'images': [{'bufferView': 1, 'mimeType': 'image/png'}], 'bufferViews': views, 'buffers': [{'byteLength': len(data)}]}
        with tempfile.TemporaryDirectory() as folder:
            folder = Path(folder)
            body, paint = folder / 'body.glb', folder / 'paint.png'
            finals.people.write_glb(body, gltf, data)
            self.assertEqual(stated, finals.living(body, paint))
            self.assertEqual(picture, paint.read_bytes())
            left, binary = finals.people.read_glb(body)
            self.assertIsNone(finals.living(body, folder / 'none.png'))
        part = [binary[v['byteOffset']:v['byteOffset'] + v['byteLength']] for v in left['bufferViews']]
        self.assertEqual((before, after), (part[0], part[2]))
        small = finals.Image.open(finals.io.BytesIO(part[1]))
        self.assertEqual(((4, 4), (200, 100, 0)), (small.size, small.getpixel((0, 0))))

    def test_a_townspersons_skin_follows_their_glb_as_it_is_given_changed_and_taken_away(self):
        sheet = finals.io.BytesIO()
        finals.Image.new('RGBA', (8, 8), (200, 100, 0, 90)).save(sheet, 'PNG')
        sheet = sheet.getvalue() + b'\0' * (-len(sheet.getvalue()) % 4)
        parts = [np.array([[0, 0, 0], [1, 0, 0], [0, 2, 0]], '<f4').tobytes(), np.arange(3, dtype='<u4').tobytes(), np.eye(4, dtype='<f4').tobytes(), sheet]
        views = [{'buffer': 0, 'byteOffset': sum(map(len, parts[:at])), 'byteLength': len(part)} for at, part in enumerate(parts)]
        gltf = {'nodes': [{'name': 'pelvis', 'mesh': 0, 'skin': 0}], 'skins': [{'joints': [0], 'inverseBindMatrices': 2}],
                'meshes': [{'primitives': [{'attributes': {'POSITION': 0}, 'indices': 1, 'material': 0}]}],
                'materials': [{'pbrMetallicRoughness': {'baseColorTexture': {'index': 0}}}], 'textures': [{'source': 0}], 'images': [{'bufferView': 3}],
                'accessors': [{'bufferView': 0, 'componentType': 5126, 'count': 3, 'type': 'VEC3'}, {'bufferView': 1, 'componentType': 5125, 'count': 3, 'type': 'SCALAR'},
                              {'bufferView': 2, 'componentType': 5126, 'count': 1, 'type': 'MAT4'}],
                'animations': [{'name': name, 'channels': [], 'samplers': []} for name in ('idle', 'walk')],
                'bufferViews': views, 'buffers': [{'byteLength': sum(map(len, parts))}]}
        art = {'splatPeople': {'characters': {'382': {'name': 'A man', 'archive': 382}}}, 'splatEnemies': {'characters': {}}}
        with tempfile.TemporaryDirectory() as root:
            root = Path(root)
            folder, scratch = root / 'npc-382', root / 'scratch'
            folder.mkdir()
            scratch.mkdir()

            def shipped(skin):
                finals.people.write_glb(folder / 'npc-382.glb', gltf | {'asset': {'version': '2.0'} | ({'extras': {'living': skin}} if skin else {})}, b''.join(parts))
                finals.publish(folder, art, ({}, {}), 'rusty', scratch)
                return art['splatPeople']['characters']['382']

            with mock.patch.multiple(finals, PACK=root, palette=mock.DEFAULT, clip_entry=lambda name, pack: name), \
                    mock.patch.multiple(finals.people, ANIMATIONS=root, clip_pack=mock.DEFAULT, entry=lambda path, _=None: {'path': path.name}), \
                    mock.patch.object(finals.hit_body, 'fit'), mock.patch.object(finals.stride, 'travel', return_value=1.2), \
                    mock.patch.object(finals.subprocess, 'run', return_value=mock.Mock(returncode=0)):
                self.assertNotIn('living', shipped(None))
                for pace in ([1, 1, 1], [1, 2, 3]):
                    skin = {'kind': 'fire', 'values': [], 'pace': pace}
                    given = shipped(skin)
                    self.assertEqual(skin | {'paint': {'path': '382.living.png'}}, given['living'])
                    self.assertEqual({'idle', 'walk'}, set(given['clips']))
                    self.assertEqual({'path': 'living.wgsl'}, art['livingShader'])
                    self.assertIn('382.living.png', finals.media(art))
                self.assertNotIn('living', shipped(None))
                self.assertNotIn('382.living.png', finals.media(art))


class MeshFinals(unittest.TestCase):
    def test_a_mesh_final_ships_its_body_without_its_clips_or_their_data(self):
        parts = {'clip': np.full(64, 9, '<f4'), 'place': np.arange(9, dtype='<f4'), 'index': np.arange(3, dtype='<u4'), 'bind': np.eye(4, dtype='<f4').ravel()}
        views, data = [], b''
        for part in parts.values():
            views.append({'buffer': 0, 'byteOffset': len(data), 'byteLength': part.nbytes})
            data += part.tobytes()
        with tempfile.TemporaryDirectory() as folder:
            core, scratch = Path(folder) / 'npc-1.glb', Path(folder) / 'scratch'
            scratch.mkdir()
            finals.people.write_glb(core, {
                'asset': {'version': '2.0'}, 'nodes': [{'name': 'pelvis', 'mesh': 0, 'skin': 0}],
                'meshes': [{'primitives': [{'attributes': {'POSITION': 1}, 'indices': 2}]}],
                'skins': [{'joints': [0], 'inverseBindMatrices': 3}],
                'animations': [{'name': 'idle', 'channels': [], 'samplers': [{'input': 0, 'output': 0}]}],
                'accessors': [{'bufferView': 0, 'componentType': 5126, 'count': 64, 'type': 'SCALAR'},
                              {'bufferView': 1, 'componentType': 5126, 'count': 3, 'type': 'VEC3'},
                              {'bufferView': 2, 'componentType': 5125, 'count': 3, 'type': 'SCALAR'},
                              {'bufferView': 3, 'componentType': 5126, 'count': 1, 'type': 'MAT4'}],
                'bufferViews': views, 'buffers': [{'byteLength': len(data)}]}, data)
            gltf, accessor = splat_hit_body.read_glb(finals.without_clips(core, scratch))
        self.assertNotIn('animations', gltf)
        self.assertEqual(sum(parts[part].nbytes for part in ('place', 'index', 'bind')), gltf['buffers'][0]['byteLength'])
        primitive = gltf['meshes'][0]['primitives'][0]
        np.testing.assert_array_equal(parts['place'].reshape(3, 3), accessor(primitive['attributes']['POSITION']))
        np.testing.assert_array_equal(parts['index'], accessor(primitive['indices']).ravel())
        np.testing.assert_array_equal(np.eye(4), accessor(gltf['skins'][0]['inverseBindMatrices']).reshape(4, 4))

    def test_a_mesh_bodys_paint_slot_is_its_own_primitives_place_among_the_materials_drawn(self):
        self.assertEqual(1, finals.paint_slot({'meshes': [{'primitives': [{'material': 3}, {'material': 1}, {}]}]}))


class Gaits(unittest.TestCase):
    def published(self, clips, joints, travel):
        """the character made of a body with these clips and joints, each clip's speed being what `travel` says"""
        made = {'asset': {}, 'skins': [{}], 'nodes': [{'name': name} for name in joints], 'animations': [{'name': name} for name in clips],
                'meshes': [{'primitives': [{'attributes': {'POSITION': 0}}]}]}
        before = {'name': 'Imp', 'role': 'melee', 'bindings': [{'mobile': 1}], 'scale': 2.0}
        art = {'splatPeople': {'characters': {}}, 'splatEnemies': {'characters': {'creature-001': before}}}
        with tempfile.TemporaryDirectory() as scratch:
            folder = Path(scratch) / 'creature-001'
            folder.mkdir()
            (folder / 'creature-001.glb').touch()
            with mock.patch.multiple(finals, PACK=Path(scratch), rig=mock.DEFAULT, palette=mock.DEFAULT, paint_slot=mock.DEFAULT,
                                     clip_entry=lambda name, pack: name, without_clips=lambda core, _: core), \
                    mock.patch.multiple(finals.people, ANIMATIONS=Path(scratch), clip_pack=mock.DEFAULT, entry=mock.DEFAULT, read_glb=lambda _: ({'asset': {}}, b'')), \
                    mock.patch.multiple(finals.hit_body, read_glb=lambda _: (made, lambda _: np.zeros((1, 3))), fit=mock.DEFAULT), \
                    mock.patch.object(finals.stride, 'travel', side_effect=travel), \
                    mock.patch.object(finals.subprocess, 'run', return_value=mock.Mock(returncode=0)):
                finals.rig.return_value = {'pelvis': np.zeros(3)}
                finals.publish(folder, art, ({}, {}), 'rusty', Path(scratch))
        return art['splatEnemies']['characters']['creature-001']

    def test_a_flyer_keeps_its_perch_and_has_no_speed_read_off_its_hanging_feet(self):
        clips = ('idle', 'walk', 'attack-melee', 'perch', 'take-off', 'land')
        character = self.published(clips, finals.FEET[-1], AssertionError('measured a flyer'))
        self.assertEqual(set(clips), set(character['clips']))
        self.assertEqual({}, character['fits'])
        self.assertEqual(2.0, character['scale'])

    def test_a_beasts_speed_is_read_off_the_feet_it_has(self):
        read = []
        travel = lambda gltf, accessor, clip, feet, hips: read.append(feet) or 1.5
        hooves, paws, soles = finals.FEET
        for joints, feet in ((soles, soles), (paws, paws), (soles + hooves, hooves)):
            character = self.published(('idle', 'walk', 'attack-melee'), joints, travel)
            self.assertEqual(feet, read.pop())
            self.assertEqual(1.5, character['fits']['walk']['speed'])

    def test_one_with_no_known_feet_ships_with_no_speed(self):
        character = self.published(('idle', 'walk', 'attack-melee'), ('leg',), AssertionError('measured a spider'))
        self.assertEqual({}, character['fits'])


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

    def test_one_on_a_horses_legs_is_held_by_the_horse_and_not_by_the_rider(self):
        with tempfile.TemporaryDirectory() as folder:
            pack = self.clip(folder, [(0, .1, .9), (.9, -2.4, .95)])
            gltf, data = finals.people.read_glb(pack)
            gltf['nodes'][1]['name'] = finals.HAUNCHES
            gltf['nodes'][1]['children'] = [2]
            gltf['nodes'].append({'name': finals.HIPS})
            finals.people.write_glb(pack, gltf, data)
            self.assertTrue(finals.held_in_place(pack))

    def test_a_beast_without_a_pelvis_is_held_by_the_joint_that_carries_it(self):
        with tempfile.TemporaryDirectory() as folder:
            pack = self.clip(folder, [(0, .1, .9), (.9, -2.4, .95)])
            gltf, data = finals.people.read_glb(pack)
            gltf['nodes'][1]['name'] = 'Spine_0'
            finals.people.write_glb(pack, gltf, data)
            self.assertTrue(finals.held_in_place(pack))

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
