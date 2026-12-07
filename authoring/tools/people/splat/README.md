# Splat people: the bound route

How a Dagger character with an approved concept becomes a rigged Gaussian-splat figure for the game. Townspeople who walk
and static NPCs who stand in one place both go this way. The finished body is an Engine skinned-splat GLB, listed in
`ready.json`, which the authoring CMS shows as the character's final and `../splat-people.py` packs for the game.

These tools came from asset-pipeline on 2026-11-22 (Patch: one place, less sprawl, a clearer process). Their history and
measurements stay in asset-pipeline's `docs/splat-scaffold.md`. This page is the process.

Only the settled route lives here. New or experimental splat work is tried in asset-pipeline (Patch 2026-11-22), and a step
moves here once it is accepted and runs as a named script, with this page updated in the same change. Attempt scripts never
go in this folder.

## Unified Puppet Studio Go CLI & CMS Integration

The splat pipeline is integrated into **Puppet Studio** (`../puppet-studio`) and embedded directly inside the Rusty Dagger Authoring CMS (**Pipelines → Puppet Studio**, `#puppet-studio`), targeting `local/art/generated/people/dagger-characters/` directly.

To keep **normal green-path pipeline steps** clearly separated from **optional refinements**, **diagnostic checks**, and **special-handling repair scripts**, invoke work through the Go `puppet splat` CLI (`../puppet-studio/bin/puppet-studio splat ...`):

```sh
P=../puppet-studio/bin/puppet-studio
CH=local/art/generated/people/dagger-characters/npc-467

$P splat steps                          # clear 4-tier listing: normal | optional | check | fix
$P splat status $CH                     # instant native Go check of disk outputs, mannequin gate, and next step
$P splat run $CH mannequin              # import scaffold.glb into editable Studio orbit/guide/mannequin.json + framing gate
$P splat run $CH guide                  # render shaded.mp4 & depth.mp4 directly from mannequin.json (--legacy-blender for old path)
$P splat run $CH clip                   # H3 REF2VA orbit clip (same for init, keys, clay, mesh, rig, bake, bound, walk, publish, ship)
$P splat run $CH bake -- --gpu den-nimo # splat steps never on the GPU lab (static-npc refuses bake/r1/bound/walk/preview/csize there)

# Non-humanoid creatures (npc.json "creature"): after bake and r1, their own route; humanoid steps are refused on them
$P splat run $CH creature-rig -- hand_rig.py MESH JOINTS OUT          # or flyer_rig.py
$P splat run $CH creature-motion -- spider_gait.py RIG OUT            # or retarget_rest.py, chain_wave.py, flyer_rig.py
$P splat run $CH creature-bind -- upright_fit.py RIG FIT_DATA SPLAT OUT --yaw 0
$P splat run $CH creature-playable -- SPLAT BINDING RIG TRANSFORM OUT --height M --publish creature-NNN ...

# Optional refinements (only when needed):
$P splat run $CH r1|graft|hands|csize
$P splat run $CH hybrid [-- --metal steel]   # after ship, again after every re-ship (status says stale)

# Quantitative diagnostic checks (separate from pipeline):
$P splat check $CH status|mannequin-gate|bind-drift|bind-stretch|seethrough

# Special-handling / repair scripts (explicitly separated from normal runs):
$P splat fix $CH rigid-weapon|blade-patch|upper-refit|chest-bones|wrist-move|hip-blend|panel-weights|adopt-weights|leg-gap|leg-trench|joint-needles|hand-islands|eye-mask|layer-clip|garment-recolour -- <args...>
```

`status` takes the next step after the last one done, so a character made before a step existed is not sent back to it, and a
shipped character has none; a character guided by the Blender guide needs no mannequin.

The CMS page (**Pipelines → Puppet Studio → Splats Pipeline**) is the same route, through the same planning:
- every character in dagger-characters with its route (static, walker or creature), its steps done on disk and its next step;
- Run… on each step, with a dry run that shows the exact command, a GPU picker for static-npc's GPU steps (npc.json `gpu_host` by
  default, warned when that is the GPU lab), and a ship guard that wants `--said` with Patch's words;
- the checks and fixes that apply to that route, each with when to use it;
- the shipped final or the Workbench playable in the splat viewer;
- its run logs (`runs/splat-*.log`, tailed live). Stop ends the local command; a job already sent to a remote GPU host may go on.
- **+ New character**: a CMS id (npc-NNN or creature-NNN), its route and name, and `static-npc init` runs (dry run first if
  wanted); the character shows as pending until init has written its brief;
- a **Brief** tab: the `00-brief` files (npc.json, prompts, rings.json) to read and edit in place, each marked while it still
  matches the template it was copied from (the Steps tab warns of those too: an orbit or clay prompt left as 021's makes 021).

A concept approved by mistake, or a back made before the front was restyled, comes off with the CMS Concepts page's **Clear
approval** on that view (`concept_cli.py unapprove SUBJECT --view back`); re-approving the old candidate puts it back.

**The first character through the page: npc-018 (2026-12-04), front-only, every step run from the page.** What it showed:
- *Framing*: Studio's guide framed him where the keys put him (rows 122-1801 against the keys' 1675 px figure on a 1799 floor).
  Use `mannequin --pitch 0` for a static NPC: the orbit prompt asks for eye level, and the default 25-degree pitch looks down.
- *Lighting*: Studio's even lighting kept the light fixed in the room; the travelling light did not come back. H3 still adds a
  soft floor shadow, which the bake's mattes drop.
- *The stance* (fixed): Studio draws the whole guide body from the stick figure, where the Blender guide drew the clay itself,
  and static_rig.py's stick was square to the camera with straight legs. Meshy builds the clay as the painting stands (018 and
  023 both turned about 28 degrees; 018 with his left foot well forward), so the clip stood square, the scaffold did not meet it
  (outline IoU 0.70 against the villagers' 0.87-0.93) and the bound bake smeared his feet and hands. static_rig.py now stands
  the stick as the clay stands (turned by the clay's hip and chest bands, ankles over two separate feet; a floor-length hem keeps
  the old legs; `--square-stick` for the old layout). Re-run `rig`, `mannequin` and `guide` for a character rigged before.
- *A second clip* used to leave the first one's frames beside it (ComfyUI numbers on): guided_clip.sh now moves them aside.
- *Ring keying* (fixed): a pale garment near the rings' grey backdrop keyed out in patches (018's dusty plum shirt, 5-7% of each
  close-up half see-through); loop_dataset.py `--keep-solid 12`, on in bake.sh, keeps a ring frame solid where round 0 is.
- *Result*: with the stance fixed, the outline IoU went from 0.70 to 0.86 and the bound bake's feet and hands came out solid;
  published to the Workbench as npc-018-bound-sizes-playable-20261204-r01 for Patch's look. Time on the Halos: the full bake about
  2 h 20 min (round 0 about 1 h 40 min of it on den-nimo), the clip 8 min on the GPU lab.
- *Smeared face* (2026-12-04): Patch found the face blurry; at the review's face close-up 018 is the only one of the 20 villagers with
  doubled eyes and mouth, already in round 0, while every clip frame is sharp. The Studio mannequin's head is a plain egg, so H3
  has no cue for which way the face points and turns it with the camera (exact profile at both sides, though at the front he
  looks off to one side); the views disagree in 3D and the bake averages them. The Blender guide rendered the clay's sculpted
  face, which held it. Fix: give the mannequin head a nose and brow facing the painting's way, then guide, clip and bake again.
- *Smeared face, fixed by a square pose* (2026-12-05): a nose and brow alone did not hold the face (rusty-human MPFB guide: the
  face still ran 30-40 degrees ahead of the camera on the far side). What fixed it was the painting's pose: 018 was turned about
  28 degrees with one foot forward. A Qwen-Image 2.1 edit repainted him square, arms hanging at his sides (turnaround front-view
  wording, 4/4 seeds kept the likeness), and npc.json pins `"view_yaw": 0`. The guide is Patch's rusty-human MPFB body posed to
  match (portrait stance arms -36, legs -2, frame height 1.66, elbows straightened to 8 degrees), rendered into the 1920 slot.
  The face then follows the guide all the way round; back and side reference views were not needed. Bound bake: outline IoU
  0.857, one face where the turned bake had two (eyes still soft); published as npc-018-bound-sizes-playable-20261205-r01. Test
  record and scripts: npc-018 `01-concept/wip/square/NOTES.md`; the turned run is in `archive/turned-20261204/`. For a turned
  painting that smears, square the front before trying guide changes, and check guide changes as 640 px clips first.
- *npc-019 (Nulfaga, 2026-12-06), the first static NPC on the Studio rusty-human guide through `static-npc guide`*: front
  squared by the same Qwen edit, a painted back, magenta backdrop, npc.json `rusty_human` with `guide_surface: mannequin`
  and the arms posed by hand (`fit: false`), plus a face ring (`extra_ring face:-5,20:8:0.39`) and face share 0.35.
  Outline IoU 0.912 mesh / 0.929 splat; the face is sharp and single (eyes, wrinkles, mouth legible), the best static NPC face
  so far. Flaws: a dark tuft at the crown parting, dark spikes under the hem (seen only from below). Shipped on Patch's
  "Ship her" (32k-face-share-cleaned). Test record: npc-019 `01-concept/wip/square/NOTES.md`, `bound-face-019-vs-018.png`.
  For the next static NPC: square front, mannequin-surface rusty-human guide with arms down, face ring on.

It no longer runs the old fast route (`puppet-studio splat adopt/prep/bake/export`: r0 bake and distil, "very blurry",
2026-11-22). Folders made by it show read-only, and its bake refuses the GPU lab.

- **Studio Mannequins (`mannequin` + `guide`):** Humanoid walkers and static NPCs now default to Puppet Studio's structured `orbit/guide/mannequin.json` (editable in the CMS **Puppet Studio → Lineage → 3. Mannequin** 3D editor with joint dragging, mirror posing, live H3 linear depth preview, safe-frame box, and `img2threejs`-style blockout primitives for antlers/wings/staves/capes). `puppet splat run $CH guide` renders calibrated `shaded.mp4` and `depth.mp4` directly into `02-guide/wip/orbit-guide/<size>/` without needing Blender on `den-m5` (non-humanoid mesh creatures or `--legacy-blender` still use `guided_clip.sh`). Patch (2026-12-02): this is to become the standard, more controllable and less opaque than Blender, a stick figure if need be; the first new character through it is the test. Check there: that the keyframes (`01-concept/wip/keys-SIZE`, made by `keys` at 1675 px and by the Blender guide step at the guide's framing) sit where Studio's framing puts the figure; the camera (Studio: orthographic, `--pitch`; Blender: eye level, 27-degree lens), which the bake's camera solve and the H3 clip follow; and the lighting (Blender's fixed key and fills ended the orbit's travelling light).
- **Existing scripts stay runnable:** `static-npc`, `dagger-char`, `bake.sh`, and `bound_run.sh` remain intact as the underlying workers.

```
CMS concept (front, back optional)  ──keys, clay, Meshy mesh──▶  02-guide/scaffold/scaffold.glb (rigged clay)
            │                                                          │
            └──Studio mannequin.json + guide + H3 REF2VA clip──▶ frames ──▶ bake (cut-outs, cameras, r0, rings, r1 data)
                                                                       │
                       bound bake held to the scaffold, distilled to the runtime size ──▶ 09-game/bound/final/ID.glb
                                                                       │
                     Workbench playable set (Patch's look) ──▶ choose (his words) ──▶ ready.json, CMS final, splat-people.py
```

## Where things are

| Folder | What |
| --- | --- |
| `static-npc/` | `static-npc STEP ID`: the whole route for a figure that never walks, one named step at a time |
| `character/` | `dagger-char`: the character's stage folders, its record (`character.json`), pages, `ready.json`; `bound.py` adopt, playable, publish, choose, glb |
| `scaffold/` | the rigged clay scaffold, the stick-figure orbit guide and clip (`guided_clip.sh`), the bound bake (`bound_run.sh`), rigs and clips (`static_rig.py`, `static_idle.py`, `static_clips.py`, `skirt_bones.py`), the Engine GLB (`bound_to_glb.py`), checks (`face_seethrough.py`) |
| `bake/` | `bake.sh` and `pipeline.sh`: a bake from the orbit clip, stage by stage, on the GPU lab and a Halo |
| `mesh-splat/`, `solv3r/`, `gsplat/` | the bake's own tools: cut-outs and mattes, camera solve and fuse, the splat trainer, VACE rings, the `.vsplat` and GLB writers |
| `mesh/`, `image/` | Meshy multi-image-to-3D; Qwen image edit (the clay) |
| `hosts/` | running steps on the Strix Halos: `strix-cpu/` (CPU steps and Blender), `strix-gpu/` (ROCm gsplat), `comfy/` (the GPU stages as ComfyUI queue jobs); `runpod/`, `colab/` |

Every character's files live in `local/art/generated/people/dagger-characters/ID/`, the tree the CMS reads:
- `00-brief` through `09-game`, the stage folders;
- `work/`, the bake's run folder (`work/NNN/A`);
- the record, `character.json`.

Characters are named by their CMS id, `npc-NNN` (Patch 2026-11-22). The run inside `work/` keeps the bare number, because
the bake scripts read a run id as `NNN-X`. The villagers baked before the move keep their numbers, and their run folders
stay in asset-pipeline's `live-evidence/`.

## Run a static NPC

From the Rusty Dagger root, one step at a time. Each step checks that the one before it has run.

```sh
S=authoring/tools/people/splat/static-npc/static-npc
$S init npc-023            # the approved front (and back, if the CMS has one) and npc.json; edit 00-brief/*.txt, rings.json
$S keys npc-023; $S clay npc-023; $S mesh npc-023; $S rig npc-023
$S guide npc-023           # look at a few guide frames: H3 poses the arms by the stick figure
$S clip npc-023            # look at a few clip frames yourself; no review gate (Patch 2026-11-22)
$S bake npc-023 --to r1    # --to r1 keeps the free round-1 fit for the graft (or $S r1 npc-023 after a plain bake)
$S bound npc-023
$S graft npc-023           # the free fit grafted on the face and hands: size 32k-graft beside 32k-face-share-cleaned
$S publish npc-023         # Patch looks at both sizes in the Workbench
$S ship npc-023 --size 32k-graft --said "Patch's words"   # final, Engine GLB with eyes and clips, inset core, page, CMS link
```

Patch shipped npc-023 grafted (2026-11-23), and npc-024 has a grafted size waiting for his look: the bound bake blurs where Meshy's clay is a
poor stand-in (mitten hands, a too-thick hooded head), and the free fit is sharp there. Skip `r1` and `graft` for a figure
whose clay is close. The core's size is `core_tris` in npc.json (2,400 as on npc-023; rusty-engine measured CPU skinning at
about 40 us a figure a frame at 2,400 and 14 us at 800; Patch is comparing the two on npc-024). The core comes beside the
Engine GLB as `ID.core.glb`, never in its place, and ready.json lists it as `core_glb`.

### A walker

`static-npc` also takes a figure that walks (npc-468, 2026-11-23: Patch asked for the animated NPC process as solid scripts):

```sh
$S init npc-468 --walker [--from DIR]   # --from: front.png/back.png given outside the CMS approval
$S keys npc-468; $S clay npc-468; $S mesh npc-468
$S rig npc-468             # Meshy's remesh + API rig (10 credits) and WAM r05 donor hands at the cuffs; check 02-guide/wip/check
$S guide npc-468; $S clip npc-468
$S bake npc-468 --to r1; $S bound npc-468; $S graft npc-468
$S walk npc-468            # skirt bones for a robe (npc.json "skirt": true), Mixamo Walking and Around, tidy, review stills
$S publish npc-468         # sizes 16k-tidy and 16k-graft-tidy, the robe on its skirt rig, the gentler walk for a long skirt
$S ship npc-468 --size 16k-graft-tidy --said "..."   # Engine GLB on the 22 Mixamo joints (+ skirt joints), clip fit, core, CMS link
```

npc-468's second round (Patch 2026-11-23: the legs disconnect at speed, goofy hands, a staff and staff clips):
- `$S hands npc-468` after `graft`: turn_hands.py re-rests painted open hands along the forearm, thumb forward. The retarget's
  hands follow their forearm, so a palm-forward painted hand stayed palm-forward through every clip.
- `"skirt_opts": "--solid 3 --fill-legs --fill-top 0.10"`: the bake never saw the shins under a robe, so legging rings are
  added from the shoe to 10 cm above the hem, in the colour and at the radius of the legging seen below it. Higher up, a robe
  front stretched thin at full stride shows them through.
- Walkers take the full walk; `"walk_clip": "gentle"` brings back the villagers' softer one for a long skirt.
- `"extra_clips": {name: [clip JSON, Mixamo GLB]}`: a character's own motions in its playable set and Engine clip fit. 468's
  staff walk, strike and cast are PINOC generations (`fbx_clip_dump.mjs` for the JSON); the GLBs stay on the NAS
  (`pinoc-clips/mixamo/staff-468`). `splat-people.py` does not pack them for the game yet.
- A held prop is an experiment in asset-pipeline `tools/splat-prop/`: `prop_splat.py` paints it from its concept onto a Meshy
  shape, `attach_prop.py` puts it in the re-rested hand along the thumb as size NAME-prop, which publish and ship take.

npc-468's third round (Patch 2026-11-25, r02 in the Workbench: the bag rides his hand, the staff is too thick and loosely held,
the PINOC staff walk turns the feet and doesn't loop). These are still experiments in asset-pipeline:
- **Staff walk:** `tools/splat-rig/layer_clip.py WALK STAFF-CLIP OUT`, once for the clip JSON and once for the Mixamo GLB. It
  takes the known walk and holds the right arm at the staff clip's average pose, with 0.6 at the shoulder and 20% of the
  walk's own swing. This is rusty-engine's joint-weighted clip layer (`AnimationLayerSet.Override`) baked into one clip,
  because the Workbench plays one clip at a time. The game could layer it live instead.
- **Bag on the hand:** `tools/splat-rig/hand_islands.py BODY RIG TRANSFORM` on the run's sizes and full bake, before
  `dagger-char bound --step adopt`. A relaxed hand hangs beside the belt, and its binding took a pouch strip, 208 Gaussians in
  the 16k body. Any part of a hand's binding that isn't connected to the hand itself takes its neighbour's binding.
- **Staff:** `tools/splat-prop/prop_mesh.py ... --girth 0.5 --grip-from BODY --transform T`. The shaft goes through the middle
  of the bake's hand Gaussians. The old X Bot palm guess only fits hands that turn_hands re-rested.

Weapons painted in hand, from four-view sheets (npc-471 sword, npc-467 staff; Patch 2026-11-25: "weapons on characters should
become the new normal"). This is the standard for armed characters. The weapon is in the paintings, carved into the clay mesh
and baked with the hand, so there is no prop to fit (the separate held-prop route above is for when a character must drop or swap it):
- **Four views.** `static-npc init npc-NNN --walker --from DIR` with `front.png`, `back.png`, `right.png` and `left.png` (her
  right and left; the CMS's `turnaround-4view-*` candidates) sets npc.json `"sides"`. Keys, clay (`clay-right.txt`,
  `clay-left.txt`), Meshy (four images) and the orbit (`<Picture 3>` right, `<Picture 4>` left; name them in orbit.txt) all
  take them. Pinning them as guide frames (`"side_guide": true`: right at 18, left at 54) made no visible difference on
  npc-471, so it is off by default. At full size four references don't fit the 5090 at 1920 px, so the clip scales them to
  1280 px (`REF_SIZE`, npc.json `ref_size`): 9 min on the GPU lab, peak 31.7 GB, no visible loss against full-size references
  on a Halo (2 h 51 min; npc-467, 2026-11-25). The CMS views are 832x1216, so 1280 carries all their detail. A three-view sheet (`side.png`, one side) worked too, but the sword swung through the
  front frames where the front painting drew it pointing down.
- **Clay of a foreshortened weapon.** Qwen draws a sword that points at the viewer as lying sideways in the front and back
  clay. Say in clay-front/back.txt that only the fist, guard and pommel show, then check: the back clay still needed the blade
  masked out (every pixel outside the painting's own outline, dilated 8 px, set to the background).
- **Rig.** A Meshy rig weighted npc-471's blade wholly to the hand. When Meshy refuses the clay (a content block: npc-467),
  the walker rig now falls back to `fit_rig.py`, and npc.json `"rigid_prop": "Right"` passes `--rigid-prop`: the staff is left
  out of the arm trace (which otherwise ran down the staff and put the hand at mid-thigh), the arm is set by its grip, and
  every vertex of the staff is bound wholly to that hand.
- **Walk.** The retarget swings a painted bent arm onto X Bot's arm direction, which turned npc-471's blade up across her
  chest. `layer_clip.py CLIP.json - OUT.json --hold rig --rig SCAFFOLD.glb --weights 'RightShoulder=0.6,RightArm=1,RightForeArm=1,RightHand=1'`
  gives the held bones the X Bot rotations that the retarget turns into the chest's own turn, so the weapon arm rides the
  chest exactly as painted. Do walking, around and idle into `09-game/wip/clips-held/` and set npc.json `"clips_dir"`: the
  walk step and the playable sets then use them.
- **Bake.** A weapon held out in front moves the bake's centre forward, so the face region now uses `bone_region.py --front
  auto` (the head's own median depth; with 0, npc-471's whole head sat behind it). The rings draw an overhead blade long:
  that is foreshortening of the body, not an error.

Two walker settings npc-468 needed:
- `"skirt_opts": "--solid 3 --inside-legs"` for a robe that ends above the ankle. The skirt step drops the legs inside the
  robe's bell (on skirt bones they rode the cloth). For a mid-shin robe, that made the shin vanish when a stride swung it out
  in front, so the shoe floated. `--inside-legs` keeps the ones coloured like the legs below the hem, and only within `--inside-band` (12 cm) above it,
  on their leg bones. The rest is still dropped: kept on the legs, the robe's inner cloth swung out through the robe as pale
  haze, and its dark folds higher up stuck out at the knee as shards (npc-468's two failed tries).
- `clean_opts` for a teal or green hood, as for green hair. The bound step now warns when the face or crown rule takes much.

A long cape or cloak behind the legs: `"skirt": true, "skirt_bones": 6, "skirt_rig_opts": "--cloak"` (npc-472, 2026-11-26,
the first long cape that walks). `skirt_bones.py --cloak` takes the Gaussians below the hips, behind the body and 2 cm clear
of the leg capsules, and hangs them on an open XPBD sheet over the cloak's own arc: bone columns at both edges, no wrap, and
nothing dropped as inside. 472's walk keeps the cloak whole, opens it at the stride with the boots under the hem, and no leg
comes through, at 400k and at 16k. The cape-layer route (bake bare, cut the cape) is no longer needed for a cape that hangs
behind; npc-461 and npc-462 use this too.

With a `backdrop`, the bound step's clean also drops Gaussians coloured like the key (`clean_bound.py --key`): 4,700 magenta
specks inside npc-468's robe, 1.2% of the 400k.

A walker binds as the villagers did: 2.5 cm of shell, 16k for a crowd, with the hands and a hooded head loose at 2.4 times
the shell. Without a Meshy mesh task (a Hunyuan3D-2mv mesh after a content block) the rig step fits the target skeleton
instead (`fit_rig.py`). Use the back painting when the
pair is solid: same pose, items on the right sides seen from behind, outlines that agree. A back that drifts from the front
makes H3 morph during the orbit, and front-only is better then (Patch 2026-11-23).

For cards beside the Gaussians (an experiment, in asset-pipeline): `tools/bbsplat-gsplat/character_cards.py ID` bakes 6,144 cards
from the walked full bake on the GPU lab, binds each card as the Gaussians around it are bound (skirt bones, loose hands), and
publishes a Workbench set with the playable clips. For the Engine (Patch 2026-11-26, all 15 shipped enemies), after `ship`:
`python3 -m bbsplat_gsplat.export_glb ATLAS final/ID.glb final/ID-cards.glb --binding ATLAS/binding.npz --rig playable/scaffold.glb`
(and again with `--core final/ID.core.glb` for `ID-cards.core.glb`). `--binding` puts the cards on the same rebinding as the
Workbench set, skirt joints by name; without it they take the scaffold mesh's skin and a cloak follows the legs. ready.json
lists them as `cards_glb` and `cards_core_glb`. The card bake's face seed uses `bone_region.py --front auto` too (ten of the
fifteen enemies hold a weapon in front, and `--front 0` found no face).

### Repairs without a rebake

Edits to a finished bound body (Patch 2026-11-26). They change the run's body folders in `work/NNN/A/bound/`: find the one a
published size is hard-linked from by inode (`find work -inum $(stat -c %i 09-game/bound/sizes/SIZE/splat.npz)`), write the
fix to a new folder, keep the original in `bound/pre-rigid` or `bound/pre-blade`, move the fix into place, then `publish` (and
`ship` again if shipped). The tools are in asset-pipeline:
- **A weapon that wiggles in the walk** (399, 459, 460, 469): Meshy's rig traced the arm along the haft and put the hand bone at
  the weapon's head, so the haft was shared with the forearm, hips and legs. `tools/splat-prop/rigid_weapon.py BODY OUT --rig
  RIG --transform T --arm-z Z --y-range 0.45,1.03 --plot SEL.png` binds every Gaussian of the weapon, and the gripping hand,
  wholly to the hand. Look at `--plot` before using it; `--arm-z` keeps the arm itself out of the box. 470's axe was already
  rigid.
- **A blade that baked short or streaked** (461, 472: painted pointing at the viewer in the front views):
  `tools/splat-prop/blade_patch.py BODY OUT --rig RIG --transform T --base X,Y,Z --dir DX,DY,DZ --length 0.46` clears the stub
  and tiles a flat steel blade of Gaussians on the hand. The colour takes the stub's brightness on a neutral steel tint (472's
  stub held magenta key spill). Patch: good, with some style mismatch; judge in game. 462's own 16k blade is as sparse, so
  transplanting a blade from another character does not help.
- **A staff on a Meshy rig** (458, 468): Meshy gave the lower staff to the nearest leg, so it broke at the knee. The walker rig
  now runs `tools/splat-rig/prop_weights.py` when npc.json has `rigid_prop` (robust shaft axis, 6 cm radius), before the bake.

### Binding on a fitted rig: measure, then fix

`fit_rig.py` rigs (the creatures, and anything else without a Meshy rig) had five faults, which show as splats sliding, tearing or
streaking in the walk. They were found on 029 and 010 and fixed there and on the seven walkers refitted on 2026-12-02 (history under
Creatures, batch 4). Check every new walker before Patch's look, bare skin above all. The tools are in asset-pipeline `tools/splat-rig/`.

1. **Measure.** Run `bind_check.py` on the 16k graft body with `09-game/bound/clips/walking.json`, the rig, and the run's
   `bound/score/transform.json`:
   - `bind_check.py drift BODY RIG TRANSFORM CLIP OUT.png` measures how far each upper-chest Gaussian moves against Spine2 over the
     walk. Hundreds over 2 cm mean the chest is led by a bone it doesn't follow, and the per-bone list names it (a clavicle, Neck,
     Head or an arm). 036 went from 1,367 to 48.
   - `--ref Hips --box x0,x1,y0,y1` round the buttocks does the same for the hips.
   - `stretch` finds seams: a line over 2x is a buttock led by its thigh, or a cuff on the wrong bone.
   - Also look at the Workbench bone overlay: Patch spotted 029's low neck there.
2. **Fix the rig** once per character. Each tool keeps every other joint's world position and rewrites the inverse bind matrices,
   so existing bindings keep their meaning. Keep the old rig beside the new one.
   - *Neck, head and shoulders* sat at the template's heights (029's Head was 10 cm under her chin). `fit_rig.py` now fits them to
     the front profile. On an older rig, run `upper_refit.py rig SCAFFOLD OUT --set Neck=x,y,z --set Head=...`, taking the
     positions from the joints of a fresh `fit_rig.py` run's rig. That covers the Neck, the Head, both shoulders and both arms; its
     report says how far the other joints moved.
   - *Wrists and elbows:* a wide-A spread hand put the wrist in the palm. Run `wrist_move.py rig SCAFFOLD OUT --body B --transform T`
     (`--at L,R`, or `--keep-wrist --elbow 0.53` to move only the elbow).
   - *Breast bones,* for bare or close-fitted chests: `chest_bones.py rig SCAFFOLD OUT --body B --transform T --under Y --top Y --wall Z`.
     Read the three values off a depth-per-height table of the torso. The bones are LeftBreast and RightBreast under Spine2; clips
     leave them at rest, so they ride the chest.
   - Install the result as `02-guide/scaffold/scaffold.glb`, and in the skirt rig's folder when there is one.
3. **Rebind** each base body (`bound-cleaned`, `sizes/16k-face-share-cleaned`, `sizes/16k-graft`), keeping the original as
   `NAME.pre-*`. Each tool takes `BODY OUT --rig RIG --transform T`. Run them in order:
   1. `upper_refit.py bind`: face, neck, hair and shoulder caps. Use `--hair-lum 0` when there is no long dark hair.
   2. `chest_bones.py bind --clavicle-keep 0.5`: clavicle and arm weight off the chest, a rigid ribcage, and the breasts on their
      bones. Use `--no-breasts` on a rig without breast bones. The Mixamo walk holds the left clavicle turned 13-28 degrees.
   3. `wrist_move.py bind --keep-rigid 0.98`: weapons and shields keep their one bone.
   4. `hip_blend.py`: Hips blended into each thigh down its length. Rigid glute bones would tear at the fold.
   5. For bare legs, `leg_gap.py --max-hips 0.1`: drops see-through Gaussians standing between legs that touch at rest. For
      front panels, run `panel_weights.py` before it.
4. **Walk:** `static-npc walk ID --gpu HALO` (clips and tidy). Then run the fixes that change only looks on the tidy bodies:
   - `joint_needles.py` cuts needles along a straight arm that stick out of the bent elbow. For the elbows:
     `--joints LeftForeArm,RightForeArm --radius 0.09 --along 0.4 --max 0.01`.
   - `leg_trench.py` recolours the dark crease where the legs touch to the leg's skin.

   If only tidy bodies changed, run `publish` alone.
5. **Check, publish, ship:**
   - Render check: `CHAR=ID GPU=HALO HALO=HALO CLIPS_TAG=-check scaffold/bound_run.sh WORK RID-A clips SIZE`, then
     `scaffold/clip_compare.py`.
   - Measure again, then `static-npc publish`.
   - After Patch's look, `static-npc ship`. `bound_to_glb.py` writes breast bones as joints after the 22, under mixamorig:Spine2.

### Creatures

`static-npc init creature-NNN --creature quadruped|spider|ghost|flyer|biped` (2026-11-26). A creature runs as `cNNN`
(`work/cNNN/A`; `bound.py run_num`) and publishes under its own id. A humanoid creature (orc, zombie, daedra, lich) is a walker
(`--walker`) and goes the whole route above; the spriggan (creature-002) did. For the others the steps are `keys`, `clay`,
`mesh` (a Tripo site mesh), `guide`, `clip`, `bake --gpu den-m5 --to fuse`, then round 0 and 1 on Colab (`STEPS="bake:r0"`). The
bound route's Mixamo scaffold does not fit them, so the rig and motion are asset-pipeline tools (`docs/creature-splats.md` there,
"The route"): a rig placed by hand on the mesh (`hand_rig.py`, `flyer_rig.py`) or an anymove rig, the round-1 free fit bound to
it after the fact, and motion from a Mixamo walk retargeted about the rig's rest, a scripted gait (spider, scorpion), an
in-place wing beat (flyers), travelling waves (`chain_wave.py`: slaughterfish, lamia, dreugh) or an anymove capture
(quadrupeds); `creature_playable.py` publishes the Workbench set.
- **Shipping** (Patch 2026-12-01, every creature: "all good to be finalized and marked ready for dagger export"): `static-npc ship
  creature-NNN --said "..."`. A humanoid creature ships like a villager (`--size 16k-graft-tidy`: Engine GLB, core, CMS link).
  The others file their Workbench playable as `09-game/bound/final` (`--from PLAYABLE_DIR` when `work/cNNN/A` has several) and
  get an Engine GLB on their own skeleton (`scaffold/creature_to_glb.py`, 2026-12-01): `ID.glb`, every rig joint under its own
  name (8 to 65), the full ~400k bake (19-20 MB), plus `ID-walking.glb`, a clip pack on the same joints, as a static NPC's clips
  are; play it with `AssociateAnimationClipPackByJointNames` (Mixamo clips do not fit these rigs). Their idle, attack and hurt are
  more packs on the same joints, `scaffold/creature_actions.py WALKING.glb SPEC.json FINAL_DIR ID`, from a per-creature spec in
  `work/actions/actions.json` (its `about` says what each clip does): a base pose (rest, the walk looping, or one walk frame),
  then optional Mixamo motion retargeted as world turns (`from`; bipeds take `fighting-stance-idle` and
  `sword-and-shield-slash` from the PINOC library on disk), waves, eased keys and moves, all turns about world axes. Rerun
  `character/dagger-char page` after, so `ready.json` lists them. A part the rig glued to the wrong bone (the centaur's spear and
  arm on its torso, the wraith's blade on its head, the sabertooth's jaw on its skull; #11377) gets joints of its own and its
  Gaussians' weights moved onto them from `work/actions/joints.json`, which `ship --glb-only` passes to `creature_to_glb.py
  --joints`; run creature_actions.py after it. Sparse, speckled Gaussians a clip turns to the camera (the bear's belly as it
  rears; #11383) are darkened from `work/actions/shade.json` (`--shade`) the same way. A walk too slow for how fast the creature goes gets a `move` (the walk sped
  up and its swings lengthened), which splat-enemies.py plays as the walk. Flyers and swimmers keep the walk as their idle. `ready.json` marks them
  `creature_rig: true` with `clips`. `ship --glb-only` rewrites the GLB of a creature already filed. All 26 pass the glTF
  validator and rusty-engine's importer (`rusty-asset-import plan`) with 0 diagnostics.
- **Into the game:** `authoring/tools/people/splat-enemies.py creature-NNN ...` puts a shipped creature in the art pack's
  `splatEnemies` as the classic monster of mobile NNN (its name, role and world scale in the script's `CREATURES`): a humanoid one with
  the shared combat clips fitted to it, an own-rig one with its own clip packs (`OWN_CLIPS`: a clip it lacks plays its walk,
  and without a death clip it falls as its classic corpse). Then `scripts/data-sync.sh ship art` and `ship animations.rpak`.
  After any splat-enemies.py run, `python3 -I authoring/tools/people/splat/gsplat/hurt_sides.py art` again: it states the
  hurt clip for each side a blow comes from (`hurt-front` ... `hurt-back-right`, `hurt-head`), fitted or turned for every
  character, which a character rewritten without them lacks (it then flinches by its one `hurt` clip).
- **Runtime size** (Patch 2026-12-01, "Yes, distil them"): `static-npc csize creature-NNN` (on Colab: `STEPS=csize
  hosts/colab/colab-lane.sh bake2 colab-bake2:creature-NNN ...`). `bound_run.sh csize N` puts the round-1 bake in the final's
  metres (`scaffold/creature_size.py prep`), renders 252 views round it at 2176 px aimed at its own centre and size, seeds N
  (npc.json `sizes`, 32000), trains 15,000 steps with no scaffold shell, and binds the result to the rig (`export_bound.py`,
  identity transform); the step then makes it the final's body (`32k.vsplat`, the full bake a variant), writes `ID.glb` from it
  and keeps the full bake's as `ID-full-bake.glb`. About 25 min on an L4. All 26 (2026-12-01): 32,000 Gaussians, 25.6-28.9 dB on held-out
  views against the full bake (median 27.6), 1.67 MB instead of 19-20; the GLBs pass the validator and rusty-engine's importer;
  Workbench sets `creature-NNN-creature-playable-20261201-r01` (32k, the full bake a variant). A creature made before
  hull_filter.py (009) distils from its round-1 splat.
- **`keys` cuts a creature's paintings with AlphaAnything Klein** (`image/klein_cut.py`, Patch 2026-11-30) on a Halo's ComfyUI
  (`cut_host`, default den-m5; about 45 s a painting). It describes the whole figure from `cut_description` (name the thin and
  detached parts: wings, tail, flail chain) and uses only the alpha, on the painting's own pixels, cut at 128. It fails when
  the generated picture differs from the painting by a mean RGB over 40 inside the alpha (5-9 on 022, 011, 041, 042), and
  prints the IoU with the flood cut (0.90 on the dreugh, whose leg gaps the flood cut fills). `--cutter flood` or npc.json
  `"cutter": "flood"` goes back to `flood_cut` (still the default for villagers).
- **Check the keys for key-coloured holes before the clip.** `open_holes` 300 opened the gargoyle's grey skin highlights (the
  painting's background grey) as holes, so its keys showed key colour inside the body and H3 painted them as glowing runes, green
  and then magenta (creature-022, 2026-11-30). 20000 opened only the real gaps between limbs.
- **`"fit_height"`** for wings raised towards the camera: the creature's largest extent fills 1675 px by default, and in the
  perspective guide the near wingtips of the harpy and dragonling 034 left the frame; 1400 kept them in. The guide step
  rewrites the keys on the key colour at the same size (`static-npc keys` alone writes them on grey).
- **Back clay prompts say the face is hidden** ("the face is on the far side: no face, no eyes and no teeth are visible").
  Listing the face made Qwen turn the head round (rat, ghost).
- **`"no_rings": true`** for quadrupeds, spiders and flyers: the repaint rings are human VACE prompts and repainted the
  sabertooth as a sitting tiger (41 of 81 frames dropped at match). r1-data is then the orbit alone.
- **`"key_fill": T`** when the key colour is painted into the figure (the ghost's magenta robe tears, the imp's wing
  membranes): `orbit_views.py --key-fill` greys key-coloured pixels inside the matte.
- **BiRefNet is required:** `static-npc bake` sets `BIREFNET_REQUIRED=1`, and the stage retries once and then stops instead of
  falling back to the colour key (the ghost's rebake lost BiRefNet and kept the pink room).
- Every creature record in the CMS has an approved four-view turnaround (Patch 2026-11-26; creature-010 is being redesigned).
- **Check the side views against the front and back** before using them: on batch 1 (2026-11-27) creature-012's and
  017's sides carried the weapon or the gear differently, so their npc.json drops `sides` and the orbit is front/back only.
- **One-handed weapons in the clay front:** Qwen drew 007's scimitar lying across the thigh. Describe what the painting
  shows, literally ("below the vambrace only the fist, the guard and a short blade tip pointing down beside the right
  thigh show, exactly as painted. No blade crosses in front of the body"), with a negative ("sword lying sideways, blade
  across the body"), and try a few seeds (`02-guide/wip/clay-try/`). Note the weapon in `weapon_note`, leave `rigid_prop`
  out (staffs only), and bind it after `bound` with asset-pipeline `tools/splat-prop/rigid_weapon.py`.
  creature-007 (2026-11-27): the orc is broad, so the default box (`--beyond 0.26`) took the forearm and the outer thigh;
  `--beyond 0.45 --wrist-y 0.84 --arm-clear 2 --y-range 0.55,0.84` took the fist and scimitar alone (check `--plot`). The
  scimitar, held level and pointing forward, still baked as a 5 cm stub (the front views foreshorten it), so `blade_patch.py
  --base -0.58,0.73,-0.21 --dir 0,0.12,1 --length 0.58 --width 0.07 --clear 0.08 --colour 0.62,0.64,0.68` replaced it on every
  body (one fixed `--colour`: left to itself it took 0.31-0.54 grey from each body's stub).
- **Batch 2 (2026-11-27/28: 015 skeletal warrior, 021 orc shaman, 024 orc warlord, 030 vampire ancient, 032 lich).**
  - **Meshy ran out of credits** (402 "Insufficient funds"): 021, 024, 030 and 032 took npc.json `"mesher": "hy2mv"` (local
    Hunyuan3D-2mv) and every one `"rigger": "fit"`. Do not buy credits.
  - **`fit_rig.py` template arm.** An arm the slices cannot follow (015's left behind the shield, 024's right with the axe,
    both of 030's under the cloak) now takes the template's elbow, wrist and fingertips from the fitted shoulder, with a
    WARNING and `fit.json` `"template": true`, instead of stopping. An arm that traces short (015's right stopped at the
    axe, 0.72 of the template) is forced with npc.json `"fit_opts": "--template-arm Right,Left"`. Check the joint chains
    against the clay before the clip.
  - **Staffs (021, 032):** `rigid_prop` plus held clips, as for npc-467: `layer_clip.py` 385's walking/around/idle `--hold rig
    --weights 'RightShoulder=0.6,RightArm=1,RightForeArm=1,RightHand=1'` into `09-game/wip/clips-held`, npc.json `clips_dir`.
  - **Repaint check false alarm (024):** VACE repainted the torn cloak and pitted helmet clean, `repaint_match.py` read that as
    new content and dropped 30 of 81 head-high frames (over 33%: bake stops). npc.json `"match_opts": "--max-ignore 0.5"` (as
    453) and `static-npc bake creature-024 --resume match` dropped none. Look at the control/VACE pairs first: a real
    content change (a different figure) is a reason to stop.
  - **Axes (015, 024):** `rigid_weapon.py` after bound on every body (`bound-cleaned*-tidy`, `16k-face-share-cleaned`,
    `16k-face-share-cleaned*-tidy`, `16k-graft*-tidy`; originals in `bound/pre-rigid`). The default box took the thigh
    and, on 024, the cloak edge: 015 `--beyond 0.45 --wrist-y 1.06`, 024 `--beyond 0.44 --z-range -0.12,0.7`.
- **Batch 3 (2026-11-28: 029 daedra seducer, 035 fire, 036 iron, 037 flesh and 038 ice atronach).**
  - **Tripo site meshes:** `"mesher": "tripo"` copies `02-guide/wip/mesh-tripo/model.glb` (multiview: the four clay
    views in the Front/Left/Right/Back slots, H3.1, texture off, 200k faces, 30 credits; task id in `source.txt`). Tripo
    asks once for an over-18 confirmation on some figures (035, 037): Patch confirms it himself.
  - **Short traced arms:** `fit_rig.py --min-arm 0.7` (default) extends an arm that traces under 0.7 of the template along
    its own traced direction (029's arms close to the body, 0.34/0.64) instead of the A-pose template arm.
  - **The GPU lab is ComfyUI-only** (Patch 2026-11-28, after two lab crashes during a round 0 there): the clip still
    queues on the lab's ComfyUI, `static-npc bake ID --gpu den-nimo --to fuse` runs frames, mattes, cams and fuse on a
    Halo, and the Colab lane takes `STEPS="bake:r0 bound graft walk"` (r0, rings, r1 on Colab; VACE queues on the lab's
    ComfyUI). Colab has no Solv3R, so cams stay on the Halo.
  - **Off-key clip backdrops:** clips made after a lab ComfyUI restart came back on pale pink, lavender or white rooms
    with floor shadows; BiRefNet still cut them clean. A Colab runtime that fails ssh setup three times (038) drops the
    lane: rerun it.
- **Batch 4 and Patch's review fixes (2026-11-29: 016 giant, 025/026 frost/fire daedra, 027 daedroth, 031 daedra lord,
  033 ancient lich; review of 015/024/028/029/030/032).** Binding repairs after `bound`, on every published body (`bound-cleaned*-tidy`,
  `16k-face-share-cleaned`, `16k-face-share-cleaned*-tidy`, `16k-graft*-tidy`), each written to a fresh folder with the original
  moved aside (`bound/pre-rigid`, `pre-panel`, `pre-cuff`, `pre-fix`), then `static-npc publish` and an md5 check of the published
  `binding.npz` against the work bodies (`08-final/bound` holds the full bake's):
  - **Weapons:** `rigid_weapon.py` with a box per creature, plotted first: the default box took thigh strips (016, 027) or cut
    blade tips (026, 031). A `rigid_prop` staff can still leave its foot on a toe and its top on the upper arm: 033's left a
    splinter on the floor in the walk, so `rigid_weapon.py` over the whole staff column too (`--y-range -0.05,1.9`, a
    `--z-range` round the staff, `--arm-z/--arm-clear` keeping the forearm off).
  - **Front panels between the legs** (024, 028, 032: "broken bits on legs"): asset-pipeline `tools/splat-rig/panel_weights.py`
    shares the panel between both legs and Hips, so it stretches instead of tearing (tune `--hem`/`--width` by plot).
  - **Stray bindings** (`tools/splat-rig/adopt_weights.py`): a cloak's skirt bones take the backs of knee and boot cuffs just
    past the cloak's leg margin (028, 024, 033: "legs attached to cloak"): `--bones 'Skirt*' --shin-dist 0,0.12-0.16
    --y-range 0.05,KNEE --to` the legs; a hand that hangs by a thigh guard takes its edge (031): `--bones LeftForeArm,LeftHand`
    and a box; pauldrons on the shoulder bones slide on the chest because the walk turns the clavicles with the arm swing:
    `--bones LeftShoulder,RightShoulder --move-to Spine2 --fraction 0.75`.
  - **A rig centred on a bounding box that a shield or staff widened leans** (015, 021): `fit_rig.py` now centres on the head band.
  - **Torsos that shift with the arms or spine, and breast bones** (029, 010, Patch 2026-12-02; the procedure is under "Binding on
    a fitted rig" above): asset-pipeline
    `tools/splat-rig/chest_bones.py rig` adds LeftBreast/RightBreast under Spine2 to the character's rig (installed as
    `02-guide/scaffold/scaffold.glb`, fit_rig's kept as `scaffold-fit.glb`; the joints are appended, so old bindings keep their
    meaning, and the clips leave them at rest on the chest); `bind` takes clavicle and arm weight off the chest, makes the ribcage
    rigid on Spine2 above the under-bust and puts the breasts on their bones. Region per character from a depth-per-height table.
  - **A wrist in the palm** (029's wide-A hands: the thumb stayed on the forearm and the hand split in the walk):
    `tools/splat-rig/wrist_move.py` moves the Hand joints back to the body's wrists and rebinds; `fit_rig.py` now finds a spread
    bare arm's wrist as the narrowest slice above the hand.
  - **Panels, not a skirt** (029 v3: a front flap and one sheer panel on one leg, the other leg bare): no skirt bones (`npc.json`
    `skirt: false`), `panel_weights.py` on the pre-skirt bodies, then `static-npc walk` and `publish`.
  - **Second pass on 029/010 (Patch 2026-12-02), found by measuring** each Gaussian's drift against a bone over the walk and the
    neighbour-distance stretch, not by eye: `hip_blend.py` (buttocks led wholly by the thigh: Hips blended into each thigh by distance
    down it), `leg_trench.py` (dark crease where the legs touch at rest, recoloured to the leg's skin), `chest_bones.py
    --clavicle-keep 0.5` (the Mixamo walk holds the left clavicle 13-28 degrees turned, so nothing below its joint may follow it),
    `wrist_move.py --keep-wrist --elbow 0.53` (move the elbow with the wrist) and `joint_needles.py` (needle Gaussians along a
    straight wide-A arm stuck out of the bent elbow).
  - **Neck, head and shoulders too low on a fitted rig** (029, Patch 2026-12-02 with the bone overlay: "shifting weirdly between
    chest and head"): `fit_rig.py` kept the template's heights, and her Head sat 10 cm below the chin, the Neck at the cleavage, the
    shoulder joints mid upper arm. asset-pipeline `tools/splat-rig/upper_refit.py rig --set JOINT=x,y,z ...` moves joints (the rest
    keep their world positions) and `bind` rebinds face, neck, hair and shoulder caps; then `chest_bones.py bind` and `wrist_move.py
    bind`. `fit_rig.py` now fits the neck and head to the front profile when the chin shows clearly; it would raise the neck 8-11 cm on
    015, 021, 030, 035, 036, 037 and npc-467 too. Those seven were refitted the same day (Patch: "Refit all seven"): the new
    fit's neck, head and shoulder joints on each rig, `upper_refit.py bind --hair-lum 0`, `wrist_move.py bind` (`--keep-rigid`, so
    weapons and shields keep their one bone) where an arm moved, `chest_bones.py bind --no-breasts`; Workbench `ID-bound-*-20261202-r01`,
    shipped with 029 and 010 on Patch's "Ship all nine". `scaffold/bound_to_glb.py` writes breast bones as joints after the 22
    (and any skirt bones) under mixamorig:Spine2: no clip channel, so they ride the chest, ready for a jiggle driver.
  - **Check without a GPU:** skin the centres with `clips-tidy/data/poses-bound400k-walking.npz` (`bound400k.npz`, the full bake
    in the render frame, same order as `bound-cleaned*-tidy`) or `poses-body-walking.npz` (`body.npz`, the graft size) and draw
    them as discs; old against new binding shows a torn cuff or a left-behind splinter clearly.
  - **Colab:** a runtime that will not start at all (bake3, 2026-11-29) fails every setup try; run the lanes one after another
    on the runtime that works.
- **Stick guides centre on the hips** (`stick_fit.py`) and the guide's head sits over the neck (`blender_path.py`), both
  since 2026-11-27: a big forward-leaning orc (007) was centred on its bounding box, and its head floated 35 cm forward.
- H3 drew batch 1's magenta key as a pale lilac studio with floor shadows (as on 457); BiRefNet cut it clean (007's mattes).

Settings live in `00-brief/npc.json`:

| Key | What it does |
| --- | --- |
| `view_yaw` | The paintings' angle, measured from the outlines when not set. With one painting the measure can be fooled: npc-024's ragged hem gave -35 degrees for a square-on front (outline IoU 0.763 against 0.742 at 0), so compare the mesh's outline at 0 before the guide and set 0 when the painting is square. |
| `backdrop` | `"R,G,B"`: a chroma-key clip. The keyframes and the lit guide sit on that colour (say it in orbit.txt too), and the bake's mattes open every enclosed patch near it and take its spill off the edge (`key_holes`, default 60; `despill`, default 2 px). Pick the colour furthest from the painting's palette in OKLab. npc-024 used magenta (his hair is green); H3 drew it as a flat (247,94,184), spread about 2, and the cuts opened between claws and hem tatters with no pink rim. **Green does not hold:** npc-026's keyframes and guide were bright green and H3 painted a white studio with floor shadows (the mattes still cut her clean, 2026-11-24); use magenta. The clips do not always come back on the key (457 pale grey, 459-461 pinks), so a key-coloured patch now opens only where BiRefNet too sees background: before that, pale skin and armour highlights were opened and baked as holes (457's arms and face, 2026-11-25). |
| `clean_opts` | Options for `clean_bound.py`: `"--no-face --no-crown"` for green hair or a crown. Its face rule removes greenish Gaussians on the head and its crown rule recolours the top of the head to the hair, both made for 381's strays (npc-024: they took his hair and his gold crown). |
| `hands` | `front` (the default) when the hands are held in front, as on a staff; `sides` when the arms hang. |
| `head_axis` | The head's turning axis, for a far-forward head. |
| `loose`, `loose_factor`, `shell_m` | How much room the bound bake gives the scaffold. A bone name takes its descendants; `Hips=` is that bone alone (458's kilt panel below the belt; plain `Hips` is the whole body). |
| `sizes` | The runtime sizes to distil. |
| `front_only` | No back painting. The orbit's back is H3's own. Patch prefers this to drift from an angled back painting. |
| `sides` | `["right", "left"]`: side paintings from a four-view sheet (set by `init --from`). `side_guide` also pins them in the orbit. |
| `rigid_prop` | `Right` or `Left`: a staff painted in that hand, bound wholly to it by `fit_rig.py --rigid-prop` (or, on a Meshy rig, `prop_weights.py`). Staffs only, floor to head: `prop_weights.py` refuses a one-handed weapon (under half its pick on the hand already; creature-007's scimitar, 012's mace) and the rig keeps Meshy's weights; bind such a weapon after `bound` with `rigid_weapon.py`. |
| `clips_dir` | The character's own walking/around/idle clip JSONs (e.g. the weapon arm held as painted, `layer_clip.py --hold rig`). |
| `rigger` | `fit` to fit the target skeleton instead of Meshy's rig (automatic without a Meshy task). |
| `fit_opts` | Extra `fit_rig.py` options, e.g. `"--template-arm Right,Left"` for arms the trace cannot follow (creature-015). |
| `match_opts` | `repaint_match.py` options for the bake's match stage, e.g. `"--max-ignore 0.5"` when VACE cleans up a torn garment (creature-024, 453). |
| `creature` | `quadruped`, `spider`, `ghost`, `flyer` or `biped` (set by `init --creature`): the creature prompts and no walker steps. |
| `no_rings` | Skip the repaint rings, refs, VACE and match: r1-data is the orbit alone (non-human creatures). |
| `key_fill` | Grey key-coloured pixels inside the matte (`orbit_views.py --key-fill T`). |
| `cutter` | `klein` (creatures' default) or `flood` (the others'): how `keys` cuts the paintings. |
| `cut_description` | Klein's description of the whole figure, e.g. "The complete gargoyle, including both wings, the horns, the fur loincloth and the spiked flail with its chain." Default: "The complete NAME, including every limb, wing, tail and horn, and anything it holds or wears." |
| `cut_host` | The Halo whose ComfyUI runs the Klein cut (default den-m5; den-nimo once its AlphaAnything node is active). |
| `fit_height` | A creature's largest extent in px of the 1920 keys and guide (default 1675). 1400 for wings raised towards the camera in the side views (harpy, dragonling 034): at 1675 the perspective guide cut their tips. |
| `skirt_rig_opts` | Options for `skirt_bones.py rig`: `"--cloak"` for a long cape behind the legs (with `skirt_bones: 6`), `"--slit"` for a skirt that parts at the front. |
| `gpu_host` | Where the bake's GPU stages run: `gpu-lab`, or a Colab ssh alias (`colab-bake`); the Colab lane sets and resets it. |
| `rusty_human` | Static NPCs: the guide is Patch's rusty-human MPFB body, drawn by Puppet Studio (`mannequin render-guide`), in place of the Blender stick. `{"preset", "params", "pose", "guide_surface", "fit"}`: written to `orbit/rusty_human.json`; `source.png` links the 1920 front key and Studio fits the body to it (`"fit": false` keeps the pose as given); framing is set to the keys' (fit_height, floor 1799), eye level, keys remade on the backdrop. `guide_surface` defaults to `mannequin`: the dressed body leaked its sleeves, dress and wig into npc-019's clip. Studio's fit leaves the elbows bent and the arms out, and H3 copies the hands held out: set the pose by hand (019: `arms -32, forearms 0, armPitch 0, elbowFlex -32`) and check the guide's frames 0, 12 and 18. |
| `extra_ring` | `NAME:LOW,HIGH:FOV:TARGET_Y`, bake.sh's fourth close-up repaint ring (rings.json `NAME`, `negative-NAME`); npc-019 tries a level face ring, `face:-5,20:8:0.39`. |

`ship` runs `dagger-char bound ID --step choose --size NAME --patch-said "..."`, which writes `ID.glb` (with the eye mask
when `character/eye_picks.json` has the character's eye centres) and the static NPC's own clips, `ID-idle.glb` and
`ID-look.glb`, and lists the character in `ready.json` as `static`. It then runs `scaffold/core_extract.py` for the core
and `dagger-char page`, and posts the CMS link (`{"addPipeline": ID}` to `/api/characters/ID/links`). Commit
`authoring/cms/links.json` afterwards.

Eye picks are by hand: `scaffold/eye_mask.py ID.glb OUT.glb REPORT.png` runs the search, which often finds brow shadow
instead. The report crops the 512 px render to x 128-384, around the eyes' mean height, at twice the size, so convert from
report pixels before writing `--eyes` and the picks (npc-023, 2026-11-23). A bare skull (npc-024) gets none.

**Where each character is:** the CMS's character stages page (http://192.168.1.10:8784/#pipelines) reads every character.json, and
`static-npc` keeps those current: each step marks its stage running (step, host, time), then done, on hold with what comes next,
or failed with the error, and publish links the Workbench sets (Patch 2026-11-25). `static-npc sync NPC` rewrites them from what
is on disk, after manual work or for an older character.

## Hosts and shared resources

- **GPU lab (the 5090):** training, VACE and the H3 clip run there. The bake stages its trainer and tools to
  `/workspace/RUN/tools` under `/tmp/gpu-lab-claude.lock`.
- **Strix Halos (den-m5, den-nimo):** the bake's CPU stages run there. Run `hosts/strix-cpu/setup.sh den-m5 den-nimo` once
  after the tools change. It syncs them to `~/.local/state/asset-cpu/rusty-dagger`, apart from asset-pipeline's copy.
  With `GPU=den-m5` or `GPU=den-nimo`, the GPU stages run as jobs in that Halo's ComfyUI queue (since 2026-11-28,
  `hosts/comfy/README.md`). They wait for its VACE and BiRefNet prompts instead of sharing the GPU. If no node answers on
  8188, the stage falls back to ssh. `VIA_COMFY=0` forces ssh.
- **Colab (Patch's compute units):** the splat bakes (`r1`, `bound`, `graft`, `walk`) run on Colab L4s through the `colab-bake`
  ssh aliases (`hosts/colab/README.md`); ComfyUI work stays on the 5090. Two runtimes at most. After `colab stop -s NAME` run
  `ssh -O exit ALIAS`, or the next lane rides the dead master. A refused allocation right after a stop clears in a few minutes;
  the lane stops on a failed setup instead of baking without tools. About 3.9 units per walker on an L4.
- **Before heavy work:** run `art-tools status`, and wrap long jobs in `asset-resources run`.
- **Long steps** (`clip`, `bake`, `bound`): run them as background jobs. Never edit a script a running chain is reading:
  write a new file and move it into place.
- **Things that stay in asset-pipeline** (`ASSET_PIPELINE` overrides `~/dev/asset-pipeline`):
  - the Workbench gallery and its importer (publish);
  - `.api.env`, which holds `MESHY_TOKEN`;
  - the older runs' `live-evidence/`;
  - X Bot;
  - `tools/fast-bound` (the Hunyuan3D-2mv mesh fallback on a Meshy content block).

## Checks worth keeping

- **The rig:** `head_zone_on_head` should be near 1.0. Lower means the face tears in the look clip (017).
- **A walker's binding:** run asset-pipeline `tools/splat-rig/bind_check.py drift` and `stretch` over the walk (see "Binding on a
  fitted rig"). A slide you can see in the Workbench shows there as a number and the bone leading it.
- **Before publishing:** run `face_seethrough.py --box whole --yaw N --png`. It finds see-through patches on the face and
  the robe.
- **`ready.json`:** `dagger-char page` rebuilds it with each character's `eyes` (blink mask) and `static` flags. Check the
  diff before committing anything that depends on it.
