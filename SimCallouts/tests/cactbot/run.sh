#!/usr/bin/env bash
# Checks SimCallouts' lines against cactbot's real triggers: run.sh <cactbot checkout, after npm ci --ignore-scripts>
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
cactbot="${1:?path to a cactbot checkout}"
dotnet build "$here/../LineTool/LineTool.csproj" -c Release -v quiet --nologo
mkdir -p "$cactbot/simcallouts"
cp "$here/check_fru.ts" "$cactbot/simcallouts/"
cd "$cactbot"
USER_FILE="$here/../../cactbot/darklit_healer.js" LINE_TOOL="$here/../LineTool/bin/Release/net10.0/LineTool.dll" TS_NODE_TRANSPILE_ONLY=true \
  node --no-warnings --loader=ts-node/esm simcallouts/check_fru.ts
