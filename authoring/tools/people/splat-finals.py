#!/usr/bin/env python3
"""splat-finals: every finished NPC body, cards over a mesh or a mesh alone, into the art pack, each on its own skeleton with its own clips.

A final is a folder npc-NNN or creature-NNN in FINALS (Asset Studio's scripts/sync_splat_finals.py files them, approved by Patch): a
*.bbsplat.json and the three files it names, the `core` (the skinned mesh, whose clips are made on its joints), the `body` (its
billboard cards) and their `atlas`. This packs them into the one GLB the Engine draws with asset-studio's pack_engine_glb.py
(ASSET_STUDIO, default ~/dev/asset-studio). A mesh final has no *.bbsplat.json: its npc-NNN.glb is the whole of it, a skinned
mesh in one mesh, the body's own primitive first, with its clips. To add one, drop its folder there and run this: it takes every final each time, and
needs nothing said about any one of them. FINALS is outside the art pack because its files don't ship: `ship art` refuses media
the payload does not name, and a release would pack them.

Where a final goes follows from its id:

  a townsperson   the splatPeople character of that id, or of the classic archive NNN: its walkers walk and stand in the final's
                  own walk and idle, in place of the body, fits, eyes and colour variants it had
  a fighter       the splatEnemies character whose role is not `static`: keeps its name, role and bindings, and fights in the
                  final's own clips, at the `scale` it had. One without an attack clip keeps the body it has. State a new one,
                  such as a hire who binds no mobile, in the payload as just its name, role and bindings
  anyone else     a `static` splatEnemies character, who stands or sits in the final's idle. It draws whoever content names
                  npc-NNN as their look, and, by its `scenery`, everyone placed as one of its classic billboards

The classic billboards of an NPC have one home, src/Daggerfall.Source.Tool/ReferenceExports: NpcReferenceIds.txt gives each
number its flats and NpcReferenceMerges.json the numbers merged into another. This states them in the payload from there.

Clips are exported from the core by the name the game plays each by (CLIPS, or a clip the core already names so) into
animations.rpak, with the speed a walk or run travels measured from its planted feet, unless it flies. A final is left out, and the reason
said, when it has no skeleton or no idle, when its walk or run travels backwards, when its body's joints are not its core's,
when it does not stand on y = 0, or when the Engine refuses it; whoever it would draw keeps what draws them today. A strike clip states where it coils and makes contact
(strike_marks.py), and each body the boxes it is hit by (splat_hit_body.py). A skin that lives says how in its GLB. A strike clip that walks off is held over the
spot it begins on (held_in_place).

The GLBs are art and never live in Git: commit the payload, then publish with `scripts/data-sync.sh ship art` and
`scripts/data-sync.sh ship animations.rpak`. It packs animations.rpak, so the checkout needs a local/data of its own.

    authoring/tools/people/splat-finals.py [--finals DIR]
"""
import argparse
import importlib.util
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np
from PIL import Image

import splat_hit_body as hit_body
import strike_marks as strikes
import stride

ROOT = Path(__file__).resolve().parents[3]
PACK = ROOT / 'content/worldrpg/packs/daggerfall.art-replacements'
FINALS = Path('/mnt/den-nas-backup/data/rusty-dagger/assets/splat-people-finals')
PACKER = Path(os.environ.get('ASSET_STUDIO') or Path.home() / 'dev/asset-studio') / 'workers/py/bbsplat'
REFERENCE = ROOT / 'src/Daggerfall.Source.Tool/ReferenceExports'
CLIP_FOLDER = 'splat-finals'
# The clips a core names otherwise than the game does, the first found taken.
CLIPS = {'idle': ('Standing-Idle', 'Seated-Idle'), 'walk': ('Meshy-Walk', 'Walk'), 'run': ('Meshy-Run',)}
ATTACKS = ('attack-sword', 'attack-sword-2', 'attack-melee', 'attack-melee-2', 'attack-cast', 'attack-bow')
# What a flyer has beside them: its rest on the ground, and the ways up and down.
PERCHES = ('perch', 'take-off', 'land')
# What each sort of figure plays, of the clips its core has.
WALKER = ('idle', 'walk')
STANDING = ('idle', 'look')
# A mesh final holds only the clips made to ship, so one who stands keeps his walk for whatever moves him.
STANDING_MESH = (*STANDING, 'walk')
FIGHTER = ('idle', 'combat-idle', 'mage-idle', 'walk', 'run', 'look', 'hurt', 'death', *ATTACKS, *PERCHES)
TRAVELS = ('walk', 'run')
# The joints that touch the ground, which a stride is measured by (stride.py), for each sort of body, and the one that carries it.
FEET = (('steed_lf_4', 'steed_rf_4', 'steed_lh_4', 'steed_rh_4'), ('front_paw_l', 'front_paw_r', 'hind_paw_l', 'hind_paw_r'), ('ball_l', 'ball_r'))
# what carries one on a horse's legs, whose own pelvis rides on it
HAUNCHES = 'steed_hips'
HIPS = 'pelvis'
# How far from where it began a strike may end, in metres.
HOME = 0.25
# How far off the floor a body may stand, and off its core's joints its own may lie, in metres.
FLOOR = 0.03
RIG = 1e-5


def sibling(name):
    """A sibling tool written as a script (its file name has a hyphen), loaded as a module."""
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'), Path(__file__).with_name(f'{name}.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


people = sibling('splat-people')
hybrids = sibling('splat-hybrids')


class LeftOut(Exception):
    """Why a final is not published."""


def references(folder=REFERENCE):
    """Each NPC id's display name (or None) and classic billboards (archive, record), those of the ids merged into it included."""
    names, flats = {}, {}
    for line in (folder / 'NpcReferenceIds.txt').read_text().splitlines():
        if not line.strip() or line.startswith('#'):
            continue
        sources, _, name = line.partition('|')
        number, *sources = sources.split()
        names[f'npc-{number}'] = name.strip() or None
        # A flat's number is the classic one: its archive above the low seven bits, which are its record.
        flats[f'npc-{number}'] = [(int(m[1]) >> 7, int(m[1]) & 127) for s in sources if (m := re.fullmatch(r'npc-flat-(\d+)', s))]
    for merged, keeper in json.loads((folder / 'NpcReferenceMerges.json').read_text()).items():
        taken = flats.pop(merged, [])
        if keeper:
            flats.setdefault(keeper, []).extend(taken)
    return names, {cid: sorted(set(records)) for cid, records in flats.items()}


def rig(gltf, accessor):
    """Each skin joint's rest (translation, rotation) and inverse bind, by name."""
    skin = gltf['skins'][0]
    binds = accessor(skin['inverseBindMatrices'])
    return {gltf['nodes'][node]['name']: np.r_[gltf['nodes'][node].get('translation', [0, 0, 0]),
                                               gltf['nodes'][node].get('rotation', [0, 0, 0, 1]), binds[index]]
            for index, node in enumerate(skin['joints'])}


def palette(gltf, binary):
    """The colours of the body's own paint: its base texture's and its cards' tiles, by how solid each texel is."""
    rng = np.random.default_rng(12163)
    texels = []
    for image in gltf['images']:
        view = gltf['bufferViews'][image['bufferView']]
        start = view.get('byteOffset', 0)
        pixels = np.asarray(Image.open(io.BytesIO(binary[start:start + view['byteLength']])).convert('RGBA'), np.float64).reshape(-1, 4)
        pixels = pixels[pixels[:, 3] > 127]
        texels.append(pixels[rng.choice(len(pixels), min(len(pixels), 8000), replace=False)])
    texels = np.concatenate(texels)
    return people.paints(texels[:, :3], texels[:, 3] / 255)


def skirt(gltf):
    """The long skirt the body carries on joints of its own, which its asset.extras.skirt states as the payload does, or None."""
    return gltf['asset'].get('extras', {}).get('skirt')


def packed(manifest, scratch):
    """The one GLB the Engine draws, packed in scratch from the manifest's core, cards and atlas."""
    body = scratch / f'{manifest.parent.name}.glb'
    run = subprocess.run([sys.executable, '-m', 'bbsplat_gsplat.pack_engine_glb', str(manifest), str(body)], cwd=PACKER,
                         capture_output=True, text=True)
    if run.returncode:
        raise LeftOut(f'it does not pack: {run.stderr[-600:]}')
    return body


def without_clips(core, scratch):
    """A mesh final's body: its GLB less its clips and their data, which ship in packs of their own."""
    gltf, binary = people.read_glb(core)
    gltf.pop('animations', None)
    primitives = [primitive for mesh in gltf['meshes'] for primitive in mesh['primitives']]
    accessors = sorted({index for primitive in primitives for index in (*primitive['attributes'].values(), primitive['indices'])}
                       | {skin['inverseBindMatrices'] for skin in gltf['skins']})
    kept = [gltf['accessors'][index] for index in accessors] + gltf.get('images', [])
    views, data = {}, bytearray()
    for index in sorted({holder['bufferView'] for holder in kept}):
        view = gltf['bufferViews'][index]
        start = view.get('byteOffset', 0)
        data += b'\0' * (-len(data) % 4)
        views[index] = (len(views), view | {'byteOffset': len(data)})
        data += binary[start:start + view['byteLength']]
    for holder in kept:
        holder['bufferView'] = views[holder['bufferView']][0]
    place = {index: at for at, index in enumerate(accessors)}
    for primitive in primitives:
        primitive['attributes'] = {name: place[index] for name, index in primitive['attributes'].items()}
        primitive['indices'] = place[primitive['indices']]
    for skin in gltf['skins']:
        skin['inverseBindMatrices'] = place[skin['inverseBindMatrices']]
    gltf |= {'accessors': kept[:len(accessors)], 'bufferViews': [view for _, view in views.values()], 'buffers': [{'byteLength': len(data)}]}
    body = scratch / f'{core.stem}.glb'
    people.write_glb(body, gltf, bytes(data))
    return body


def living(body, paint):
    """How the skin of a body that lives does so (its asset.extras.living), taken out of it for the payload, or None. The game's
    shader draws it from its paint as a picture of its own, so that comes out into `paint`, and the body keeps its mean colour."""
    gltf, binary = people.read_glb(body)
    stated = gltf['asset'].get('extras', {}).pop('living', None)
    if stated is None:
        return None
    drawn = gltf['materials'][gltf['meshes'][0]['primitives'][0]['material']]['pbrMetallicRoughness']['baseColorTexture']['index']
    image = gltf['images'][gltf['textures'][drawn]['source']]
    view = gltf['bufferViews'][image['bufferView']]
    picture = binary[view['byteOffset']:view['byteOffset'] + view['byteLength']]
    sheet = Image.open(io.BytesIO(picture))
    if sheet.mode != 'RGBA':
        raise LeftOut(f'its skin lives, and its paint is {sheet.mode}, without the alpha that says where')
    paint.write_bytes(picture)
    mean = io.BytesIO()
    sheet.convert('RGB').resize((4, 4), Image.BOX).save(mean, 'PNG')
    data = binary[:view['byteOffset']] + mean.getvalue()
    data += b'\0' * (-len(data) % 4)
    gone = len(data) - (end := view['byteOffset'] + view['byteLength'] + -(view['byteOffset'] + view['byteLength']) % 4)
    for other in gltf['bufferViews']:
        if other.get('byteOffset', 0) >= end:
            other['byteOffset'] += gone
    view['byteLength'] = len(mean.getvalue())
    data += binary[end:]
    gltf['buffers'] = [{'byteLength': len(data)}]
    people.write_glb(body, gltf, data)
    return stated


def held_in_place(pack):
    """Holds a strike clip that ends more than HOME from where it began over the spot it begins on: its pelvis keeps its rise
    and fall and none of its way over the ground. The game's actor stands still while it strikes, so a clip that steps on
    would carry the drawn body through whoever it strikes (rusty-dagger #11354, #13015). One that lunges and comes back keeps
    its lunge. Returns whether it held it."""
    gltf, binary = people.read_glb(pack)
    nodes, animation = gltf['nodes'], gltf['animations'][0]
    parent = {child: index for index, node in enumerate(nodes) for child in node.get('children', [])}
    named = {node.get('name'): index for index, node in enumerate(nodes)}
    moves = {(channel['target'].get('node'), channel['target']['path']): channel['sampler'] for channel in animation['channels']}
    hips = named.get(HAUNCHES, named.get(HIPS))
    if hips is None:
        # a beast with neither is carried by the joint above all others that move
        hips = next(iter(moves))[0]
        while any((parent.get(hips), path) in moves for path in ('translation', 'rotation')):
            hips = parent[hips]
    turn, above = np.eye(3), parent.get(hips)
    while above is not None:
        if any((above, path) in moves for path in ('translation', 'rotation', 'scale')) or 'scale' in nodes[above]:
            raise LeftOut(f'its {animation["name"]} moves {nodes[above].get("name")}, above its {nodes[hips]["name"]}')
        turn = strikes.quat_matrix(np.array(nodes[above].get('rotation', [0, 0, 0, 1]), float)) @ turn
        above = parent.get(above)
    if (hips, 'translation') not in moves:
        return False
    index = animation['samplers'][moves[hips, 'translation']]['output']
    accessor = gltf['accessors'][index]
    view = gltf['bufferViews'][accessor['bufferView']]
    at = view.get('byteOffset', 0) + accessor.get('byteOffset', 0)
    values = np.frombuffer(binary, '<f4', 3 * accessor['count'], at).reshape(-1, 3)
    way = (values - values[0]) @ turn.T
    way[:, 1] = 0
    if np.linalg.norm(way[-1]) <= HOME:
        return False
    if sum(sampler['output'] == index for sampler in animation['samplers']) != 1:
        raise LeftOut(f'its {animation["name"]} shares its {nodes[hips]["name"]}\'s way with another joint')
    held = (values - way @ turn).astype('<f4')
    for key, pick in (('min', held.min(0)), ('max', held.max(0))):
        if key in accessor:
            accessor[key] = [float(value) for value in pick]
    people.write_glb(pack, gltf, binary[:at] + held.tobytes() + binary[at + held.nbytes:])
    return True


def clip_entry(name, pack):
    """A clip pack's entry; a strike's marks are those of its motion as made, before it is held in place."""
    marks = {}
    if name in strikes.STRIKES:
        marks = {'strike': strikes.marks(pack.read_bytes())}
        held_in_place(pack)
    return people.entry(pack, people.ANIMATIONS) | marks


def paint_slot(gltf):
    """The Engine's slot for the paint of a mesh body, whose own primitive is its first: the material's place among those drawn."""
    drawn = {primitive['material'] for mesh in gltf['meshes'] for primitive in mesh['primitives'] if 'material' in primitive}
    return sorted(drawn).index(gltf['meshes'][0]['primitives'][0]['material'])


def publish(folder, art, references_, rusty, scratch):
    """Writes one final's body and clips, and its character into the payload's art; returns what it did, or raises LeftOut."""
    cid = folder.name
    names, flats = references_
    manifest = next(iter(sorted(folder.glob('*.bbsplat.json'))), None)
    core = folder / (json.loads(manifest.read_text()).get('core', '') if manifest else f'{cid}.glb')
    if not core.is_file():
        raise LeftOut('it names no core to take clips from')
    made, made_accessor = hit_body.read_glb(core)
    if not made.get('skins'):
        raise LeftOut('it has no skeleton')

    walkers, fighters = art['splatPeople']['characters'], art['splatEnemies']['characters']
    archive = int(cid.removeprefix('npc-')) if cid.startswith('npc-') else None
    walker = cid if cid in walkers else next((k for k, c in walkers.items() if archive and c.get('archive') == archive), None)
    before = walkers[walker] if walker else fighters.get(cid)
    fights = not walker and bool(before and before['role'] != 'static')

    clips = {animation['name']: animation for animation in made.get('animations', [])}
    plays = {}
    for name in WALKER if walker else FIGHTER if fights else STANDING if manifest else STANDING_MESH:
        if found := next((clip for clip in (name, *CLIPS.get(name, ())) if clip in clips), None):
            plays[name] = found
    if 'idle' not in plays and 'perch' not in plays:
        raise LeftOut('it has no idle')
    if walker and 'walk' not in plays:
        raise LeftOut('a townsperson walks, and it has no walk')
    if fights and not {'attack-sword', 'attack-melee'} & set(plays):
        raise LeftOut('a fighter strikes, and it has no attack-sword or attack-melee')
    speeds = {}
    feet = next((feet for feet in FEET if {node.get('name') for node in made['nodes']} >= set(feet)), None)
    # a flyer's feet hang, so its clips say nothing of its speed
    for name in set(plays) & set(TRAVELS) if feet and 'take-off' not in plays else ():
        try:
            speeds[name] = round(stride.travel(made, made_accessor, clips[plays[name]], feet, HIPS), 4)
        except stride.Backwards as reason:
            raise LeftOut(f'its {name} ({plays[name]}) runs the wrong way: {reason}') from reason

    body = packed(manifest.resolve(), scratch) if manifest else without_clips(core, scratch)
    gltf, accessor = hit_body.read_glb(body)
    mine, its = rig(gltf, accessor), rig(made, made_accessor)
    if set(mine) != set(its) or max(np.abs(mine[joint] - its[joint]).max() for joint in mine) > RIG:
        raise LeftOut('its joints are not where its core has them, so the clips would not fit it')
    low = min(accessor(p['attributes']['POSITION'])[:, 1].min() for p in gltf['meshes'][0]['primitives'] if p.get('mode', 4) == 4)
    if abs(low) > FLOOR:
        raise LeftOut(f'its lowest point is {low:.2f} m, not on the floor')
    colours = palette(*people.read_glb(body))
    paint = scratch / f'{cid}.living.png'
    skin = living(body, paint)
    check = subprocess.run([str(rusty), 'asset', 'check', str(body)], capture_output=True, text=True)
    if check.returncode:
        raise LeftOut(f'the Engine refuses it: {check.stdout[-800:]}{check.stderr[-400:]}')

    out = PACK / (f'media/splat-people/hybrid/{walker}.glb' if walker else f'media/splat-enemies/{cid}.hybrid.glb')
    out.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(body, out)
    if skin:
        skin['paint'] = people.entry(Path(shutil.copyfile(paint, out.with_name(f'{walker or cid}.living.png'))))
    packs, fits = {}, {}
    for name, clip in plays.items():
        pack = people.ANIMATIONS / CLIP_FOLDER / cid / f'{name}.glb'
        pack.parent.mkdir(parents=True, exist_ok=True)
        people.clip_pack(core, name, pack, {}, clip)
        packs[name] = clip_entry(name, pack)
        if name in speeds:
            fits[name] = {'k': 1, 'A': 0, 'speed': speeds[name]}
        elif walker:
            fits[name] = {'k': 1, 'A': 0}

    character = {'name': before['name'] if before else names.get(cid) or cid}
    if walker:
        character |= {'archive': before.get('archive'), 'hybrid': people.entry(out)}
    else:
        character |= {'role': before['role'] if before else 'static', 'bindings': before['bindings'] if before else [],
                      'bodies': {'hybrid': people.entry(out)}}
        if before and 'scale' in before:
            character['scale'] = before['scale']
        if not fights and flats.get(cid):
            character['scenery'] = [{'archive': archive, 'record': record} for archive, record in flats[cid]]
    character |= {'clips': packs, 'fits': fits, 'palette': colours, 'hitBody': hit_body.fit(body)}
    if worn := skirt(gltf):
        character['skirt'] = worn
    if gltf['asset'].get('extras', {}).get('fallsByClip'):
        character['fallsByClip'] = True
    if not manifest:
        character['paintSlot'] = paint_slot(gltf)
    if skin:
        character['living'] = skin
        art['livingShader'] = people.entry(PACK / 'media/splat-enemies/living.wgsl')
    (walkers if walker else fighters)[walker or cid] = character
    return (f'{"townsperson " + walker if walker else character["role"]}; {", ".join(f"{name} ({clip})" for name, clip in plays.items())}'
            + (f'; billboards {", ".join(f"{a}-{r}" for a, r in flats[cid])}' if 'scenery' in character else ''))


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument('--finals', type=Path, default=FINALS, help='the finals, a folder npc-NNN or creature-NNN each')
    args = parser.parse_args()
    if args.finals.resolve().is_relative_to(PACK.resolve()):
        raise SystemExit(f'{args.finals} is inside the art pack: ship art would refuse these sources, and a release would pack them. '
                         f'Drop finals in {FINALS}')
    people.owned_container()
    payload_path = PACK / 'payload.json'
    payload = json.loads(payload_path.read_text())
    art = payload['artReplacements']
    before = media(art)
    shutil.rmtree(people.ANIMATIONS / CLIP_FOLDER, ignore_errors=True)
    folders = sorted(folder for folder in args.finals.iterdir() if re.fullmatch(r'(npc|creature)-\d+', folder.name) and folder.is_dir())
    if not folders:
        raise SystemExit(f'{args.finals} holds no finals')
    known, rusty, left = references(), hybrids.pinned_rusty(), []
    with tempfile.TemporaryDirectory() as scratch:
        for folder in folders:
            try:
                print(f'{folder.name}: {publish(folder, art, known, rusty, Path(scratch))}')
            except LeftOut as reason:
                left.append(f'{folder.name}: left out, {reason}')
    people.pack_animations(payload)
    payload_path.write_text(json.dumps(payload, indent=1, ensure_ascii=False) + '\n')
    # A body a final took the place of would be media the payload does not name, which ship art refuses.
    for path in before - media(art):
        (ROOT / 'content' / path).unlink(missing_ok=True)
    print(*left, sep='\n')
    print(f'stated {len(folders) - len(left)} finals and packed {people.CONTAINER.relative_to(ROOT)}; commit the payload, then '
          'scripts/data-sync.sh ship art and scripts/data-sync.sh ship animations.rpak')


def media(art):
    """The body files the two sections name."""
    found = set()
    for character in [*art['splatPeople']['characters'].values(), *art['splatEnemies']['characters'].values()]:
        bodies = [character.get('body'), character.get('hybrid'), character.get('living', {}).get('paint'), *character.get('bodies', {}).values(),
                  *(variant.get(key) for variant in character.get('variants', []) for key in ('body', 'hybrid'))]
        found |= {body['path'] for body in bodies if body}
    return found


if __name__ == '__main__':
    main()
