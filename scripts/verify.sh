#!/usr/bin/env bash
# Routine product verification. NativeAOT is a separate fidelity target and is
# opt-in through --aot, because the ordinary loop does not need it.
set -euo pipefail

aot=false
play=false
record=false
import=false
patch_asked=false
for argument in "$@"; do
  case "$argument" in
    --aot) aot=true ;;
    --play) play=true ;;
    --record) record=true ;;
    --import) import=true ;;
    --patch-asked) patch_asked=true ;;
    -h|--help)
      echo "usage: scripts/verify.sh [--aot] [--play] [--record] [--import] [--patch-asked]"
      echo "  no arguments  pinned pair install, restore, build, UI tests, every test project, CoreCLR staging"
      echo "  --aot         also run the NativeAOT fidelity publish"
      echo "  --play        also start the product on its runtime and press Begin until it reaches ordinary play"
      echo "  --record      on success, attach the run's summary to HEAD as a git note (refs/notes/verify) and push it"
      echo "  --import      run the import suite even when nothing it runs changed since its last green run here"
      echo "  --patch-asked run it on a machine of our network, which is refused otherwise: only when Patch asked"
      exit 0
      ;;
    *)
      echo "Unknown argument: $argument (supported: --aot, --play, --record, --import, --patch-asked)" >&2
      exit 2
      ;;
  esac
done

repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
cd "$repo_root"

# On our network (den-tool is there) the whole verify belongs to the build workers' own checkouts, not to a session's.
if [[ "$patch_asked" == false && $(git config --local --get den-build.managed || true) != true ]] && command -v den-tool >/dev/null; then
  echo "verify: refusing to run every suite here: a task lands on its focused checks. Send it to a worker with" >&2
  echo "verify: scripts/route.py verify --notify ADDRESS --task N, or pass --patch-asked when Patch asked for this run." >&2
  exit 2
fi

# The corpus suites skip, with a stated reason, when their data is absent, so a green run means different
# things with and without them. Say up front whether this run has it.
arena2_root=${DAGGER_ARENA2:-local/inputs/arena2}
corpora="Arena2 corpus $arena2_root: $([[ -d "$arena2_root" ]] && echo present || echo absent)"
echo "corpora: $corpora"

# The Arena2-derived content is not tracked: the import command packs it into local/data/daggerfall-data.rpak,
# with its import records in local/build/import/records (the score, local/data/music.rpak, ships: scripts/data-sync.sh). Without it the product
# still stages and states why it cannot be played, the suites that read it skip with the reason printed, and
# --play, which plays it, is refused.
import_command="dotnet run --project src/Daggerfall.Import.Tool -- import --classic-art"
generated_missing=()
for path in local/data/daggerfall-data.rpak local/build/import/records; do
  [[ -e "$path" ]] || generated_missing+=("$path")
done
if [[ ${#generated_missing[@]} -eq 0 ]]; then
  generated="present"
else
  generated="absent (${generated_missing[*]}); run \`$import_command\` with local/inputs/arena2 supplied"
fi
echo "generated content: $generated"
skip() { echo "skipped $1: the data container is absent; run \`$import_command\`"; }

# A green run is only worth keeping if it names what it ran on. The record is a git note on the
# exact commit, so it cannot drift from the tree it describes; a run over uncommitted changes would
# attach a result to code that is not in that commit, so recording refuses a dirty tree.
if [[ "$record" == true ]]; then
  if [[ -n "$(git status --porcelain --untracked-files=no)" ]]; then
    echo "--record needs a clean tree: the note would describe changes that are not in HEAD." >&2
    exit 2
  fi
  run_log=$(mktemp)
  trap 'rm -f "$run_log"' EXIT
  gate_arguments=()
  for argument in "$@"; do [[ "$argument" == --record ]] || gate_arguments+=("$argument"); done
  set +e
  "$0" "${gate_arguments[@]}" 2>&1 | tee "$run_log"
  status=${PIPESTATUS[0]}
  set -e
  [[ "$status" -eq 0 ]] || exit "$status"
  summary=$(
    echo "scripts/verify.sh ${gate_arguments[*]}"
    echo "corpora: $corpora"
    echo "generated content: $generated"
    grep -E '^# (pass|fail|skipped) |^(Passed|Failed)!|^play-smoke .* passed:|^Verified Engine pair|^skipped ' "$run_log" \
      | sed -E 's/, Duration: [^-]*- / /'
  )
  git notes --ref=verify add -f -m "$summary" HEAD
  git push -q origin refs/notes/verify
  echo "Recorded the run on $(git rev-parse --short HEAD) in refs/notes/verify."
  exit 0
fi

if [[ ${#generated_missing[@]} -ne 0 ]] && [[ "$play" == true ]]; then
  echo "--play plays the product, which needs the data container: run \`$import_command\` first." >&2
  exit 2
fi

npm ci

# Installs the pinned pair when it is missing (a no-op offline once installed),
# then restores and stages the host through rusty, which supplies the pair's
# SDK feed; the later dotnet commands find the restored package.
rusty install
rusty build --project src/WorldRpg.Host/WorldRpg.Host.csproj
pair_version=$(sed -n 's|.*<RustyEnginePackageVersion>\([^<]*\)</RustyEnginePackageVersion>.*|\1|p' Directory.Build.props)
dotnet restore tests/WorldRpg.Architecture.Tests/WorldRpg.Architecture.Tests.csproj
dotnet build src/WorldRpg.Host/WorldRpg.Host.csproj --configuration Release --no-restore
# The UI tests type-check the DOM against the Engine's UI types, which the Host build copies into
# src/ui/engine-types; on a fresh checkout they exist only from here on.
node --test tests/WorldRpg.Ui.Tests/*.test.mjs

# The art pipeline's tests. They need its Python modules, and the paper doll's need the classic items
# exported; without either they skip with the reason.
if python3 -c 'import numpy, scipy, PIL' 2>/dev/null; then
  python3 -m unittest discover -s authoring/tools/surfaces -p 'test_*.py'
  python3 -m unittest discover -s authoring/tools/groundcover -p 'test_*.py'
  python3 -m unittest discover -s authoring/tools/relief -p 'test_*.py'
  if [[ -d local/art/reference/items ]]; then
    python3 -m unittest discover -s authoring/tools/paper-doll -p 'test_*.py'
  else
    echo "skipped authoring/tools/paper-doll tests: local/art/reference/items is absent; run \`dotnet run --project src/Daggerfall.Source.Tool -- export-items\`"
  fi
else
  echo "skipped the art pipeline's tests: python3 lacks numpy, scipy or Pillow"
fi

# The importer's tools and the politics CLI are products of their own and nothing else in this script compiles them, so a
# change to the import API could leave it broken while every test and build here stayed green. That
# happened: a new field in an import record was passed by the tests and missed by the tool, and the
# error sat unnoticed until someone ran the tool by hand.
dotnet build src/Daggerfall.Import.Tool/Daggerfall.Import.Tool.csproj --configuration Release
dotnet build src/Daggerfall.Source.Tool/Daggerfall.Source.Tool.csproj --configuration Release
dotnet build src/WorldRpg.Politics.Cli/WorldRpg.Politics.Cli.csproj --configuration Release
dotnet test tests/WorldRpg.Architecture.Tests/WorldRpg.Architecture.Tests.csproj --no-restore

# The behavior suites, because compiling projects is not the same as exercising them: a pin move that
# changed an engine interface broke the ruleset suite's content fake while every build here stayed
# green, and a field added to an import record broke the tool the same way. A verification script that
# only compiles reports on a tree that no longer runs.
#
# The import suite tests the importer against the corpus, so its result changes only when something it reads
# changes: the importer revision's inputs, the product's tracked content (the authored base payload and the UI
# art among it), the suite's own sources and the Engine pin, the corpus, or the imported data
# (the data container, the staging tree and the records). A green run leaves a stamp of those on this machine,
# and a later run that finds the same stamp skips its 15 to 20 minutes; --import runs it anyway. The ruleset suite
# always runs, and its contract tests read what the importer wrote. The stamp lives outside local/build/import, whose
# records directory is what says an import has run.
import_stamp=local/build/verify/import-suite.stamp
import_inputs() {
  find src/Daggerfall.Import src/Daggerfall.Import.Tool src/Daggerfall.Source.Tool content \
      tests/Daggerfall.Import.Tests tests/Shared tests/SharedEngine \
      \( -name bin -o -name obj -o -path content/worldrpg/packs/daggerfall.art-replacements/media \) -prune -o -type f -print \
    | LC_ALL=C sort | xargs sha256sum
  sha256sum src/ImporterRevision.targets tests/Directory.Build.props Directory.Build.props
  # The corpus and the imported data by name, size and modification time.
  for path in "$arena2_root"/* local/data/daggerfall-data.rpak; do [[ -e "$path" ]] && stat -c '%n %s %Y' "$path"; done
  for path in local/build/import/staging local/build/import/records; do
    [[ -d "$path" ]] && find "$path" -type f -printf '%p %s %T@\n' | LC_ALL=C sort
  done
}
import_key=$(import_inputs | sha256sum | cut -d' ' -f1)
if [[ "$import" == false && -f "$import_stamp" && "$(cat "$import_stamp")" == "$import_key" ]]; then
  dotnet build tests/Daggerfall.Import.Tests/Daggerfall.Import.Tests.csproj
  echo "skipped suite tests/Daggerfall.Import.Tests: nothing it runs changed since its last green run on this machine (stamp ${import_key:0:12}); --import runs it"
else
  rm -f "$import_stamp"
  dotnet test tests/Daggerfall.Import.Tests/Daggerfall.Import.Tests.csproj
  mkdir -p "$(dirname "$import_stamp")"
  echo "$import_key" > "$import_stamp"
fi
if [[ ${#generated_missing[@]} -eq 0 ]]; then
  dotnet test tests/WorldRpg.Rulesets.Daggerfall.Tests/WorldRpg.Rulesets.Daggerfall.Tests.csproj
else
  skip "suite tests/WorldRpg.Rulesets.Daggerfall.Tests (its facts read the data container's world media, per-block publication and payloads)"
fi
dotnet test tests/WorldRpg.Kit.Tests/WorldRpg.Kit.Tests.csproj
dotnet test tests/WorldRpg.Host.Tests/WorldRpg.Host.Tests.csproj
dotnet test tests/WorldRpg.Politics.Tests/WorldRpg.Politics.Tests.csproj

dotnet msbuild src/WorldRpg.Host/WorldRpg.Host.csproj -t:StageRustyEngineCoreClrProduct -p:Configuration=Release

# Every suite above proves its Engine-facing paths against fakes that do not enforce the Engine's
# ownership rules; a render resource released under a live owner passed them all while the real
# runtime refused it. The play stage runs the product itself. It takes about four minutes, most of
# them the opening cinematics, so it is opt-in.
if [[ "$play" == true ]]; then
  node scripts/play-smoke.mjs
fi

if [[ "$aot" == true ]]; then
  dotnet msbuild src/WorldRpg.Host/WorldRpg.Host.csproj -t:VerifyRustyEngineAot -p:Configuration=Release
  echo "Verified Engine pair ${pair_version}: CoreCLR and NativeAOT."
elif [[ ${#generated_missing[@]} -eq 0 ]]; then
  echo "Verified Engine pair ${pair_version}: CoreCLR. Use --aot for the NativeAOT fidelity publish."
else
  echo "Verified Engine pair ${pair_version}: builds, staging and content-free suites only; the data container is absent."
fi

