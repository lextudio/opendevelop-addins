#!/usr/bin/env bash
# Pack the add-ins listed in addins.txt into artifacts/odaddin/<package>.odaddin against the installed OpenDevelop.
#   ./pack.sh [options] [name ...]   every add-in (or the named ones) at the version in VERSION
# Options:
#   --version X.Y.Z[-suffix]   pack at this version instead of VERSION (a release tag's version, pre-release included)
#   --runner linux|windows|macos  only the add-ins addins.txt assigns to that release runner (never the "none" ones)
#   --list                     print the selected names and pack nothing
# One version covers the whole repository: each manifest's Identity version is stamped to it first (the Addin SDK
# requires them to be equal, and the AddIn Manager requires them to equal the release tag).
# OPENDEVELOP_APP_PATH may point at another installation (the application executable); PYTHON selects the interpreter.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
version="$(tr -d '[:space:]' < "$here/VERSION")"
runner=""; list=0
while (( $# )); do
  case "$1" in
    --version) version="$2"; shift 2 ;;
    --runner) runner="$2"; shift 2 ;;
    --list) list=1; shift ;;
    *) break ;;
  esac
done
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || { echo "'$version' is not MAJOR.MINOR.PATCH[-suffix]" >&2; exit 1; }
python="${PYTHON:-python3}"
out="$here/artifacts/odaddin"
(( list )) || mkdir -p "$out"
while IFS='|' read -r name project manifest entry_runner extra _ || [[ -n "${name:-}" ]]; do
  extra="${extra%$'\r'}"  # a Windows checkout may end the lines in CRLF, and MSBuild takes a lone CR for a project
  [[ -z "$name" || "$name" == \#* ]] && continue
  if (( $# )) && [[ " $* " != *" $name "* ]]; then continue; fi
  if [[ -n "$runner" && "${entry_runner:-}" != "$runner" ]]; then continue; fi
  if (( list )); then echo "$name"; continue; fi
  echo "== packing $name $version"
  # "-": a manifest the Addin SDK generates (OpenDevelopUseExtensibility); PackOdAddin stamps its version.
  [[ "$manifest" == "-" ]] || "$python" - "$here/$manifest" "$version" <<'PY'
import re, sys
path, version = sys.argv[1:]
text = open(path, encoding="utf-8").read()
new = re.sub(r'(<Identity\s+name="[^"]+"\s+version=")[^"]*(")', lambda m: m.group(1) + version + m.group(2), text, count=1)
if new == text and f'version="{version}"' not in text:
    sys.exit(f"{path}: no Identity version to stamp")
open(path, "w", encoding="utf-8", newline="").write(new)
PY
  read -r -a extra_args <<< "${extra:-}"
  "$here/build.sh" "$project" -c Release -t:PackOdAddin -m:1 \
    -p:OpenDevelopDistributionBuild=true -p:OpenDevelopAddinReleaseVersion="$version" \
    -p:OpenDevelopAddinPackageDir="$out/" ${extra_args[@]+"${extra_args[@]}"}
done < "$here/addins.txt"
(( list )) || ls -l "$out"
