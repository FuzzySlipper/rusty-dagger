# First-person arms and their animation lab

Builds `local/data/first-person.rpak`, the 3D arms, weapons and mounts the held viewmodel draws (`viewmodel.style` `held`
or `heldRetro`), and is where its animations are made. The design is on the wiki page
`wiki/rusty-dagger/first-person-held-art`.

The arms are our own. Asset Studio's `studio motion arms` makes them from `authoring/specs/fp-arms/arms.json`, as it does for every
Rusty Worlds game: its `docs/motion/first-person-standard.md` describes the file, and a new skin is another set in it. The
claw arms are grown on the same skeleton by `claws.py`. The clips are our own too, each baked from its keys in
`authoring/motion/fps/`. Arms and clips are on Asset Studio's locked first-person rig, `fp-view-68`, whose root is the eye.

## Building

```sh
authoring/tools/fp-arms/build.sh          # a few minutes
authoring/tools/fp-arms/check.py
authoring/tools/fp-arms/grips.py check    # how deep each weapon sits in the hands
```

- Needs Blender 5, the `rusty` CLI, and `asset-studio` and `rusty-parahuman` beside this checkout (or `ASSET_STUDIO`,
  `RUSTY_PARAHUMAN`). Blender only grows the claws; its output is in `local/build/fp-arms/claws.log`.
  Compile `asset-studio` (`go build -o bin/studio ./cmd/studio && pnpm build:packages`) after pulling it: its commands run
  what was last compiled, and with an old grip solver the build stops at a hand that "closes" along the handle.
- The definition names the clips, and each is a spec of that name. Built arms and the container stay in `local/`: art never lives
  in Git.
- `authoring/motion/fps/ready.json` is where a clip starts from, and keeps of it whatever its keys leave alone: shoulders, legs,
  where a hand with nothing to do rests, how a fist closes, and how a two-hander's other hand sits on the handle.
- A beast's arms have only the clips a beast plays: the claws', and the reins' if it rides. It can hold nothing else.
- If `check.py` says the eye is off, set the definition's `arms.shoulder` to what it prints.
- **Each weapon gets its own hands.** `grips.py fit`, part of the build, closes the hands on every weapon by its real shape and
  bakes the family's clips again for it, named `CLIP@ITEM`. The weapon keeps the path the shared clip gives it; only the
  hands change. The container's `first-person/grips.json` says what each fit was made from: change an item's `grip` or
  `hold` and the game plays the shared clip with the new numbers until the next build fits it again, so tuning still shows.
  Under a guard that is a whole disc, the hand moves down the handle until its thumb clears the rim.
- A two-hander's cast takes the left hand off the handle and back. It opens out of its fitted hold over the first 6 cm.
- `grips.py check` measures every distinct way the hands hold each weapon and draws a sheet of each in
  `local/build/fp-arms/lab/fitted/`. It leaves out the moments a hand is off the handle.
- The hands in `Reins_Idle` move with `REINS_AHEAD` in `authoring/tools/mounts/horse.py` and `FIST` and `REINS_END` in `cart.py`.
- The container and the definition change together: `scripts/data-sync.sh ship first-person.rpak` when you push.

## Making an animation

Read asset-studio's `docs/motion/fps-authoring.md` first: it says what makes a first-person view work. In short, the
weapon is the subject and larger than life; show a clear wind-up, cut in a frame or two, then hold the finish in view;
nothing has to touch the crosshair; and keep arms cropped.

Dagger leans toward weight, with Kingdom Come: Deliverance 2 as the reference for feel, not for its rules:

- An unhurried wind-up, a cut of about a tenth of a second, a finish that drifts on before the return. The slowness goes
  in the wind-up and the return, never in the cut.
- Hands go where they went historically: up against a sword's guard, part-way up an axe's or hammer's haft with the
  butt showing below, and on a staff one at the butt and the other a quarter of the way up.
- A dagger is held point up. Point down is as old, but then the fist hides the blade.
- A hand with nothing to do stays out of view, and comes up only for a reason: a spell, or to reach ahead of a stab.
- A guard puts the weapon's flat, or the shield's face, across the view and stays there. Raising it is quick, for it counts
  from the moment it is asked for.
- A parry, a perfect guard's own motion, starts at once: the cut across comes first, from the raised guard, then the finish
  is held and the weapon goes back to its guard.
- A kick goes out straight, toes up, and stays out after it lands. A spell gathers in an upturned palm, then throws it open.
- Each strike of a chain lies along its own line across the screen as it hits: a cut finishes to its side, a downright blow
  slopes to the ground with the hands above the point, and a thrust runs to the middle of the view. Straight ahead is
  where a long weapon looks shortest, so a downright blow that ends there reads as a pole held up. A thrust is drawn
  back low until the hand nearly leaves the view, on about the line it goes out on: turn it and it reads as a swing.
- A big weapon may leave the view. Hidden hands at rest are fine, and so is a held power blow that shows only the arm.

1. `check.py --strikes` lists what each strike lacks: a wind-up nobody sees, a slow cut, a finish out of view, and which
   light strikes of a family look alike as they hit.
2. `lab.py setup`, then `lab.py preview 120 fastA` for the game's view of a strike at its beats. Asset Studio's **FPS
   Lab** tab shows the same arms, weapons and clips to scrub (`studio serve` in this repository), and edits weapon keys.
3. Copy the nearest spec in `authoring/motion/fps/`, or start one, with `name` (the clip the definition plays) and `heldItem`
   (the item it is made with). A weapon key's
   `forearm`, the way the arm runs from hand to elbow (`offForearm` for a two-hander's other arm), decides how much
   sleeve shows. The Engine turns a hand bent past `rig.wrist` back, weapon and all, so the forearm gives way until the
   wrist is in range, and the bake prints by how much. Beside the weapon a spec can key:
   - `offHand` or `mainHand`, a hand that holds nothing: `at` (the wrist, metres right, up and ahead of the eye), `fingers`,
     `palm` and `forearm` (directions), and `curl` (0 open, 1 a fist, or one each from thumb to little finger);
   - `shield`: an `item`, and keys saying where it is `at`, which way its `face` and `top` look; the hand follows it;
   - `bow`: the same by its grip. Moving it never changes `bow.seat`;
   - `leg`: `hip`, `foot`, and the `ankle`'s bend.

   A key's `pos` is the item's origin, by the guard on a blade. A staff's origin is its middle, so its layers say
   `"posAt": "hand"`: `pos` is then the main hand, and the staff swings about it.

   A key of `{"t": 0, "idle": true}` is whatever the family's idle is, so a clip still meets an idle that changes. Where the
   idle's spec keys a free hand or a bow is where the family's clips leave it unless they key it. A spec
   that holds nothing names its `family` instead of a `heldItem`. `{"from": CLIP}` in place of keys takes another spec's, with other
   fingers if it says `curl`, and `"mirrorOf": CLIP` makes the whole clip another's the other way round. The studio's own preview knows only the weapon part.
   `"solvedOn": "mpfb-57-fps"` solves a spec on the studio's older body and carries the result onto the arms. The specs made
   before the rig changed say so, which keeps them as they were. Leave it out of a new one.
   **The FPS Lab tab** edits the weapon keys of any clip with a spec, on these arms: pick the clip, then drag the weapon in the
   game's view or use the sliders under **Weapon Keys**. The shield, the bow, the leg and a free hand are keyed in the file only. **Save**
   writes the spec, a draft in `local/authoring/fp-lab` before the tracked one, and bakes it into the lab's arms. It does not
   reach the game before `build.sh`. A key that still matches the idle keeps its `idle`, and saving an idle bakes its whole family.
   Between keys the picture can differ from the bake until you save.
4. `lab.py try` bakes the specs straight into the lab's arms in seconds, to preview and scrub. `preview 120 hold
   --shield 110` shows a guard (`raise`, `hold`, `lower`, and a weapon's `parry`) behind a shield. The lab, like the FPS
   Lab tab, shows the shared clips, before each weapon's own hands are fitted.
5. `build.sh` bakes every spec from both folders, and prints which. Set the strike's marks
   in the definition to match, then `check.py`.
   Then read the wrists: `studio motion wrist-check local/build/fp-arms/staging/first-person/arms-male-leather.glb --fov 65`.
   Judge the `CLIP@ITEM` lines, each weapon's own copy with the hands fitted to its handle, since those are what the game
   plays: the fit lays a handle squarer across the palm than the shared clip has it. A wrist may pass through a strained
   bend but not stay in one. Ease it with `forearm` first, then by rolling the edge; an elbow raised to ease a wrist
   fills the view with sleeve, so let a hit or a thrust keep a low elbow and a moment's strain.
6. Capture it in the game (below), show the frames to someone who hasn't been told what changed, and post before and
   after to the Hub feed.

## Tuning in the game

Run `rusty dev --output window --live-debug` at 1920×1080 or more, with `held` or `heldRetro`.

- The developer tools' **Workbench** tab and the `held.motion*` commands show a look with a chosen attack and tune
  its marks and fade, the idle loop, grips and holds, the shoulder and the palm. A look is a classic visual
  (`weapon.dagger.steel`) or `item.N` for template N. **Save** writes into the held definition: commit it.
- `held.arms SET` shows another set of arms, `held.clip` reads what they play now, and `held.shield` moves a shield's
  seat or carry and answers what to save.
- `authoring/tools/fp-arms/sheet.sh ORIGIN LOOK OUT_DIR [STEP] [ATTACK...]` writes a contact sheet per attack from a running
  host, its hit outlined: the quickest way to place marks. It jumps between moments, so film a flail's chain with
  `held.motion.play` and `engine.time.advance` instead.
- Without the container, or under `classic`, each command answers why and how to fix it.
