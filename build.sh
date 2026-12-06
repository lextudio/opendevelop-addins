#!/usr/bin/env bash
# Build one add-in project against the installed OpenDevelop (v1 host API).
#   ./build.sh src/AddIns/DisplayBindings/HexEditor/Project/HexEditor.csproj [extra dotnet args]
# OPENDEVELOP_APP_PATH may point at another installation (the application executable).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
if [[ -z "${OPENDEVELOP_APP_PATH:-}" && "$(uname)" == Darwin ]]; then
  OPENDEVELOP_APP_PATH=/Applications/OpenDevelop.app/Contents/MacOS/OpenDevelop
fi
export MSBUILDADDITIONALSDKRESOLVERSFOLDER="$(dirname "$OPENDEVELOP_APP_PATH")/SdkResolvers"
export OPENDEVELOP_APP_PATH
dotnet="${DOTNET:-/usr/local/share/dotnet/dotnet}"
project="$1"; shift
exec "$dotnet" build "$here/$project" --disable-build-servers "$@"
