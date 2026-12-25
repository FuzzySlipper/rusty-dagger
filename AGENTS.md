# Rusty Dagger / WorldRpg agent guidance

Rusty Dagger is the reference repository and proving product for **WorldRpg**:
an opinionated construction kit and reference host for world-centric, real-time,
first-person systemic RPGs. The world is the center of gravity; story, quests,
progression, combat and characters inhabit it rather than forming a linear spine.

> **Engine guarantees. Kit shapes. Ruleset decides. Bundle assembles. Host launches.**

Daggerfall is the compiled ruleset, compatibility corpus, content source and
game-bundle family.

## Sources of truth

Den (project `rusty-dagger`) owns tasks, their status, dependencies and
evidence. This file and the repository docs describe how the product is built,
not where work stands; don't record progress, completion or "current" task
state here. Before substantial work, read the owning Den task. Patch's request
and that task override older wording elsewhere. If Den is unreachable, say so
and don't invent task records or infer completion from source or Git.

- **Rules beside the code.** Before working in `src/ui` or
  `src/WorldRpg.Rulesets.Daggerfall`, read the `AGENTS.md` in that folder. The
  art pipeline's steps are in `authoring/README.md`, agent playtesting in
  `docs/playtesting.md`, review lanes and packets in `docs/agent-review/`.
- **Design and reference** live in den-wiki under `wiki/rusty-dagger`, read with
  the den-wiki tools. Pages: `architecture`, `actors-and-mechanics`,
  `combat` and `combat-rules`, `game-ui`, `exterior-terrain`,
  `sky-light-weather`, `skills`, `survival`, `coverage-scope-and-decisions`
  (the `DEC-nn` register that code cites), `feature-ledger`,
  `magic-effects-inventory`, `quests`, `content-sources` (the `CNT-nnn`
  families), `import-and-data-container`, `refreshed-art`, `art-conversion`,
  `parts-rig-people` and `first-person-held-art`.
- **Open questions and discussion** are on the crew board `rusty-dagger`.
- Engine boundary brief (C# organization or Engine-boundary work):
  `[doc: rusty-engine/downstream-csharp-agent-brief]`
- The paired Engine checkout is `rusty-engine`, beside this one.

## Projects and ownership

| Owner | Responsibility |
| --- | --- |
| `WorldRpg.Kit` | Reusable world-RPG mechanisms: typed IDs, ruleset/session contracts, bundle/content-pack/tuning resolution, controls, actor lifetime, spatial session stepping, progression, bounded facts, structured UI values, inventory/equipment, targeting, attack execution, effects, AI coordination and typed notifications. What holds items and moves them is Rusty Worlds' `Container` and `ContainerEdit`, used through the ruleset's `DaggerfallContainers`. How anyone finds a way, keeps clear of others, chases and takes turns to strike is Rusty Worlds' `Wayfinder`, `Pursuit` and `MeleeCircle`, used through `ActorSteps` and `PursuitCoordinator`; how flyers, swimmers and thrown bodies move is the Kit's own `ActorMotor`. Not a universal RPG framework. It names nothing of the ruleset: the one-way project reference makes that a compile error. |
| `WorldRpg.Rulesets.Daggerfall` | Daggerfall identities, formulas, attack and reward policy, content interpretation, presentation meaning, save behavior and session composition. Each file sits in the folder of the domain it serves, in the order its `AGENTS.md` gives; `DomainOrderLawTests` fails on a type that names a later folder. |
| `WorldRpg.Host` | Product lifecycle, the one product type and bundle declaration, built-in ruleset/default selection, the entry screen's bundle choice, and session construction. It may select Daggerfall; it never interprets Daggerfall rules or source files. |
| `Daggerfall.Import` | Offline Arena2 knowledge: source formats and conversion quirks. Runtime code consumes normalized packs, not source-shaped data. |
| `Daggerfall.Import.Tool` | The `import` command, its steps and `pack`. Every file is an importer revision input, so a command that does not feed the data containers belongs in `Daggerfall.Source.Tool` (reference exports, remodel meshes). |
| Content packs | Authored actors, items, worlds, placements, encounters, quests, assets and scenario state that a ruleset interprets. |
| TypeScript UI | Thin DOM presentation of Engine-delivered projections and semantic actions. It owns no gameplay state and no world rendering. |

The `Rusty.Engine` SDK generates the ABI, lifecycle adaptation and both
CoreCLR and NativeAOT compositions beneath ignored `obj/`. Never edit or commit
generated `obj/` sources.

Rulesets are **compiled** into the product; content packs, typed tuning
profiles and game bundles are **loaded**. Code-bearing rule changes need a
rebuild; valid content or tuning changes don't. No runtime assembly loading,
reflection discovery, ambient `Resolve<T>()`, generic command buses, gameplay
DSL or plug-in ABI. Explicitly composed, named Kit services and typed RuleEvents
are the way to make contributions discoverable.

## Kit, Daggerfall and tuning

A mechanism has its own tests and never references the session. The Kit's
mechanisms meet that, and their tests run without the Daggerfall data; a new
mechanism may equally sit in the ruleset beside the domain that uses it, and
any of them may use Daggerfall's names. The Kit stays its own project so the
compiler keeps it from naming the ruleset.

Give each value one home: adjustable rule values are typed, validated tuning
handles; actor, item, encounter and world values are content; algorithmic
invariants stay beside their algorithm; source quirks stay in the importer;
product defaults stay in the Host. Keep compact structural constants local.

## Gameplay composition

Compose Engine `Actor` in Kit/Daggerfall facades with named properties (`Stats`,
`Inventory`, `Equipment`, `Targeting`) over the attached components.
`DaggerfallActorFactory` assembles actors and `DaggerfallState.Kit` provides the
session services. Factories create components; wrapping an entity never does.
`DaggerfallSession` holds composition, the update list and its marked lists, the
save boundary and loading; a rule is an owner in its domain's folder, as the
ruleset's `AGENTS.md` describes.
Keep runtime EntityId, kind/origin TypeId and durable product identity distinct.

Use direct methods for simple reads and actions, typed RuleEvents where
participants contribute, and typed notifications for completed changes.
Gameplay mutates through canonical Kit owners; it doesn't need proposals,
snapshots, receipts or rollback.

Saves use Engine `ProductStateStore` with `JsonProductStateCodec` and
source-generated `JsonTypeInfo`. Capture meaningful state at explicit save
boundaries, rebuild shared mechanics references, and restore authored stat
inputs before tracks. Never serialize native handles or derive identity from
runtime entity IDs. Only the current schema exists: breaking development saves
is fine, so add no schema versions, migrations or compatibility readers. Report
malformed data or missing definitions; don't silently drop state.

## Engine boundary

> The product decides. The Engine guarantees.

The product owns gameplay logic, authoritative state, catalogs, content
meaning, policy and ordering within each Engine-admitted update. The Engine owns
host lifecycle, input, rendering and resources, spatial mechanisms, and its
published services (Look, Spatial, Appearance, Random, UI, Content, Persistence,
Animation, Audio, CameraView, mechanics `Stat`/`Track`/`StatsComponent`,
inventory, equipment and effects facades). Check the packaged contract when you
use one.

- One Engine-admitted update. The `Rusty.Engine.Application` phases are
  optional. No second loop, clock, timer, scheduler, ECS or renderer; product
  game time advances inside admitted updates. Pure computation may run on the
  thread pool from inputs nothing changes, with no Engine calls, its results
  taken back on the update (the Engine's call-affinity contract).
- Safe C# only: no `unsafe`, pointers, `Native*`, `GCHandle`, raw statuses,
  handwritten native declarations or downstream Rust.
- If a needed behavior isn't in the safe API, confirm no wrapper exposes it,
  then implement it upstream if that's authorized, or file one narrow
  `rusty-engine` request and report the block. Don't rebuild Engine machinery
  downstream or fake a substitute path.
- Use the packaged SDK and runtime pack. `rusty dev` is ordinary development;
  NativeAOT is an explicit fidelity/release target; `--engine-source` is an
  explicit contributor override only.
- Move the Engine pin only with `rusty update`, in a worktree, and commit it
  with the code that needs it in the same turn. An uncommitted pin in the shared
  checkout blocks everyone's next pull.
- Rusty Worlds runs ahead, on newer Engine pairs too. Dagger stays on its pair
  and catches up at points its lead chooses, such as before a big switch. In
  between it may take a newer Rusty Worlds release made for the pair it is on. A
  mend needed while behind comes as a small release for that pair.

## Game files and assets

Never commit the Arena2 directory or raw assets extracted directly from it.
Art binaries (splats, meshes, animations, textures, sprites) ship with the game
but never live in Git: they're kept in the den NAS store and reach checkouts
through `scripts/data-sync.sh` (README, Game data). Commit the text that names
them and publish the files with `scripts/data-sync.sh ship art`.

## Donors

The original game and `/home/research/daggerfall-unity` are references for
behavior and content, not for code style or architecture. Consult donor
behavior when implementing Daggerfall compatibility; independently specified
WorldRpg features don't need it. Adapt UI concepts to thin DOM presentation and
semantic actions. Don't port Unity widgets, MonoBehaviours, singletons,
Resources loading, Unity serialization or DFU GameManager topology. No MIDI
playback.

## Working

- **Tasks are complete behavior.** Include the real callers, state changes,
  content and save/UI interoperability. A demo, proof slice, hardcoded example
  or partial adapter isn't a finished task. When rescoping, move the deferred
  requirement to a concrete receiving task and point to it.
- **Reuse first.** Before creating a mechanism, check the Engine surface and
  existing owners.
- **Checks.** A task lands on focused checks run locally: its build, the test
  classes covering the change and the Architecture tests. Whole suites and the
  full verify go to the build workers, sent and not waited for
  (`scripts/route.py ruleset|import-suite|verify --notify ADDRESS --task N`;
  README, Verify), never to den-agents while a worker can take them; `worlds`
  gets a full run by hand at milestones, and what a run finds becomes a fix or a
  follow-up task.
  Imports run on a worker through `scripts/route.py data` (README, Game data).
  Window runs, UI tests and screenshots use at least 1920x1080, which is the
  minimum supported window.
- **Tests** record intended behavior, not authority. When a change supersedes
  an expectation, update or remove the test in the same change.
- **Failures.** A hard failure must name the loss it prevents: data loss, an
  ownership violation or a silently wrong artifact. Otherwise warn and report
  the observed value.
- **Docs.** Markdown in this repository is only what someone would get wrong at
  the keyboard without it: setup, build, run, verify and release steps,
  ownership boundaries, invariants and layout rules. Put it beside the code it
  binds and keep it short. Everything else has another home: settled design and
  reference go to a `wiki/rusty-dagger` page, edited in place; anything still
  being worked out goes to the crew board; status, evidence and dated reports
  go to Den; a gap left in a feature goes in the wiki `feature-ledger` page's
  Gap column. Don't add a design, inventory, findings or history document here.
  No commit hashes or pinned versions in prose.
- **Code** should be clear and small: match surrounding style, name things for
  what they mean, and leave no dead branches, parallel paths or speculative
  abstraction.
- **Git.** `main` is frozen at the tag `before-worlds` until Patch lifts the
  freeze. Commit and push each turn's or task's work to the branch `worlds`,
  never to `main`. Finished splat characters wait, and land on `main` when the
  freeze lifts. This is a solo repository. Keep commits scoped and leave
  unrelated dirty files alone.
