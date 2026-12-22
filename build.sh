#!/usr/bin/env bash
# Build one add-in project against the installed OpenDevelop (v1 host API).
#   ./build.sh HexEditor/src/HexEditor.csproj [extra dotnet args]
# OPENDEVELOP_APP_PATH may point at another installation (the application executable); otherwise the default install
# location of the OS is used (the first one holding OpenDevelop.host-assemblies.txt). DOTNET may name the dotnet
# executable: the default is /usr/local/share/dotnet/dotnet on macOS (never Homebrew's) and the dotnet on PATH elsewhere.
# On Windows, build.ps1 does the same from PowerShell and also finds an installation the setup put in another folder.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
if [[ -z "${OPENDEVELOP_APP_PATH:-}" ]]; then
  case "$(uname -s)" in
    Darwin) candidates=(/Applications/OpenDevelop.app/Contents/MacOS/OpenDevelop) ;;
    MINGW*|MSYS*|CYGWIN*)
      candidates=()
      [[ -n "${PROGRAMFILES:-}" ]] && candidates+=("$(cygpath -m "$PROGRAMFILES")/OpenDevelop/OpenDevelop.exe")
      [[ -n "${LOCALAPPDATA:-}" ]] && candidates+=("$(cygpath -m "$LOCALAPPDATA")/Programs/OpenDevelop/OpenDevelop.exe") ;;
    *) candidates=(/opt/OpenDevelop/OpenDevelop "$HOME/.local/share/OpenDevelop/OpenDevelop") ;;
  esac
  for app in "${candidates[@]}"; do
    if [[ -f "$(dirname "$app")/OpenDevelop.host-assemblies.txt" ]]; then OPENDEVELOP_APP_PATH="$app"; break; fi
  done
  [[ -n "${OPENDEVELOP_APP_PATH:-}" ]] || {
    echo "No installed OpenDevelop found in: ${candidates[*]}. Set OPENDEVELOP_APP_PATH to its application executable." >&2
    exit 1
  }
fi
export MSBUILDADDITIONALSDKRESOLVERSFOLDER="$(dirname "$OPENDEVELOP_APP_PATH")/SdkResolvers"
export OPENDEVELOP_APP_PATH
if [[ -z "${DOTNET:-}" ]]; then
  if [[ "$(uname -s)" == Darwin ]]; then DOTNET=/usr/local/share/dotnet/dotnet; else DOTNET="$(command -v dotnet)"; fi
fi
project="$1"; shift
exec "$DOTNET" build "$here/$project" --disable-build-servers "$@"
