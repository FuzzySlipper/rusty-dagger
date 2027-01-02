#!/usr/bin/env bash
# Builds the held viewmodel's container, local/data/first-person.rpak (authoring/tools/fp-arms/README.md): parahuman arms
# (`studio motion arms`, authoring/specs/fp-arms/arms.json) and claw arms grown on their skeleton (claws.py), playing every clip
# the held definition names (content/worldrpg/packs/daggerfall.art-replacements/first-person/daggerfall.held.json). lab.py bakes
# the clips from their keys in authoring/motion/fps, and every weapon gets its own of the clips it plays, with the hands closed on
# its handle (grips.py). Needs Blender 5, the rusty CLI, and asset-studio and rusty-parahuman beside this checkout (or
# ASSET_STUDIO, RUSTY_PARAHUMAN).
#
#   authoring/tools/fp-arms/build.sh [--output FILE]     # default local/data/first-person.rpak
set -euo pipefail
root=$(cd "$(dirname "$0")/../../.." && pwd)
cd "$root"
output=local/data/first-person.rpak
[[ ${1:-} == --output ]] && output=$2
tools=authoring/tools/fp-arms
art=content/worldrpg/packs/daggerfall.art-replacements/first-person
work=local/build/fp-arms
stage=$work/staging
studio=${ASSET_STUDIO:-$root/../asset-studio}/bin/studio
[[ -x $studio ]] || { echo "$studio is missing: build asset-studio (go build -o bin/studio ./cmd/studio), or set ASSET_STUDIO" >&2; exit 1; }
rm -rf "$stage" "$work/body" "$work/parts"
mkdir -p "$stage/first-person" "$work/claws"

mkdir -p $work/old-body
python3 $tools/arms.py parts $work/parts $work/skeleton.glb & now=$!
python3 $tools/arms.py old-skeleton $work/old-body/skeleton.glb & before=$!
wait $now; wait $before
blender -t 4 -b --factory-startup --python-exit-code 1 --python $tools/claws.py -- $work/skeleton.json $work/claws > $work/claws.log 2>&1 \
  || { tail -30 $work/claws.log >&2; exit 1; } & claws=$!
python3 $tools/lab.py ready $work/arms-clips.glb
# The same poses on the body some of the lab's clips were solved on (lab.py, OLD_BODY).
eye=$(PYTHONPATH=$tools python3 -c "from arms import OLD_EYE; print(','.join(map(str, OLD_EYE)))")
"$studio" motion retarget $work/arms-clips.glb --all-clips --first-person --rig mpfb-57-fps --reference-rig $work/old-body/skeleton.glb \
  --source-forward +Z --source-eye 0,0,0 --target-eye "$eye" --fps 60 --out $work/old-body/clips.glb --json > $work/old-body/convert.json
python3 $tools/lab.py merge $work/arms-clips.glb
python3 $tools/arms.py body $work/parts $work/body
python3 $tools/grips.py fit $work/arms-clips.glb $work/body/arms-*.glb "$stage/first-person/grips.json"
python3 $tools/arms.py build $work/parts $work/arms-clips.glb "$stage/first-person" & sets=$!
wait $claws
python3 $tools/arms.py claws $work/skeleton.glb $work/arms-clips.glb "$stage/first-person" $work/claws & beasts=$!
wait $sets; wait $beasts
# The lab shows the arms just made.
python3 $tools/lab.py setup

python3 - "$stage/first-person" <<'PY'
import hashlib, json, pathlib, sys
out = pathlib.Path(sys.argv[1])
json.dump({
    "asset": "first-person arms: parahumans cut to arms and legs, and claw arms grown on their skeleton, with every clip the held definition plays",
    "source": "the project's own: meshes and paint from rusty-parahuman and authoring/specs/fp-arms/arms.json, clips from the keys in authoring/motion/fps",
    "command": "authoring/tools/fp-arms/build.sh",
    "sha256": {str(p.relative_to(out.parent)): hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(out.rglob("*.glb"))},
}, open(out / "provenance.json", "w"), indent=1)
PY
# The weapon models are the game's own art (authoring/tools/weapons), shipped beside the definition; the
# provenance above covers only the arms.
cp -r $art/weapons $art/effects $art/mounts "$stage/first-person/"
find "$stage" -name '*.glb' -print0 | xargs -0 -P 8 -I{} sh -c 'rusty asset check "$1" >/dev/null || { echo "rusty refuses $1" >&2; exit 255; }' sh {}
rusty pack-content "$stage" --output "$output"
echo "BUILT $output"
