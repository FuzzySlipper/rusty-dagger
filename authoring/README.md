# Authoring

Art for the visual refresh: raw Daggerfall exports go in, reviewed finals come out. Generic tooling comes from Asset
Studio (`studio`; project file `asset-studio.json`); everything Dagger-specific is here. The prompt generators the batch
runners, `surfaces/`, `scenery/`, `ui/`, `paper-doll/` and `weapons/h3.py` call, and the DeepBump install `relief/` uses,
are still asset-pipeline's (`ASSET_PIPELINE`, default `~/dev/asset-pipeline`) until Studio has them.

This file holds only what goes wrong at the keyboard. How the pipeline works and why is on the wiki:
`wiki/rusty-dagger/art-conversion`, `wiki/rusty-dagger/parts-rig-people` and `wiki/rusty-dagger/first-person-held-art`.
Each tool's usage is in its own header.

```
authoring/
  cms/      Daggerfall's Asset Studio plugin: the data editors, world views and catalog (the Daggerfall tab)
  tools/    shared/ (what every 2D area runs: batches, cut-out, finals, matte, ledger, promote), paper-doll/ (bodies,
            heads, worn layers, doll preview), scenery/, surfaces/, terrain/, groundcover/, trees/, rocks/ (rocks, logs and
            dead trees, models and placed props), hanging/ (the roots, chains, cage and lanterns that swing), ui/ (screen
            export, UI art kit), weapons/, mounts/, fp-arms/ (first-person.rpak), music/ (music.rpak)
  specs/    tracked contract specs: items, worn, paper-doll, spells, effects, scenery, people, ui, weapons
  ledger/   <area>-notes.json: status and notes per image key, the only hand-edited tracking input

local/art/  (ignored, beside the other working files in local/; see the README)
  reference/  importer exports of the classic art
  generated/  finals (one directory per area), studies/, source-edits/
  review/     generated review pages and ledgers
```

`authoring/` holds tracked files only. A path says what a file is: `local/art/reference` → `local/art/generated` →
(accepted) the art pack, `content/worldrpg/packs/daggerfall.art-replacements/`. Never commit anything from
`local/art`.

## Authoring workspace

The workspace is the Daggerfall tab of the Asset Studio Hub,
`http://192.168.1.10:7860/?p=rusty-dagger&tab=plugin:dagger`. The [CMS guide](cms/README.md) covers how Studio runs it,
reviewing and marking records, submitting and retrieving concept art, and adding a page or data route.

## Review media for Patch

Patch reviews media on the Asset Studio Hub (`http://192.168.1.10:7860`, project `rusty-dagger`); the links these print
open on his PC. Splat character gates go there too, through the splat suite.

```bash
studio review create --project rusty-dagger --title TITLE --description "known faults" --dir DIR
studio review show BATCH --json   # his marks and notes
studio feed send --title TITLE FILE...   # a quick look, no marks
```

## Reference exports

```sh
dotnet run --project src/Daggerfall.Source.Tool -- export-items
```

- Also `export-spells`, `export-paper-doll`, `export-effects`, `export-scenery`, `export-people`, `export-surfaces` and
  `export-terrain`. Each writes `local/art/reference/<name>/`: an `index.html` catalogue, a CSV index, JSON manifests and
  native-resolution PNGs with their source record and frame. Missing source art is recorded, not skipped.
- `--output DIR` writes somewhere else. Use a fresh directory for a new export: existing ones are kept experiments.
- `--arena2 DIR` relocates the source (default `local/inputs/arena2`); `export-items --inputs DIR` relocates the
  importer's item tables (default `src/Daggerfall.Import.Tool/inputs`).
- `export-npc` builds the unified NPC chart in `local/art/reference/npc/`. Open `index.html` directly.
  [NpcReferenceIds.txt](../src/Daggerfall.Source.Tool/ReferenceExports/NpcReferenceIds.txt) fixes the three-digit assignments
  and groups alternate art. When merging entries, put their source keys and previous NPC IDs on the surviving line.
  Add an `npc-face-*` key for a faction portrait and append `| Display Name` to override the source caption.
  Keep assigned numbers when editing the list, and leave retired numbers reserved.
  Named NPCs use 001–100 and billboards use 101–380. IDs 400–450 are reserved for portraits. Wandering NPCs keep their
  original three-digit numbers. Enemy class sprite sets use 457–472 and mounted figures 496–500; 473–495 stay free
  because they name those sets' source archives. Authored hire characters use 501–550: a `hire-SPEC-GENDER` primary key
  (`hire-knight-retainer-female`) makes a person with no classic art yet, linked to that party-hire spec, for the
  concept pipeline. The same key on a classic record's line (`464 npc-482 hire-mercenary-male`) links the hire to it.
  Authored town characters use 551–600: a `town-ROLE-GENDER` primary key (`town-witch-finder-female`) makes a person a
  town's board condition brings out, with no classic art yet, for the concept pipeline. Search accepts old references such as `mobile-452`, `npc-flat-23355`, or `182-59`.
  [NpcReferenceBriefs.json](../src/Daggerfall.Source.Tool/ReferenceExports/NpcReferenceBriefs.json) keeps the neutral
  description and costume, color, prop and pose tags by NPC ID. Keep pose separate from the brief. In the chart, combine
  costume filters, use **Compare** to select cards, and choose **Find similar** to rank matches by costume, color and props.
  To record a merge, select at least two cards with **Compare**, choose **Keep NPC**, and click **Mark merge**. Copy the
  downloaded `npc-merge-*.json` files to the repo host if you viewed the chart on another machine. Run
  `python3 scripts/apply-npc-merges.py ~/Downloads` on the repo host, or pass the directory or individual files you copied.
  It updates `NpcReferenceMerges.json`, rebuilds the chart, and removes processed candidates after the rebuild succeeds.
  Refresh the viewer to see the result. A candidate that conflicts with an earlier merge stays in place for review.
  `--characters DIR` or `DAGGER_CHAR_ROOT` relocates the optional links to the generated character stages.
- `export-directional-sprites` writes `local/art/reference/daggerfall-remaining-directional-unmirrored-r01/`, compared
  against `--baseline` (default `local/art/reference/daggerfall-mobile-idle-unmirrored-r01`).
- `tools/ui/export.py` writes the screens and portraits from an import's staging, so run the import first.

## Items and the other 2D areas

- Write the contracts first, then `make_spec.py`, `run_batch.sh`, `review_ledger.py`, in that order.
- Keep a batch on one host: hosts are not bit-identical. 24–50 frames a batch. A new art type gets a reviewed pilot
  batch before its area is queued.
- Use 10 Qwen / 5 retro steps at a 1024 canvas. Never a 768 canvas: it changes the piece.
- Ask Patch before queueing long batches on his 5090.
- Never move finals by hand: `finalize.py` writes them, with the rect sidecar a paper-doll or worn final needs.
- Generate each unique sprite once. Draw the pixels when they contradict the template's name, and flag it.
- An ambiguous subject ends its `uncertainty` with exactly `This is a guess for owner review.`: the ledger keys on
  that sentence.
- Frames 1+ of an animated sprite go through a `frames-*` batch.
- Gore becomes clean gothic bones in the same outline; plain blood smears stay. Check a `scenery_specs.py` caption
  against the classic before accepting its final.
- An edited source goes under `local/art/generated/source-edits/NAME/` in the same layout; run the batch with `SOURCE=` at it.
- Paper doll: `landmarks.py check` on bodies and heads before dressing or promoting. `heads.py`, then `skin.py`,
  then `doll_preview.py`.
- A worn record the classic draws with a mask (a hood, cloak or helmet over hair: the import's paper-doll catalogue
  names its `maskMediaId`) is promoted with its own: give its key a `cut` row in `specs/worn/hair-masks.json` (null if
  the refreshed item hides nothing), run `tools/paper-doll/hairmask.py KEY`, and judge `hairmask.py --sheet OUT.png KEY`
  against today's doll before promoting. The mask is drawn over the item's worn final, so draw it again after redrawing
  the item: promotion refuses a mask drawn for other art, refuses a masking record without one, and keeps the one it has
  on a re-promote; the game refuses a masking record whose entry states none.
- `matte.py` only once an area's finals are accepted. Never despeckle effects that carry embers.
- `promote.py` takes only finals the ledger marks `accepted`. From a task worktree, promote your own finals with
  `--key` (an art key, a record, an item, an effect or a sprite mesh's `ARCHIVE-RECORD`): it replaces those entries
  and keeps the rest. Only the shared checkout holds every final, so a whole-area run anywhere else refuses rather than
  drop what it lacks. The import must have run; effects, scenery and people also read `local/art/reference`, which a
  worktree links from the main checkout.
- Effects, item icons, the clothed bodies, scenery, people, sprite meshes and trees carry their own `placement` (an effect's size in metres,
  pivot, frames, rate and loop; an icon's ground height in metres; a body's waist row; a scenery sprite's or person's size, pivot and
  foot, and a scenery sprite's rate; a sprite mesh's world size in metres; a spell tile's aspect; a tree's height and foot in metres, measured by `trees.py` at its sprite's size, so promote the sprite first; a rebuilt tree keeps its placement, and `trees.py --recompute A-R` measures it again). A new entry takes it from the classic once;
  after that, promotion keeps what the payload holds, so promote with `main` first. A redone effect with other frames
  is refused until its `sequence` fits: set it with `--set ID NAME VALUE` (a JSON value, marked set by hand), or
  take every value from the classic again with `--recompute ID`. Promotion says when new art kept an old placement.
- A window surface (a record the import cuts classic glass for: `texture-A-R-glass.png` in its materials) is promoted with
  its own glass: name the refreshed panes' colours, and a box if the wall shares one, in `tools/surfaces/glass.json`
  (`glass.py --suggest KEY` proposes them), run `tools/surfaces/glass.py KEY`, and judge `glass.py --sheet OUT.png KEY`
  by day, night and winter before promoting. A winter record names its own. The glass is cut from the surface's final
  (a new window's too), so cut it again after redrawing the surface: promotion refuses glass cut from other art or a
  window without glass, and keeps the glass it has with an unchanged surface; the game refuses a refreshed window whose
  entry states none.
- Promotion writes into the art pack's folder and rewrites
  `src/Daggerfall.Import.Tool/inputs/replaced-classic.json`, the classic identities the pack replaces, which a
  player's import leaves out: commit both with
  `git add -A content/worldrpg/packs/daggerfall.art-replacements src/Daggerfall.Import.Tool/inputs/replaced-classic.json`,
  which takes the text (the payload and definitions) and leaves out the images and meshes, which never live in Git;
  publish those with `scripts/data-sync.sh ship art` as the change lands (README, Game data). Never `git add -f`
  them. The list changes only when an entry is added or withdrawn;
  then the importer revision moves, and the change lands as an importer change (README, Game data): `route.py data`
  first, through the seat.

## Flora review

Run `python3 authoring/tools/trees/review.py` to build `local/art/review/flora/index.html`, or append record keys
such as `506-11 507-11` to refresh only those entries. Open the page directly. The pinned Rusty pair draws the
wilderness sprite and three mesh angles at one scale under fixed light. Browse all records grouped by subject,
filter by climate or representation, or open a card to compare its mesh angles. The review takes mesh categories
from their authored forms and sprite-only subjects from `tools/trees/sprite-categories.json`.
For 500-4, 500-31, 502-4, 502-11 and 503-1 the review stages the original DF sprite from the local
`export-scenery` reference under `local/art/reference/scenery/`. Its caption identifies which source was available.
Edit nature rock arrangements and their baked stone, moss and snow in `tools/rocks/fieldstones.py`,
then run `python3 authoring/tools/trees/trees.py --key A-R` and refresh the review.
To try unpublished art, run `python3 authoring/tools/trees/review.py 506-11 --mesh /path/to/fir.prop-mesh.json`.
Optional `--leaves`, `--bark` and `--stone` take texture files. The trial uses the record's placement and
writes its own comparison in `local/art/review/flora/trials/506-11/`.

## Weapon models

- The icon wins over the classic first-person frame.
- Look at `joined.png` and at every turnaround attempt. A changed prompt is a new rev; build each rev into a new
  folder.
- Adopting a model: copy it to `content/worldrpg/packs/daggerfall.art-replacements/first-person/weapons/NAME.glb`, `rusty asset check`, rerun
  `arcs.py`, `authoring/tools/fp-arms/build.sh`, then `authoring/tools/fp-arms/sheet.sh` in a 1920×1080 window run.
- Film a chain with `held.motion.play` and `engine.time.advance`; `sheet.sh` jumps between moments and gives a chain
  nothing to follow.
- Models are in the held-look frame: grip at the origin, length along -Z, the striking edge on +Y.

## Mounts

- `horse.py`, then `rusty asset check`, then `player.ride horse` in the game.
- The reins meet the hands: `REINS_AHEAD` (`horse.py`), `FIST` and `REINS_END` (`cart.py`) change together with
  `authoring/motion/fps/Reins_Idle.motion.json`.

## Animated people

- The splat characters are made with Asset Studio's splat suite. A character's folder is
  `local/art/generated/people/dagger-characters/ID/`; the CMS reads that tree, and it is the Hub's `dagger-characters`
  workspace. New characters are named by their CMS id (`npc-023`); keep the existing ids and numbered stage directories.

  ```bash
  studio splat steps                                    # every step, check and fix
  studio splat status local/art/generated/people/dagger-characters/npc-019
  studio splat run local/art/generated/people/dagger-characters/npc-019 STEP --dry-run   # then without --dry-run
  ```

  GPU steps take `--gpu den-m5` or `--gpu den-nimo` (never the lab 5090), and `ship` takes `--said "Patch's words"`.
- The packers below stay here, with the helpers only they use beside them: `splat_hit_body.py`, `strike_marks.py`,
  `hand_wrist.py` and its recorded `wrists.json` (tests: `python3 -m unittest discover -s authoring/tools/people -p 'test_*.py'`).
- Run `python3 authoring/tools/people/splat-people.py` to publish the ready skinned-splat GLBs and clip fits to the art
  pack's `media/splat-people/` and pack the shared walk and idle clips into `local/data/animations.rpak`. Commit that
  directory and the pack's `payload.json` together, and publish the container in the same turn with
  `scripts/data-sync.sh ship animations.rpak`.
- Run `authoring/tools/people/splat-finals.py` to publish the finished NPC bodies, cards over a mesh or a mesh alone, all of them each time. To
  add one, drop its `npc-NNN/` folder in the finals store (the script's `FINALS`) and run it: where the body goes, whose
  billboards it draws and which clips it plays all follow from its id and its files. It names each final it leaves out and
  why. The drop is the four files the bake makes; it packs them itself, with asset-studio's packer. A mesh body's drop is
  one file, `npc-NNN.glb`, its `idle` and `walk` clips in it, the skeleton and the mesh under a plain root. Never drop them under
  the art pack's `media/`: `ship art` refuses media the payload does not name, and the tool refuses such a folder. It needs
  a `local/data` of the checkout's own; commit the payload, then `scripts/data-sync.sh ship art` and
  `scripts/data-sync.sh ship animations.rpak`.
- The wardrobe builds townspeople as whole meshes from recipes: a MetaHuman body and face, clothes cut and settled on it, and
  paint laid by rules. `authoring/specs/people/wardrobe.json` holds the recipes; edit it on the Hub's **Wardrobe** tab or by
  hand. Bodies are the project's own in the Studio's **Body Library** (`parahuman-bodies.json`): sculpt them there, and
  whoever wears one shows as changed. Give a strong build its size in the arms and shoulders (deltoid, biceps, triceps) and
  keep shoulder span, upper mass and lats low: together those turn the chest into a wedge. A recipe follows the person's
  approved concept art, which it names, not the classic
  sprite. Then build on the tab or here:

  ```bash
  python3 authoring/tools/people/wardrobe/wardrobe.py list          # built, or changed since
  python3 authoring/tools/people/wardrobe/wardrobe.py make 381 454  # or --stale; a few minutes each, three at a time
  ```

  It needs the asset-studio checkout (`ASSET_STUDIO_ROOT`, default `~/dev/asset-studio`) and the clips in
  `/data/assets/splat-characters/wardrobe-clips/`. Each person lands in `local/art/generated/people/wardrobe/ID/` with
  pictures and a `build.log`. To ship one, copy its `ID.glb` over `npc-ID/npc-ID.glb` in the finals store and run
  `splat-finals.py`, above. A fighter new to the game, such as a hire, is first stated in the payload's `splatEnemies` as
  just a name, role and bindings; without that it ships as one who only stands. Never paint a build by hand: the next one starts from the
  recipe. Fix a fault in the shared rules (`dress/` for body and clothes, `finish/light.py` for paint), and keep a
  person's own numbers for what is theirs alone. Run the dressing code only through `dress/run.mjs`, whose header says why.
  A fighter's recipe has a `fight`: `clips` names the `fight-NAME.glb` beside the other clips, whose skeleton, strikes and
  weapon are an earlier finished body's; `weapon` is the size its weapon is drawn at, `arm` takes the
  weapon of another `fight-NAME.glb` instead, `tint` below 1 darkens it, or `hold` stands a staff (the `staff`
  piece) in the right fist, and its bearer's second strike is `staff-strike.glb`, beside the others. The right hand is closed on it in every clip, so the payload's `heldArm` isn't wanted.
  `light.floor` is the share of its paint that shows in the dark: it adds to the scene's light, so keep it to a few hundredths.
  `tall` is how many times the body's own height they stand.
  A helm takes a `crest` (`wings`, `ram`, `bull` or `crescent`, in its own `color` and `size`) and hides the hair, so long hair below one is
  the `mane` piece. A cuirass can stop `short` metres above the belt; `pauldrons` take `spikes`, `stout` times as thick, in a metal of their own if `tips` names one, or sit on the `only` shoulder named, as `bracers` and `straps` may keep to one side; `bracers` take a
  `steel` plate with `spikes` and a `fur` lining, a belt and boot cuffs `fur` too, a staff its own `ball`
  colour, which shines if it has a `glow`, or a `head` of `claws`, `tails` an `edge` colour, `studs`, or `strips` all the way round. A `shield` rides on the left forearm. `tassets` hang plates from the belt. A `cloak` hangs in folds `deep` times as
  deep, and a larger `open` keeps its front edges off a raised arm. Print layers lie in order, later over earlier. If
  the cloth solve refuses a tunic for repeated triangles, its sleeves are too short: lengthen them and trim with
  `cut.sleeveless`.
  The dead have `remains`, laid between the dressing and the paint (`finish/remains.py`): `bones` puts a whole skeleton on the
  figure's joints; `flesh` is what skin they `keep`, drawn in onto the bones, holed, and `worn` most at the places it names
  (without `flesh` there is no skin); `strip` drops clothes the dresser needed, `rags` tears a garment (on the living too, who
  have no `bones`), `bandage` winds linen
  over all of them or only the parts `on` lists. Who fights bare-handed has `claws` in their `fight`, and the clips of any weapon.
  A vampire's `light` has `lips` and `sunk` (the colour round the eyes and in the cheeks), and an `iris` that shines; `fangs`
  is a piece. Its `lift`, below 1, keeps black leather black where the paint would bleach it. Gaunt faces come from
  `features`: `buccal` down, `cheekWidth` and `cheekHeight` up.
  An orc has a `race`, moved on the face before anything is fitted to it, in millimetres: `bite` (the lower jaw pushed out),
  `brow`, `ears` (how far they draw out to a point) and `jaw` (the share it widens by). `tusks`, `crest` (shaved sides, plaited
  rows and hanging braids) and `pelt` (a fur mantle) are pieces; give a `crest` the hair style `bald`. npc-503 and npc-504 are
  the pattern for every other orc, and a helm with `ears` lets theirs out. `light.scar` draws an old cut through the points it
  lists, `light.daub` paint on both sides of the face.
  `build` makes a finished figure `broad` times as wide and its `head` that much larger, skeleton and clips too, for bodies no
  human skeleton has: the game draws orcs at 1.35 to 1.6 times a person's size, where human proportions look lanky.
  Who goes `bare` chested has a tunic only while they are dressed: `straps` (crossed, with a boss) and `bones` (teeth and a skull
  on a cord, another skull at the `belt`) lie on the skin, and `light.torso` paints the muscle. Give them enough round the hips to
  cover the skin that is cut away there. `light.lift_skin`, below 1, keeps green skin from bleaching yellow.
  What no dresser makes of a person is a `beast`, laid after the remains (`finish/beast.py`): `goblin` darkens the limbs and
  reddens the ears, `claws` and `fangs` grow out of the skin, `wings` adds a pair with three joints a side, and `bark` grows the spriggan's shell, thorns, vines and root
  hair over the whole body in place of her clothes. `build` also takes `legs`, `hands` and `feet` as shares of a person's, and
  `race` takes `lobe`, `lean` and `nose`. A `fight` with `fly` has the flyer's clips (`perch`, `take-off`, `land`) and no
  walking speed is measured for it. The view of `beast.glb` leaves these parts out: look at the finished `ID.glb`.
  Fur goes on any figure as a `coat` (`finish/fur.py`, whose opening says what a patch may say): a list of patches, the first over
  the whole body and each later one over those before it, with the hair's `long`, `color`, `tip`, `wide`, `lift`, `dense`, `loose`
  or `bare`, the `way` it lies if not along the limb, and where it grows (`on` joints, `facing`, `between` two joints, `near` one).
  Hair under 15 mm is only painted; longer grows as solid tufts, which are most of such a body's triangles, so keep the whole near
  110,000. Alone, a `coat` leaves the person's head and clothes, and their own skin where it is `bare`, so give the face a bare
  patch, and what is under tight wrappings, or tufts come through. An animal's `head` (`wolf` or `boar`, `finish/muzzle.py`) takes
  the place of both, and a `tail` goes with either. `limbs` makes an arm's or a leg's bones longer and thicker. A `fight` with
  `prowl` has the four clips of one that goes hunched, and `stoop` bends it over further.
  `bare` in place of a `coat` leaves a figure with nothing on, its skin one plain colour and whole from the waist to the knees, and
  `flames` grows tongues on it by the same patches as fur, as `shards` does spikes of crystal (a long one in the fist is the
  `blade`). That skin may be a `patchwork` of several sewn together, in `scales`, or cut into flat `facets`, and the plates, straps,
  belt and `tails` of the recipe's `pieces` are worn over it. A `mask` (`skull` or `beak`, `finish/mask.py`, or `demon`, `tyrant` (a demon with its
  mouth shut) or `croc`, which have teeth and eyes, `finish/fiend.py`) takes the place of anyone's head. `horns` go on any head, one that keeps its own too, and
  `locks` hang from a shaved one over whatever is worn. Old carved `stone` is another such skin, cracked and with `lichen` in it. An `arm` is a weapon that no clip's body has (`brand`, `star`, `club`, `spear` or `flail`,
  whose chain is swung by every clip as it is made; `finish/arms.py`): leave `weapon` out of the `fight`, whose clips still close the hand on it.
  `strikes` in the `fight` names another file and clip for one of its own, as the spear's thrust is. `pelts` grow fur on clothes, by
  the patches of a `coat` for each garment named.
  A `steed` is a horse from the waist down (`finish/steed.py`), made from the Studio's own riding horse with its gaits: `high`,
  `ahead` and `back` place the two, `coat` is its fur, its joints being `steed_` and the horse's name for each. Give who has one a `belt`, which covers
  where their skin ends, and only the `head` and `hands` of a `build`. Their own clips play on its back. `light.as` lights a part as another stuff:
  a stone `Character` as `cloth`, `garment.bone.horse` as `skin`. A skin that moves is the recipe's `living` (`finish/living.py`): its
  `kind`, the eight `values` the shader reads (`media/splat-enemies/living.wgsl` in the art pack, whose comments say what each is),
  the `pace` it flares, settles and goes out at, in seconds, and `heat`, patches that say how much of it shows where.
  `parts` sets it for whole parts by name instead, and one at 0 is worn over the skin: armour and cloth are then drawn as on anyone. Such a body's
  vertex colours are where its points are at rest, so no livery tints it. The GLB carries the kind, values and pace, so copying it
  ships them, and a townsperson may wear one as a fighter does. The dungeon's bloom is far
  stronger than a plain viewer's: judge the colours in the game.
  The bones are BodyParts3D's, share-alike: a body made with them is named in `THIRD_PARTY_NOTICES.md`.
- The beasts that are no kind of person are plain painted meshes too, from `authoring/specs/people/critters.json`: an approved
  sculpt of ours, bound afresh, painted by the Studio's painter over clay views, with fur that wears the paint under it, and
  clips from the Studio's paracritter. Build with the wardrobe's own Python, a few minutes each and a few seconds again once painted:

  ```bash
  local/build/wardrobe/venv/bin/python authoring/tools/people/critters/critter.py make creature-004
  ```

  It lands in `local/art/generated/people/critters/ID/` and ships as the wardrobe's do. `coat` is the wardrobe's fur, in metres of a figure
  2.4 m long; what is shorter than 15 mm is only painted. `moves.clips` names the game's clip and then the species' own, or `species:clip` for
  another's: a species has one way to strike, and its `attack`, `bite` and `rear` are the same clip. One without `moves` (bat, spider) keeps its
  own joints and today's clips, as large as `size` says. Before shipping, look at it from the side for a step at the hips, and at the end of its fall.
- `authoring/tools/people/splat-variants.py` makes colour variants of a splat walker (the townspeople are wardrobe meshes now
  and take none; `splat-heraldry.py` uses its labels and recolouring): `label ID`
  finds each garment named in `authoring/specs/people/garment-variants.json` (SAM3 on the lab ComfyUI), `make ID`
  writes the variants and a sheet for Patch's review, and `publish` ships the ones marked `kept`. Run `publish` again
  after `splat-people.py` or `splat-hybrids.py` replaces a body; a label made on other Gaussians is refused, while a
  rebinding that rewrites only skin weights keeps it.
- `authoring/tools/people/splat-heraldry.py` dresses a plain-tabard knight in each house's arms
  (`authoring/specs/people/heraldry.json`): `fit ID` reposes the asset-studio parahuman's tabard onto the shipped body,
  `label ID NPZ` takes the tabard label made on that body (asset-pipeline `garment_recolour.py vote`), and `publish` ships
  each house as one of the knight's variants. Rerun all three after a body is replaced. A character takes its variants from
  this tool or from `splat-variants.py`, never both.
- Animation clips never go in Git, PINOC library or generated alike: their sources stay on the NAS
  (`/data/assets/splat-characters/pinoc-clips/`) and they ship packed in `animations.rpak` (README, Game data).
- A new walk or idle joins the script's `PACKS` only after the splat suite has looped it (`loop_clip.py`), cleaned it
  (`clean_clip_noise.py`) and fitted it into every ready character's `ID-clip-fit.json`; PINOC's generated motions
  neither loop nor keep the bone lengths still.
- Fix a part that goes wrong by changing what is generated or how it is rigged, never by repainting the part.
- Don't run the Krea retro pass again on a rig source: the face and held objects drift.
- Record each figure's rig source in `specs/people/rig/<figure>.json`: input, models, sampler, seeds, the full prompt.
- Don't pass a garment's `--guide` outline as its compositing mask.
- Check rig-c's proposed draw order: it can put the face over the eyes and leave the nose out.
- Body clips leave the eye, iris and brow bones and `head` unkeyed; the attention layer owns them.
- Judge a render of the built rig, not `out/recomposite_rig.png` or `out/idle.gif`. Stop on any FAIL in `rig.log`:
  `rp rig` can refuse and still exit 0.
- Fix a fault once in the shared route, never in one figure's folder.
