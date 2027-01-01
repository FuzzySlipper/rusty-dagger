#!/usr/bin/env bash
# Builds the held viewmodel's container, local/data/first-person.rpak (authoring/tools/fp-arms/README.md): parahuman arms
# (arms.py, authoring/specs/fp-arms/arms.json) playing every clip the held definition names
# (content/worldrpg/packs/daggerfall.art-replacements/first-person/daggerfall.held.json). build.py bakes the clips from the old game's art
# in local/inputs/fp-melee (copy-sources.sh) and `studio motion retarget --first-person` carries them onto the first-person
# rig (fp-view-68); clips authored in the lab (lab.py) take the place of the bought ones they are named after; and every weapon
# gets its own of the clips it plays, with the hands closed on its handle (grips.py). Prints what the
# definition is fitted with (local/build/fp-arms/measure.json). Needs Blender 5, the rusty CLI, and asset-studio and
# rusty-parahuman beside this checkout (or ASSET_STUDIO, RUSTY_PARAHUMAN). The container holds Asset Store clips: never commit it.
#
#   authoring/tools/fp-arms/build.sh [--output FILE]     # default local/data/first-person.rpak
set -euo pipefail
root=$(cd "$(dirname "$0")/../../.." && pwd)
cd "$root"
output=local/data/first-person.rpak
[[ ${1:-} == --output ]] && output=$2
tools=authoring/tools/fp-arms
sources=local/inputs/fp-melee
art=content/worldrpg/packs/daggerfall.art-replacements/first-person
work=local/build/fp-arms
stage=$work/staging
studio=${ASSET_STUDIO:-$root/../asset-studio}/bin/studio
[[ -d $sources/MedievalFPArms ]] || { echo "$sources is missing: run $tools/copy-sources.sh first" >&2; exit 1; }
[[ -x $studio ]] || { echo "$studio is missing: build asset-studio (go build -o bin/studio ./cmd/studio), or set ASSET_STUDIO" >&2; exit 1; }
# Blender's own threads fight over a bake this small.
blend() { blender -t 4 -b --factory-startup --python-exit-code 1 --python $tools/build.py -- "$@" > "$work/$1.log" 2>&1 || { tail -30 "$work/$1.log" >&2; return 1; }; }
rm -rf "$stage" "$work/body"
mkdir -p "$stage/first-person" "$work/claws"

mkdir -p $work/old-body
python3 $tools/arms.py skeleton $work/skeleton.glb & now=$!
python3 $tools/arms.py old-skeleton $work/old-body/skeleton.glb & before=$!
wait $now; wait $before
blend claws $work/skeleton.json $work/claws & claws=$!
blend clips $sources $art/daggerfall.held.json $work & clips=$!
wait $claws; wait $clips
"$studio" motion retarget $work/clips.glb --all-clips --first-person --rig fp-view-68 --reference-rig $work/skeleton.glb \
  --fps 60 --out $work/arms-clips.glb --json > $work/convert.json & now=$!
# The same on the body some of the lab's clips were solved on (lab.py, OLD_BODY).
eye=$(python3 -c "import json; print(','.join(map(str, json.load(open('authoring/motion/fps-context.json'))['camera']['eyeAnchorM'])))")
"$studio" motion retarget $work/clips.glb --all-clips --first-person --rig mpfb-57-fps --reference-rig $work/old-body/skeleton.glb \
  --target-eye "$eye" --fps 60 --out $work/old-body/clips.glb --json > $work/old-body/convert.json & before=$!
wait $now; wait $before
python3 $tools/lab.py merge $work/arms-clips.glb
# After the merge: the shoulder is measured on the rig's clip, which may be one of the lab's.
python3 $tools/arms.py fit $work/measure.json $work/convert.json $work/arms-clips.glb
python3 $tools/arms.py body $work/skeleton.glb $work/body
python3 $tools/grips.py fit $work/arms-clips.glb $work/body/arms-*.glb "$stage/first-person/grips.json"
python3 $tools/arms.py build $work/skeleton.glb $work/arms-clips.glb "$stage/first-person" & sets=$!
python3 $tools/arms.py claws $work/skeleton.glb $work/arms-clips.glb "$stage/first-person" $work/claws & beasts=$!
wait $sets; wait $beasts
# The lab shows the arms just made.
python3 $tools/lab.py setup

python3 - "$stage/first-person" <<'PY'
import hashlib, json, pathlib, sys
out = pathlib.Path(sys.argv[1])
json.dump({
    "asset": "first-person arms: parahumans cut to arms and legs, and claw arms grown on their skeleton, with the FPP melee clips the held definition plays",
    "source": "meshes and paint are the project's own (rusty-parahuman, authoring/specs/fp-arms/arms.json). The clips are retargeted from the old Rift Riders game's Assets/MoreArt/FpMelee: the FPP melee clips and Ironbelly Studios' AAA First Person Arm Pack, Unity Asset Store purchases that ship inside the game and are never redistributed",
    "command": "authoring/tools/fp-arms/build.sh",
    "sha256": {str(p.relative_to(out.parent)): hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(out.rglob("*.glb"))},
}, open(out / "provenance.json", "w"), indent=1)
PY
# The weapon models are the game's own art (authoring/tools/weapons), shipped beside the definition; the
# provenance above covers only the arms.
cp -r $art/weapons $art/effects $art/mounts "$stage/first-person/"
find "$stage" -name '*.glb' -print0 | xargs -0 -P 8 -I{} sh -c 'rusty asset check "$1" >/dev/null || { echo "rusty refuses $1" >&2; exit 255; }' sh {}
rusty pack-content "$stage" --output "$output"
echo "BUILT $output (fitting measured in $work/measure.json)"
