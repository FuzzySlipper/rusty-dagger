#!/usr/bin/env python3
"""splat-people: the gsplat townspeople every town walker draws as, and the art pack's `splatPeople` section.

Takes the ready townspeople (local/art/generated/people/dagger-characters/ready.json: 09-game approved by Patch, named for the
classic archive they draw, each with the Engine's skinned-splat GLB on the 22 Mixamo body bones and its fit to every clip in
PACKS; the fighters are splat-enemies.py's), and the cast walkers: ready npc-NNN characters no classic art depicts (the
party hires and the town characters a board condition brings out, rusty-dagger #11518), which draw where content names
them as an actor's look. Name a cast walker once on the command line; later runs keep every one the section holds. It writes:

  content/worldrpg/packs/daggerfall.art-replacements/media/splat-people/ID.glb
      each character's skinned-splat GLB, as Asset Studio's splat suite wrote it; art never lives in Git, so these ship through the
      data store (scripts/data-sync.sh ship art). A rerun replaces only these: a character keeps the hybrid body
      splat-hybrids.py gave it (media/splat-people/hybrid/) and its variants (splat-variants.py's or splat-heraldry.py's,
      to be made again from a body this replaces), and entries it does not write (the 381 bench) stay
  local/data/animations.rpak, at splat-people/NAME.glb
      each clip of PACKS as a clip pack: the PINOC Mixamo export's skeleton, skin and one clip named NAME, without the
      X Bot mesh it is exported with. The exports name their clips alike (Armature.001|Scene), and one character carries
      several packs, so each takes its own name. The Engine binds a pack by joint names only when it names every joint
      of the character, so each pack also names the skirt joints every character on those bones carries, townspeople and
      fighters alike, under their own parents with no channels. The container also holds splat-enemies.py's clips, taken
      from the one it replaces when this checkout has not written them.

Animation clips never live in Git (Patch, 2026-11-22): their sources stay on the NAS and the packed clips ship in
animations.rpak, which sits in the data store's ship/ root beside first-person.rpak and reaches every checkout through
scripts/data-sync.sh (README, Game data). After a run, publish it with `scripts/data-sync.sh ship animations.rpak` as
the payload change lands, or the game warns that the container holds other clips and walkers draw their sprites. Pack
it in a checkout whose local/data is its own (a linked one is read-only).

The clips (rusty-dagger #10978: walkers vary, not clones) are PINOC's library Walking and Standing Idle, softened
Walking (gentle), and motions generated on Patch's PINOC account, each cut to a seamless loop (the splat suite's
loop_clip.py) and cleaned (clean_clip_noise.py), some softened (gentle_glb.py). Library and generated clips both ship
(Patch, 2026-11-22). A walker walks one of WALKS (one of SKIRT_WALKS, softer, in a long
skirt) and stands in one of IDLES, picked by its seed in the game.

It states artReplacements.splatPeople in payload.json: the clips by their path in the container, the three sets, the joint the fits move (the top
joint, Hips), and per character its name, the classic townsperson archive it draws (each walker wearing that art draws
as it; a cast walker states none), its body, the pelvis fit of each clip it plays (k and A: Hips at (k x, A + k y, k z)) with the speed a fitted
walk travels, and its palette: PALETTE sRGB colours k-means picks from its own Gaussians, weighted by opacity, which a
pixel finish can snap its blocks to. A character with a long skirt on joints of its own (its GLB's asset.extras.skirt,
from the splat suite's skirt_bones.py rig) states its skirt: two tiers as the cloth sheet's columns, rows, rest grid,
bone columns and mode (bell, slit or cloak: how it meets at the front), one tier as the ring's joints, directions, pivots and reach by height. A character whose eyes the splat suite
marked (its GLB's asset.extras.eyes: the _GROUP its eye Gaussians are in and its lids' sRGB colour) states its eyes,
which blink in the game; one without is named as it runs, and its walkers don't blink. Each states the boxes it is hit by
(splat_hit_body.py), which its hybrid body, on the same rig, shares. Each body gets the hand joints recorded for it
moved to the wrist, and one whose hand joint is far past its wrist stops the run (hand_wrist.py, rusty-dagger
#11382). Rerun it when `studio splat` marks another character ready, refits one or marks its eyes.

    authoring/tools/people/splat-people.py [--characters DIR] [--clips DIR] [CAST_ID...]
"""
import argparse
import hashlib
import json
import os
import shutil
import struct
import subprocess
from pathlib import Path

import numpy as np

import hand_wrist
import splat_hit_body as hit_body
import stride

ROOT = Path(__file__).resolve().parents[3]
PACK = ROOT / 'content/worldrpg/packs/daggerfall.art-replacements'
MEDIA = PACK / 'media/splat-people'
# What animations.rpak packs, and these clips' folder in it.
ANIMATIONS = ROOT / 'local/build/animations'
CLIP_FOLDER = 'splat-people'
CONTAINER = ROOT / 'local/data/animations.rpak'
CHARACTERS = ROOT / 'local/art/generated/people/dagger-characters'
CLIPS = Path('/data/assets/splat-characters/pinoc-clips/mixamo')
# Each pack's clip, by the name the game plays it under, from the PINOC Mixamo export it is cut from.
PACKS = {'walk': 'walking.glb', 'stroll': 'relaxed-stroll.glb', 'stroll-easy': 'relaxed-stroll-easy.glb',
         'gentle': 'walking-gentle.glb', 'stroll-gentle': 'relaxed-stroll-gentle.glb',
         'idle': 'standing-idle.glb', 'idle-relaxed': 'relaxed-idle.glb', 'idle-crossed': 'crossed-arms-idle.glb', 'idle-hips': 'hands-on-hips-idle.glb'}
# The walks a walker picks from; the softer ones a walker in a long skirt picks from instead; the idles any walker picks from.
WALKS = ('walk', 'stroll', 'stroll-easy')
SKIRT_WALKS = ('gentle', 'stroll-gentle')
IDLES = ('idle', 'idle-relaxed', 'idle-crossed', 'idle-hips')
TOP_JOINT = 'mixamorig:Hips'
PALETTE = 32


def read_glb(path):
    data = path.read_bytes()
    length = struct.unpack_from('<I', data, 12)[0]
    gltf = json.loads(data[20:20 + length])
    at = 20 + length
    binary = data[at + 8:at + 8 + struct.unpack_from('<I', data, at)[0]]
    return gltf, binary


def write_glb(path, gltf, binary):
    text = json.dumps(gltf, separators=(',', ':')).encode()
    text += b' ' * (-len(text) % 4)
    binary += b'\0' * (-len(binary) % 4)
    path.write_bytes(struct.pack('<III', 0x46546C67, 2, 12 + 8 + len(text) + 8 + len(binary))
                     + struct.pack('<II', len(text), 0x4E4F534A) + text + struct.pack('<II', len(binary), 0x004E4942) + binary)


def skin_joints(path):
    """A GLB's skin joints, by name, each with its parent's name (None at the top)."""
    gltf, _ = read_glb(path)
    parent = {child: index for index, node in enumerate(gltf['nodes']) for child in node.get('children', [])}
    named = lambda index: gltf['nodes'][index].get('name')   # noqa: E731
    return {named(j): (named(parent[j]) if j in parent else None) for j in gltf['skins'][0]['joints']}


def clip_pack(source, name, out, extra, clip=None):
    """The export's skeleton, skin and one clip (its only one, or the one named clip), renamed name: nodes keep their order,
    meshes and their data go. Each joint of extra (name: parent name) the export lacks joins its skin under its parent, unmoved and without channels."""
    gltf, binary = read_glb(source)
    animations = [made for made in gltf.get('animations', []) if clip in (None, made.get('name'))]
    if len(animations) != 1:
        raise SystemExit(f'{source} carries {len(animations)} clips{f" named {clip}" if clip else ""}, not one')
    if len(gltf['skins']) != 1:
        raise SystemExit(f'{source} carries {len(gltf["skins"])} skins, not one')
    animation = animations[0]
    skin = gltf['skins'][0]
    accessors, views, data = [], [], bytearray()

    def add(block, accessor):
        nonlocal data
        data += b'\0' * (-len(data) % 4)
        views.append({'buffer': 0, 'byteOffset': len(data), 'byteLength': len(block)})
        data += block
        accessors.append(accessor | {'bufferView': len(views) - 1})
        return len(accessors) - 1

    def block(index):
        accessor = dict(gltf['accessors'][index])
        view = gltf['bufferViews'][accessor.pop('bufferView')]
        if 'byteStride' in view:
            raise SystemExit(f'{source} interleaves accessor {index}')
        return binary[view.get('byteOffset', 0):view.get('byteOffset', 0) + view['byteLength']], accessor

    remap = {index: add(*block(index)) for index in sorted({sampler[key] for sampler in animation['samplers'] for key in ('input', 'output')})}
    nodes = [{key: value for key, value in node.items() if key not in ('mesh', 'skin')} for node in gltf['nodes']]
    joints, at = list(skin['joints']), {node.get('name'): index for index, node in enumerate(nodes)}
    binds, ibm = block(skin['inverseBindMatrices'])
    binds = list(np.frombuffer(binds, '<f4', 16 * ibm['count'], ibm.get('byteOffset', 0)).reshape(-1, 16))
    pending = {joint: parent for joint, parent in extra.items() if joint not in at}
    while pending:
        ready = [joint for joint, parent in pending.items() if parent in at]
        if not ready:
            raise SystemExit(f'{source} has no parent for {sorted(pending)}')
        for joint in ready:
            parent = at[pending.pop(joint)]
            nodes.append({'name': joint})
            at[joint] = len(nodes) - 1
            nodes[parent]['children'] = nodes[parent].get('children', []) + [at[joint]]
            # Unmoved under its parent, it binds where its parent does.
            binds.append(binds[joints.index(parent)])
            joints.append(at[joint])
    inverse = add(np.array(binds, '<f4').tobytes(), {'componentType': 5126, 'count': len(joints), 'type': 'MAT4'})
    scene_nodes = [index for index in gltf['scenes'][gltf.get('scene', 0)]['nodes'] if 'mesh' not in gltf['nodes'][index]]
    if not scene_nodes:
        raise SystemExit(f'{source} hangs its skeleton from its mesh node, so its clips would keep no scene: give both a plain root')
    pack = {
        'asset': {'version': '2.0', 'generator': 'rusty-dagger authoring/tools/people/splat-people.py'},
        'scene': 0, 'scenes': [{'nodes': scene_nodes}], 'nodes': nodes,
        'skins': [skin | {'joints': joints, 'inverseBindMatrices': inverse}],
        'animations': [{'name': name, 'channels': animation['channels'],
                        'samplers': [sampler | {'input': remap[sampler['input']], 'output': remap[sampler['output']]}
                                     for sampler in animation['samplers']]}],
        'accessors': accessors, 'bufferViews': views, 'buffers': [{'byteLength': len(data)}],
    }
    write_glb(out, pack, bytes(data))


def clip_travel(source):
    """The metres a second the Mixamo export's one clip travels on its own skeleton (stride.py); a backwards one stops the run."""
    gltf, accessor = hit_body.read_glb(source)
    try:
        return stride.travel(gltf, accessor, gltf['animations'][0], ('mixamorig:LeftToeBase', 'mixamorig:RightToeBase'), 'mixamorig:Hips')
    except stride.Backwards as reason:
        raise SystemExit(f'{source}: {reason}') from reason


def palette(body):
    """PALETTE sRGB colours (#rrggbb) that k-means picks from the body's Gaussians, weighted by their opacity."""
    gltf, binary = read_glb(body)
    accessor = gltf['accessors'][gltf['meshes'][0]['primitives'][0]['attributes']['_COLOR']]
    if (accessor['componentType'], accessor['type'], accessor.get('normalized')) != (5121, 'VEC4', True):
        raise SystemExit(f'{body} keeps _COLOR as {accessor["componentType"]} {accessor["type"]}, not normalized bytes')
    view = gltf['bufferViews'][accessor['bufferView']]
    start = view.get('byteOffset', 0) + accessor.get('byteOffset', 0)
    rgba = np.frombuffer(binary, np.uint8, accessor['count'] * 4, start).reshape(-1, 4).astype(np.float64)
    return paints(rgba[:, :3], rgba[:, 3] / 255)


def paints(colours, weights):
    """PALETTE sRGB colours (#rrggbb) that k-means picks from colours (0 to 255), each counted by its weight."""
    rng = np.random.default_rng(10922)
    centres = colours[rng.choice(len(colours), PALETTE, replace=False, p=weights / weights.sum())]
    for _ in range(40):
        nearest = np.argmin(((colours[:, None] - centres[None]) ** 2).sum(-1), axis=1)
        for k in range(PALETTE):
            mine = nearest == k
            if weights[mine].sum() > 0:
                centres[k] = (colours[mine] * weights[mine, None]).sum(0) / weights[mine].sum()
    return [f'#{r:02x}{g:02x}{b:02x}' for r, g, b in np.clip(np.round(centres), 0, 255).astype(int)]


def mixamo_joints(ready_list, root):
    """Every skin joint of the ready characters on the Mixamo body bones (townspeople and fighters alike, which play the same
    walk and idle packs), each with its parent: a clip pack names them all, or the Engine will not bind it to them."""
    extra = {}
    for ready in ready_list:
        if ready.get('static') or ready.get('creature_rig'):
            continue
        for joint, parent in skin_joints(root / ready['engine_glb']).items():
            if extra.setdefault(joint, parent) != parent:
                raise SystemExit(f'{ready["id"]} hangs {joint} from {parent}, and another character from {extra[joint]}')
    return extra


def owned_container():
    """Stops where animations.rpak cannot be packed: a linked local/data is this machine's one read-only copy."""
    if CONTAINER.parent.is_symlink() or not os.access(CONTAINER.parent, os.W_OK):
        raise SystemExit(f'{CONTAINER.parent} is linked or read-only: give this checkout a local/data of its own to pack animations.rpak')


def pack_animations(payload):
    """Packs animations.rpak from ANIMATIONS: every clip the art pack's splatPeople and splatEnemies sections state, their
    characters' own clips too, by the path and digest stated. A clip the folder lacks (the other section's writer ran in
    another checkout) is taken from the container it replaces when its bytes are the ones stated, or the packing stops."""
    owned_container()
    art = payload['artReplacements']
    stated = {}
    for section in ('splatPeople', 'splatEnemies'):
        for clip in [*art[section]['clips'].values(),
                     *(c for character in art[section]['characters'].values() for c in character.get('clips', {}).values())]:
            if stated.setdefault(clip['path'], clip['sha256']) != clip['sha256']:
                raise SystemExit(f'the art pack states {clip["path"]} twice, as {stated[clip["path"]][:12]} and {clip["sha256"][:12]}')
    held = {}
    if CONTAINER.exists():
        data = CONTAINER.read_bytes()
        held = {e['path']: data[e['offset']:e['offset'] + e['byteLength']]
                for e in json.loads(data[data.rindex(b'{"entries"'):])['entries']}
    for path, sha in sorted(stated.items()):
        file = ANIMATIONS / path
        if file.exists() and hashlib.sha256(file.read_bytes()).hexdigest() == sha:
            continue
        if hashlib.sha256(held.get(path, b'')).hexdigest() != sha:
            raise SystemExit(f'the art pack states {path} as {sha[:12]}, which neither {file} nor {CONTAINER.name} holds')
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_bytes(held[path])
    if extra := sorted(str(f.relative_to(ANIMATIONS)) for f in ANIMATIONS.rglob('*.glb') if str(f.relative_to(ANIMATIONS)) not in stated):
        raise SystemExit(f'{ANIMATIONS} holds clips the art pack does not state: {", ".join(extra)}')
    subprocess.run(['rusty', 'pack-content', str(ANIMATIONS), '--output', str(CONTAINER)], check=True, stdout=subprocess.DEVNULL)


def entry(path, root=ROOT / 'content'):
    """A file as the payload states it: its path under root (the content, or the container's staging), length and digest."""
    data = path.read_bytes()
    return {'path': path.relative_to(root).as_posix(), 'byteLength': len(data), 'sha256': hashlib.sha256(data).hexdigest()}


def skirt(body):
    """The long skirt a body's GLB carries on joints of its own (asset.extras.skirt), as the payload states it, or None."""
    rest = read_glb(body)[0]['asset'].get('extras', {}).get('skirt')
    if rest is None:
        return None
    legs = {'left': rest['legs']['Left'], 'right': rest['legs']['Right']}
    rounded = lambda values: [round(value, 6) for value in values]   # noqa: E731
    if rest.get('tiers') == 2:
        return {'tiers': 2, 'hips': rest['hips'], 'legs': legs, 'centre': rounded(rest['centre']),
                'columns': rest['nu'], 'rows': rest['nv'], 'grid': [rounded(point) for column in rest['grid0'] for point in column],
                'boneColumns': rest['bone_cols'], 'upper': rest['joints'][0::2], 'lower': rest['joints'][1::2], 'mode': rest['mode']}
    return {'tiers': 1, 'hips': rest['hips'], 'legs': legs, 'centre': rounded(rest['centre']), 'top': round(rest['top'], 6),
            'hem': round(rest['hem'], 6), 'joints': rest['joints'], 'theta': rounded(rest['theta']),
            'pivots': [rounded(point) for point in rest['pivots']], 'heights': rounded(rest['ys']), 'reach': [rounded(column) for column in rest['rad']]}


def eyes(body):
    """The eyes a body's GLB marks (asset.extras.eyes) as the payload states them, or None: their group must be one its
    _GROUP attribute (one unsigned byte per Gaussian) gives some Gaussians."""
    gltf, binary = read_glb(body)
    marked = gltf['asset'].get('extras', {}).get('eyes')
    if marked is None:
        return None
    group, lid = marked.get('group'), marked.get('lid', '')
    if not isinstance(group, int) or not 1 <= group <= 255 or not colour(lid):
        raise SystemExit(f'{body} marks eyes {marked}, not a group of 1 to 255 and lids #rrggbb')
    if not (splat_groups(body, gltf, binary, 'eyes') == group).any():
        raise SystemExit(f'{body} marks eyes in group {group}, which none of its Gaussians is in')
    return {'group': group, 'lid': lid.lower()}


def modesty(body):
    """What a body's GLB marks for the game's modesty setting to cover (asset.extras.modesty: its groups by what they
    paint, and the skin they are tinted to) as the payload states it, or None: one to eight groups, each one its _GROUP
    gives some Gaussians and none its eyes' group (asset-pipeline tools/splat-modesty/modesty_mask.py marks them)."""
    gltf, binary = read_glb(body)
    extras = gltf['asset'].get('extras', {})
    marked = extras.get('modesty')
    if marked is None:
        return None
    named, skin = marked.get('groups', {}), marked.get('skin', '')
    groups = sorted(named.values()) if isinstance(named, dict) else []
    if not 1 <= len(groups) <= 8 or len(set(groups)) != len(groups) or any(not isinstance(g, int) or not 1 <= g <= 255 for g in groups) or not colour(skin):
        raise SystemExit(f'{body} marks modesty {marked}, not one to eight groups of 1 to 255 and a skin #rrggbb')
    if (eye := extras.get('eyes', {}).get('group')) in groups:
        raise SystemExit(f'{body} covers group {eye}, its eyes, under modesty')
    present = splat_groups(body, gltf, binary, 'modesty')
    if empty := [g for g in groups if not (present == g).any()]:
        raise SystemExit(f'{body} covers groups {empty} under modesty, which none of its Gaussians is in')
    return {'groups': groups, 'skin': skin.lower()}


def colour(value):
    """Whether value is an sRGB colour #rrggbb."""
    return isinstance(value, str) and len(value) == 7 and value[0] == '#' and all(c in '0123456789abcdefABCDEF' for c in value[1:])


def splat_groups(body, gltf, binary, what):
    """The _GROUP of each of a body's Gaussians (one unsigned byte each), which what (eyes, modesty) marks groups of."""
    attributes = gltf['meshes'][0]['primitives'][0]['attributes']
    if '_GROUP' not in attributes:
        raise SystemExit(f'{body} marks {what} but carries no _GROUP')
    accessor = gltf['accessors'][attributes['_GROUP']]
    if (accessor['componentType'], accessor['type']) != (5121, 'SCALAR'):
        raise SystemExit(f'{body} keeps _GROUP as {accessor["componentType"]} {accessor["type"]}, not one unsigned byte a Gaussian')
    view = gltf['bufferViews'][accessor['bufferView']]
    # glTF pads vertex attributes to 4 bytes, so a byte a Gaussian may sit in a wider stride.
    stride = view.get('byteStride', 1)
    start = view.get('byteOffset', 0) + accessor.get('byteOffset', 0)
    return np.frombuffer(binary, np.uint8, stride * (accessor['count'] - 1) + 1, start)[::stride]


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument('--characters', type=Path, default=os.environ.get('DAGGER_CHAR_ROOT') or CHARACTERS,
                        help="character stage root containing ready.json")
    parser.add_argument('--clips', type=Path, default=CLIPS, help="the PINOC Mixamo exports PACKS names, looped and cleaned")
    parser.add_argument('cast', nargs='*', help='ready npc-NNN walkers to add as cast walkers, drawn by look (kept on later runs)')
    args = parser.parse_args()
    every = json.loads((args.characters / 'ready.json').read_text())['ready']
    payload_path = PACK / 'payload.json'
    payload = json.loads(payload_path.read_text())
    before = payload['artReplacements'].get('splatPeople', {}).get('characters', {})
    # A townsperson is named for the classic archive it draws (ARCHIVE or ARCHIVE-VARIANT); a cast walker is a ready character
    # the section holds without one, or one named here; the other fighters (npc-NNN, creature-NNN) are splat-enemies.py's, and a
    # static NPC (the splat suite's static-npc: its own idle and look clips, no Mixamo fit) is not a walker.
    ready_ids = {r['id'] for r in every}
    if unready := sorted(set(args.cast) - ready_ids):
        raise SystemExit(f'{", ".join(unready)} not in ready.json')
    cast = set(args.cast) | {cid for cid, character in before.items() if cid in ready_ids and character.get('archive') is None}
    # One on its own skeleton with its own clips is splat-finals.py's, and stays as that wrote it.
    ready_list = [r for r in every if (r['id'][0].isdigit() or r['id'] in cast) and not r.get('static') and 'clips' not in before.get(r['id'], {})]
    extra = mixamo_joints(every, args.characters)
    bodies, fits, skirts = {}, {}, {}
    for ready in ready_list:
        body = bodies[ready['id']] = args.characters / ready['engine_glb']
        fits[ready['id']] = json.loads(body.with_name(f'{ready["id"]}-clip-fit.json').read_text())['clips']
        skirts[ready['id']] = skirt(body)
        packs = (SKIRT_WALKS if skirts[ready['id']] else WALKS) + IDLES
        if any(fits[ready['id']].get(name, {}).get('path') != PACKS[name] for name in packs):
            raise SystemExit(f'{ready["id"]} was not fitted to {", ".join(PACKS[name] for name in packs)}')
    owned_container()
    # Only the bodies this writes are replaced: hybrid/ is splat-hybrids.py's and bench/ the 381 bench's, which stay.
    MEDIA.mkdir(parents=True, exist_ok=True)
    for body in MEDIA.glob('*.glb'):
        body.unlink()
    if (ANIMATIONS / CLIP_FOLDER).exists():
        shutil.rmtree(ANIMATIONS / CLIP_FOLDER)
    (ANIMATIONS / CLIP_FOLDER).mkdir(parents=True)
    clips = {}
    for name, file in PACKS.items():
        if name in WALKS + SKIRT_WALKS:
            clip_travel(args.clips / file)
        clip_pack(args.clips / file, name, ANIMATIONS / CLIP_FOLDER / f'{name}.glb', extra)
        clips[name] = entry(ANIMATIONS / CLIP_FOLDER / f'{name}.glb', ANIMATIONS)
    # An entry this does not write (the 381 bench) stays as it is, and a character keeps the hybrid body splat-hybrids.py gave it.
    written = {ready['id'] for ready in ready_list}
    characters = {cid: character for cid, character in before.items() if cid not in written}
    for ready in ready_list:
        cid, fit = ready['id'], fits[ready['id']]
        shutil.copyfile(bodies[cid], MEDIA / f'{cid}.glb')
        hand_wrist.apply(MEDIA / f'{cid}.glb', cid)
        walks = SKIRT_WALKS if skirts[cid] else WALKS
        characters[cid] = {
            'name': ready['name'],
            # the stage names a townsperson ARCHIVE or ARCHIVE-VARIANT, and a cast walker by its look
            'archive': None if cid in cast else int(cid.split('-')[0]),
            'body': entry(MEDIA / f'{cid}.glb'),
            'fits': {name: {'k': fit[name]['k'], 'A': fit[name]['A']} | ({'speed': round(fit[name]['fitted']['speed_m_s'], 4)} if name in walks else {})
                     for name in walks + IDLES},
            'palette': palette(MEDIA / f'{cid}.glb'),
        }
        if skirts[cid]:
            characters[cid]['skirt'] = skirts[cid]
        if marked := eyes(MEDIA / f'{cid}.glb'):
            characters[cid]['eyes'] = marked
        if 'hybrid' in before.get(cid, {}):
            characters[cid]['hybrid'] = before[cid]['hybrid']
        characters[cid]['hitBody'] = hit_body.fit(MEDIA / f'{cid}.glb')
        if 'variants' in before.get(cid, {}):   # splat-variants.py's or splat-heraldry.py's, made again after a body changes
            characters[cid]['variants'] = before[cid]['variants']
    payload['artReplacements']['splatPeople'] = {
        'clips': clips, 'walks': list(WALKS), 'skirtWalks': list(SKIRT_WALKS), 'idles': list(IDLES), 'joint': TOP_JOINT,
        'producer': 'PINOC (Viggle): library and generated motions, Mixamo rig', 'license': 'PINOC clip',
        'characters': {cid: characters[cid] for cid in [*(c for c in before if c in characters), *(c for c in characters if c not in before)]}}
    # The splat enemies play this section's walks and idle too (splat-enemies.py BORROWED): they name these packs anew.
    enemies = payload['artReplacements'].get('splatEnemies', {}).get('clips', {})
    for name, clip in enemies.items():
        if clip['path'].startswith(f'{CLIP_FOLDER}/'):
            enemies[name] = clips[clip['path'].removeprefix(f'{CLIP_FOLDER}/').removesuffix('.glb')]
    pack_animations(payload)
    payload_path.write_text(json.dumps(payload, indent=1, ensure_ascii=False) + '\n')
    if blind := sorted(cid for cid in written if 'eyes' not in characters[cid]):
        print(f'{len(blind)} characters have no eyes marked and will not blink: {", ".join(blind)}')
    print(f'wrote {len(characters)} characters ({sum(1 for c in characters.values() if "skirt" in c)} skirted, '
          f'{sum(1 for c in characters.values() if "eyes" in c)} with eyes), packed the {", ".join(PACKS)} packs '
          f'({sum(clip["byteLength"] for clip in clips.values()) / 1e6:.2f} MB) into {CONTAINER.relative_to(ROOT)}, and stated artReplacements.splatPeople; '
          f'publish it with scripts/data-sync.sh ship animations.rpak and the bodies with scripts/data-sync.sh ship art')


if __name__ == '__main__':
    main()
