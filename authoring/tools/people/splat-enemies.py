#!/usr/bin/env python3
"""splat-enemies: ready Dagger characters into the art pack's `splatEnemies` section, as the fighters their mobile binds.

Takes characters from ready.json (local/art/generated/people/dagger-characters: 09-game approved by Patch) and writes, for each,

  content/worldrpg/packs/daggerfall.art-replacements/media/splat-enemies/ID.glb     its gaussians body (ready.json engine_glb)
  media/splat-enemies/ID.core.glb, ID-cards.glb, ID-cards.core.glb                   its other bodies, where the final has them

and its entry in payload.json's artReplacements.splatEnemies.characters, under the People or Creatures record its pipeline
serves (authoring/cms/links.json: the look content names, npc-017 for pipeline 017): name, role, the classic mobiles it draws for, its
bodies, the scale it draws at, its clips, its palette, its long skirt, the arm it holds a painted staff in (npc.json rigid_prop:
held as painted while it rests and moves), and the boxes it is hit by (splat_hit_body.py). Each strike clip
states where it coils and makes contact (strike_marks.py), the marks the game plays it to a rhythm's beats by.

A character on the 22 Mixamo body bones plays the section's shared clips, each fitted to its legs (k and A: Hips at
(k x, A + k y, k z), with the speed a fitted move travels): walk, idle and gentle by the final's own fit (ID-clip-fit.json),
the combat clips fitted here by Studio's clip fit (`studio splat check CHAR clip-fit`) from the sources in COMBAT, PINOC/Mixamo exports. Every joint of its body
must be one the clip packs name, or the Engine will not bind them: the script stops on one that is not. A creature on its own
rig (ready.json creature_rig) plays its own clip packs instead (its `clips`, unfitted: made on its joints in its metres), each
under the name the game plays it by (OWN_CLIPS), its top joint moved with the body where creature_to_glb.py moved the body to
stand centred over its origin. A hybrid body (`bodies.hybrid`) is splat-hybrids.py's and is kept. Every body gets the hand joints
recorded for the character moved to the wrist, and one whose hand joint is far past its wrist stops the run
(hand_wrist.py: Meshy rigs a hand held on a weapon at the weapon's head, rusty-dagger #11382).

A creature (creature-NNN, NNN below 128) is the classic monster of mobile NNN and takes its name and role from CREATURES. A
domestic animal (authoring/cms DOMESTIC_ANIMALS: the horses, camel, cow, pig, cat and dog) binds no mobile: it stands in place of
the TEXTURE.201 scenery flats it consolidates (its `scenery`, by archive and record), resting in its idle. A static NPC (ready.json static: its own idle on a short chain of the Mixamo bones) binds no mobile: it draws only where content
names it as an actor's look (a cast individual's), plays its own clips like an own-rig creature, and takes ready.json's name.
An own-rig character rests in its idle (else its walk) unless it states another of its own clips to rest in (`rest`: set with
--rest ID=CLIP, kept on later runs; npc-123 rests in her cast loop). A fitted character rests in its role's fighting idle and
moves in its run (a long skirt in its walk) unless it states another of the section's clips it is fitted to (`rest` and `move`,
--rest and --move ID=CLIP, kept on later runs): King Lysandus's spectre, npc-075, hovers in ghost-idle and drifts in
ghost-drift. One that strikes in blows other than its role's names the two (`blows`, from BLOWS). One whose GLB marks what the game's modesty setting covers (asset.extras.modesty, asset-pipeline
tools/splat-modesty/modesty_mask.py) states it (`modesty`: the groups and their skin).
Any other character must already be in the section, and keeps its name, role and bindings: state a new one as just those
(npc-503, the orc sellsword hire, binds no mobile and draws only where content names it as a look).

It writes the section's clip packs to local/build/animations/splat-enemies (the shared ones and each own-rig creature's) and
packs animations.rpak with splat-people.py's. The GLBs are art and never live in Git: commit the payload, then publish them
with `scripts/data-sync.sh ship art` and the container with `scripts/data-sync.sh ship animations.rpak`.

    authoring/tools/people/splat-enemies.py ID [ID...] [--characters DIR] [--rest ID=CLIP ...] [--move ID=CLIP ...]
"""
import argparse
import importlib.util
import json
import os
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

import splat_hit_body as hit_body
import strike_marks as strikes

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'authoring/cms'))
from catalog import DOMESTIC_ANIMALS  # noqa: E402
PACK = ROOT / 'content/worldrpg/packs/daggerfall.art-replacements'
MEDIA = PACK / 'media/splat-enemies'
CHARACTERS = ROOT / 'local/art/generated/people/dagger-characters'
LINKS = ROOT / 'authoring/cms/links.json'
MIXAMO = Path('/data/assets/splat-characters/pinoc-clips/mixamo')
# Each shared clip pack fitted here, by its name in the section: the source it was cut from, and whether its k is the leg
# ratio (a clip that stands, and the run) rather than the least planted-toe drift (one that steps). The combat clips, and a spectre's
# hover and drift: Studio's Mesh2Motion Levitate Idle and Levitate Entrance on the X Bot (retarget-to-xbot.mjs), feet off
# the ground, so they fit as standing (Patch 2026-12-09, #11505: "some spooky animations instead of a combat pose").
COMBAT = {
    # The sword-and-shield idle's closing guard, bounced (loop_clip.py --window 204:226 --bounce): its only stretch whose head
    # stays forward; the rest of the idle swings its arms and turns and dips the head to look at its weapon, which reads oddly
    # mid-fight (Patch on the orc and barbarian, rusty-dagger #11379).
    'combat-idle': ('combat-1h/sword-and-shield-guard.glb', True),
    'mage-idle': ('library/fighting-stance-idle.glb', True),
    # By the legs: its planted toes creep over the ground, so the least drift is no guide to its k (it ran to the end of the
    # search on five bodies, #12343).
    'run': ('library/running.glb', True),
    'attack-sword': ('combat-1h/sword-and-shield-slash.glb', False),
    'attack-sword-2': ('combat-1h/sword-and-shield-attack.glb', False),
    'attack-melee': ('staff-468/staff-strike-2.glb', True),
    'attack-melee-2': ('staff-468/staff-strike-3.glb', True),
    'attack-cast': ('library/cast-spell-forward.glb', True),
    'attack-bow': ('library/bow-draw-and-release.glb', True),
    'hurt': ('library/hit-reaction-back.glb', True),
    'death': ('library/death-backwards.glb', True),
    'ghost-idle': ('ghost/levitate-idle.glb', True),
    'ghost-drift': ('ghost/levitate-entrance.glb', True),
}
# A hover clip keeps the lift it was made with: the leg fit would seat its dangling feet on the ground, so it sits as the
# character's fighting idle does (that clip's A), and the spectre floats by the clip's own lift, bobbing as it does.
HOVER = ('ghost-idle', 'ghost-drift')
# The shared clips only the characters that name them strike in, and who does: the two blows each takes turns with in place of its
# role's (`blows`). They begin and end in the fighting idle, feet where it has them, so they sit as it does (its k and A).
# The orc's were made with asset-studio's `studio motion`; how is beside them (rusty-dagger #12934).
BLOW_CLIPS = {'attack-overhead': 'orc/attack-overhead.glb', 'attack-side': 'orc/attack-side.glb'}
BLOWS = {'creature-007': ('attack-overhead', 'attack-side')}
# The classic scenery archive the domestic animals' flats are in.
ANIMAL_ARCHIVE = 201
# The clips that travel, whose fit states the speed they move at: a borrowed one's as it was fitted, one fitted here by its
# planted feet (stride.py), which stops the run on a clip that travels backwards.
MOVES = ('walk', 'gentle', 'run')
# The shared clips the section borrows from splat-people.py's packs.
BORROWED = ('walk', 'gentle', 'idle')
# An own-rig creature's clips in ready.json, by the name the game plays each by; a perching flyer (rusty-dagger #11353) also
# rests on the floor, takes off and lands in its own. A creature with a `move` (creature_actions.py: its walk sped up and
# lengthened, #11377) walks by that instead of its walking.
OWN_CLIPS = {'walking': 'walk', 'move': 'walk', 'idle': 'idle', 'attack': 'attack-melee', 'hurt': 'hurt', 'death': 'death',
             'perching': 'perch', 'take-off': 'take-off', 'landing': 'land', 'look': 'look',
             'cast': 'cast'}   # cast: npc-123's staff lifted and lowered over and over, a static NPC's loop (Patch 2026-12-08)
CLIP_FOLDER = 'splat-enemies'
# Each creature by its mobile: the classic monster's name, the fighting role its clips are chosen by (DaggerfallEnemySplatSwitch:
# staff and caster strike with the staff clips, the others with the sword's), and the scale its body draws at in the world.
# The bakes come out at whatever size they were made (the humanoid ones all about 1.8 m tall); the scales are Patch's, from a
# review of each creature beside two townspeople (rusty-dagger #11343, 2026-12-02).
CREATURES = {
    # humanoid, on the Mixamo bones (1.8 m bakes)
    2: ('Spriggan', 'melee', 1.5), 7: ('Orc', 'melee', 1.45), 12: ('Orc Sergeant', 'melee', 1.35),
    15: ('Skeletal Warrior', 'melee', 1.5), 16: ('Giant', 'melee', 1.75), 17: ('Zombie', 'melee', 1.0), 19: ('Mummy', 'melee', 1.5),
    21: ('Orc Shaman', 'staff', 1.5), 24: ('Orc Warlord', 'melee', 1.6), 25: ('Frost Daedra', 'melee', 1.25),
    26: ('Fire Daedra', 'melee', 1.25), 27: ('Daedroth', 'melee', 1.35), 28: ('Vampire', 'melee', 1.5),
    30: ('Vampire Ancient', 'melee', 1.5), 31: ('Daedra Lord', 'melee', 1.4), 32: ('Lich', 'staff', 1.5),
    33: ('Ancient Lich', 'staff', 1.5), 35: ('Fire Atronach', 'melee', 1.15), 36: ('Iron Atronach', 'melee', 1.35),
    37: ('Flesh Atronach', 'melee', 1.3), 38: ('Ice Atronach', 'melee', 1.3),
    # shipped 2026-12-02: the seducer the other daedra's size; the nymph at a villager's read "a bit short" (Patch, #11370)
    10: ('Nymph', 'melee', 1.2), 29: ('Daedra Seducer', 'melee', 1.25),
    # on their own rigs
    0: ('Rat', 'melee', 2.0), 1: ('Imp', 'melee', 2.0), 3: ('Giant Bat', 'melee', 2.3), 4: ('Grizzly Bear', 'melee', 2.0),
    5: ('Sabertooth Tiger', 'melee', 2.0), 6: ('Spider', 'melee', 1.4), 8: ('Centaur', 'melee', 0.85),
    9: ('Werewolf', 'melee', 1.15), 11: ('Slaughterfish', 'melee', 1.95), 13: ('Harpy', 'melee', 2.0),
    14: ('Wereboar', 'melee', 1.15), 18: ('Ghost', 'melee', 1.5), 20: ('Giant Scorpion', 'melee', 1.6),
    22: ('Gargoyle', 'melee', 1.15), 23: ('Wraith', 'melee', 1.5), 34: ('Dragonling', 'melee', 1.5),
    40: ('Dragonling', 'melee', 1.5), 41: ('Dreugh', 'melee', 2.4), 42: ('Lamia', 'melee', 1.73),
}


def sibling(name):
    """A sibling tool written as a script (its file name has a hyphen), loaded as a module."""
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'), Path(__file__).with_name(f'{name}.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


people = sibling('splat-people')
hybrids = sibling('splat-hybrids')


def clip_entry(name, path):
    """A clip pack's entry, with where a strike clip coils and makes contact (strike_marks.py)."""
    return people.entry(path, people.ANIMATIONS) | ({'strike': strikes.marks(path.read_bytes())} if name in strikes.STRIKES else {})


def own_clip(source, name, out, body):
    """A creature's clip pack (its joints and one clip) with its clip renamed name, its top joint moved to where BODY's rests.

    creature_to_glb.py moves a creature's body level to stand centred over its origin (Dragonling 040, #11348), and its own clip
    with it; a clip made on the rig as authored, by any other route, still holds the top joint's translations where the rig had
    it, and would carry the body back off centre. Its rest and translations take the body's move here."""
    gltf, binary = people.read_glb(source)
    if len(gltf.get('animations', [])) != 1:
        raise SystemExit(f'{source} carries {len(gltf.get("animations", []))} clips, not one')
    gltf['animations'][0]['name'] = name
    body_gltf, _ = people.read_glb(body)
    top, body_top = gltf['nodes'][gltf['skins'][0]['joints'][0]], body_gltf['nodes'][body_gltf['skins'][0]['joints'][0]]
    if top.get('name') != body_top.get('name'):
        raise SystemExit(f'{source} tops its joints with {top.get("name")}, its body {body.name} with {body_top.get("name")}')
    shift = [b - c for b, c in zip(body_top.get('translation', [0, 0, 0]), top.get('translation', [0, 0, 0]))]
    if max(map(abs, shift)) > 1e-6:
        binary = bytearray(binary)
        top['translation'] = [c + d for c, d in zip(top.get('translation', [0, 0, 0]), shift)]
        animation = gltf['animations'][0]
        for channel in animation['channels']:
            if channel['target'].get('node') != gltf['skins'][0]['joints'][0] or channel['target']['path'] != 'translation':
                continue
            index = animation['samplers'][channel['sampler']]['output']
            accessor, view = gltf['accessors'][index], gltf['bufferViews'][gltf['accessors'][index]['bufferView']]
            shared = sum(sampler['output'] == index for sampler in animation['samplers'])
            if accessor['componentType'] != 5126 or accessor['type'] != 'VEC3' or view.get('byteStride') not in (None, 12) or shared != 1:
                raise SystemExit(f'{source}: the top joint\'s translations are not packed floats of their own, so they cannot follow the body')
            at = view.get('byteOffset', 0) + accessor.get('byteOffset', 0)
            values = [x + shift[k % 3] for k, x in enumerate(struct.unpack_from(f'<{3 * accessor["count"]}f', binary, at))]
            struct.pack_into(f'<{len(values)}f', binary, at, *values)
            values = struct.unpack_from(f'<{len(values)}f', binary, at)
            accessor['min'] = [min(values[k::3]) for k in range(3)]
            accessor['max'] = [max(values[k::3]) for k in range(3)]
        binary = bytes(binary)
    out.parent.mkdir(parents=True, exist_ok=True)
    people.write_glb(out, gltf, binary)


def combat_fits(character, body, travels):
    """The pelvis fit of every combat clip to BODY, fitted by Studio's clip fit in the CHARACTER folder, and the speed of those
    in travels (each one's own, on its own legs) on BODY's."""
    specs = [f'{name}={MIXAMO / source}' + (':leg' if leg else '') for name, (source, leg) in COMBAT.items()]
    with tempfile.TemporaryDirectory() as scratch:
        out = Path(scratch) / 'fit.json'
        run = subprocess.run(['studio', 'splat', 'check', str(character), 'clip-fit', '--', str(body), str(out), *specs],
                             capture_output=True, text=True)
        if run.returncode or not out.exists():
            raise SystemExit(f'{body.name}: the combat fit failed\n{run.stderr[-1500:]}')
        fits = json.loads(out.read_text())['clips']
    return {name: {'k': fit['k'], 'A': fit['A']} | ({'speed': round(fit['k'] * travels[name], 6)} if name in travels else {})
            for name, fit in fits.items()}


def fit_entry(name, fit):
    return {'k': fit['k'], 'A': fit['A']} | ({'speed': round(fit['fitted']['speed_m_s'], 6)} if name in MOVES else {})


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument('ids', nargs='+', help='ready characters to write into the section')
    parser.add_argument('--characters', type=Path, default=os.environ.get('DAGGER_CHAR_ROOT') or CHARACTERS,
                        help='character stage root containing ready.json')
    parser.add_argument('--rest', action='append', default=[], metavar='ID=CLIP',
                        help='a character rests in this clip of its own, or of the section\'s it is fitted to, in place of its idle '
                             '(kept on later runs)')
    parser.add_argument('--move', action='append', default=[], metavar='ID=CLIP',
                        help='a fitted character moves in this clip of the section\'s in place of its run or walk (kept on later runs)')
    args = parser.parse_args()
    rests = dict(pair.split('=', 1) for pair in args.rest)
    moves = dict(pair.split('=', 1) for pair in args.move)
    ready = {r['id']: r for r in json.loads((args.characters / 'ready.json').read_text())['ready']}
    payload_path = PACK / 'payload.json'
    payload = json.loads(payload_path.read_text())
    section = payload['artReplacements']['splatEnemies']
    travels = {name: people.clip_travel(MIXAMO / COMBAT[name][0]) for name in MOVES if name in COMBAT}
    extra = people.mixamo_joints(ready.values(), args.characters)
    rusty = hybrids.pinned_rusty()
    MEDIA.mkdir(parents=True, exist_ok=True)
    folder = people.ANIMATIONS / CLIP_FOLDER
    if folder.exists():
        shutil.rmtree(folder)
    folder.mkdir(parents=True)
    for name, source in [*((name, source) for name, (source, _) in COMBAT.items()), *BLOW_CLIPS.items()]:
        people.clip_pack(MIXAMO / source, name, folder / f'{name}.glb', extra)
        section['clips'][name] = clip_entry(name, folder / f'{name}.glb')
    for name in BORROWED:
        section['clips'][name] = payload['artReplacements']['splatPeople']['clips'][name]
    records = {}
    for record, link in json.loads(LINKS.read_text()).items():
        for pipeline in link.get('pipelines', []):
            records.setdefault(pipeline, []).append(record)
    for pipeline in args.ids:
        if pipeline not in ready:
            raise SystemExit(f'{pipeline} is not in ready.json')
        if len(records.get(pipeline, [])) != 1:
            raise SystemExit(f'{pipeline} serves {len(records.get(pipeline, []))} People or Creatures records in {LINKS.name}, not one')
        cid = records[pipeline][0]
        existing = section['characters'].get(cid)
        number = int(cid.removeprefix('creature-')) if cid.startswith('creature-') else None
        animal = next((a for a in DOMESTIC_ANIMALS if a['id'] == cid), None)
        if number in CREATURES:
            name, role, scale = CREATURES[number]
            bindings = [{'mobileId': number}]
        elif animal:
            name, role, bindings, scale = animal['name'], 'animal', [], existing.get('scale', 1.0) if existing else 1.0
        elif existing:
            name, role, bindings, scale = existing['name'], existing['role'], existing['bindings'], existing.get('scale', 1.0)
        elif ready[pipeline].get('static'):
            name, role, bindings, scale = ready[pipeline]['name'], 'static', [], 1.0
        else:
            raise SystemExit(f'{cid} is neither a creature in CREATURES nor already in the section: state its name, role and bindings')
        source = args.characters / ready[pipeline]['engine_glb']
        own_rig = bool(ready[pipeline].get('creature_rig') or ready[pipeline].get('static'))
        if not own_rig and (missing := sorted(set(people.skin_joints(source)) - set(extra))):
            raise SystemExit(f'{cid} has joints the clip packs do not name, so the Engine would not bind them: {", ".join(missing)}')
        bodies = {}
        for variant, suffix in (('gaussians', '.glb'), ('core', '.core.glb'), ('cards', '-cards.glb'), ('cards-core', '-cards.core.glb')):
            found = source.with_name(f'{pipeline}{suffix}')
            if not found.exists():
                (MEDIA / f'{cid}{suffix}').unlink(missing_ok=True)   # a body its final no longer has (a refit without cards)
                continue
            target = MEDIA / f'{cid}{suffix}'
            shutil.copyfile(found, target)
            people.hand_wrist.apply(target, cid)
            check = subprocess.run([str(rusty), 'asset', 'check', str(target)], capture_output=True, text=True)
            if check.returncode:
                raise SystemExit(f'{cid}: the Engine refuses {target.name}\n{check.stdout[-1500:]}{check.stderr[-500:]}')
            bodies[variant] = people.entry(target)
        if existing and 'hybrid' in existing.get('bodies', {}):
            bodies['hybrid'] = existing['bodies']['hybrid']
        character = {'name': name, 'role': role, 'bindings': bindings, 'bodies': bodies} | ({'scale': scale} if scale != 1.0 else {})
        if animal:
            character['scenery'] = [{'archive': ANIMAL_ARCHIVE, 'record': record} for record in animal['classicRecords']]
        brief = args.characters / pipeline / '00-brief/npc.json'
        if brief.exists() and (arm := json.loads(brief.read_text()).get('rigid_prop')):
            character['heldArm'] = arm
        if own_rig:
            unknown = sorted(set(ready[pipeline]['clips']) - set(OWN_CLIPS))
            if unknown:
                raise SystemExit(f'{cid} has clips the game plays under no name: {", ".join(unknown)} (OWN_CLIPS)')
            character['fits'] = {}
            character['clips'] = {}
            for made, played in OWN_CLIPS.items():
                if made in ready[pipeline]['clips'] and not (made == 'walking' and 'move' in ready[pipeline]['clips']):
                    out = folder / cid / f'{played}.glb'
                    own_clip(args.characters / ready[pipeline]['clips'][made], played, out, MEDIA / f'{cid}.glb')
                    character['clips'][played] = clip_entry(played, out)
            if not {'walk', 'idle'} & set(character['clips']):
                raise SystemExit(f'{cid} has neither a walk nor an idle to rest by')
            if rest := rests.get(cid, existing.get('rest') if existing else None):
                if rest not in character['clips']:
                    raise SystemExit(f'{cid} rests in {rest}, which is not one of its clips ({", ".join(character["clips"])})')
                character['rest'] = rest
            skirt = None
        else:
            own = json.loads(source.with_name(f'{pipeline}-clip-fit.json').read_text())['clips']
            skirt = people.skirt(source)
            fits = {name_: fit_entry(name_, own[name_]) for name_ in BORROWED if name_ in own and (skirt or name_ != 'gentle')}
            character['fits'] = fits | combat_fits(args.characters / pipeline, source, travels)
            for name_ in HOVER:
                character['fits'][name_]['A'] = character['fits']['combat-idle']['A']
            if cid in BLOWS:
                character['blows'] = list(BLOWS[cid])
                character['fits'] |= {name_: dict(character['fits']['combat-idle']) for name_ in BLOWS[cid]}
            for key, stated in (('rest', rests), ('move', moves)):
                if clip := stated.get(cid, existing.get(key) if existing else None):
                    if clip not in character['fits']:
                        raise SystemExit(f'{cid} {key}s in {clip}, which is not a clip it is fitted to ({", ".join(character["fits"])})')
                    character[key] = clip
        character['palette'] = people.palette(MEDIA / f'{cid}.glb')
        character['hitBody'] = hit_body.fit(MEDIA / f'{cid}.glb')
        if covered := people.modesty(MEDIA / f'{cid}.glb'):
            character['modesty'] = covered
        if skirt:
            character['skirt'] = skirt
        section['characters'][cid] = character
        print(f'{cid} {name} ({role}): {", ".join(bodies)}; '
              + (f'own clips {", ".join(character["clips"])}' if own_rig else f'{len(character["fits"])} fits{", skirted" if skirt else ""}'))
    people.pack_animations(payload)
    payload_path.write_text(json.dumps(payload, indent=1, ensure_ascii=False) + '\n')
    print(f'stated artReplacements.splatEnemies and packed {people.CONTAINER.relative_to(ROOT)}; publish the bodies with '
          f'scripts/data-sync.sh ship art and the container with scripts/data-sync.sh ship animations.rpak')


if __name__ == '__main__':
    main()
