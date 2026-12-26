#!/usr/bin/env bash
# Builds dist/waywright_<version>.zip. Needs VINTAGE_STORY (game folder) and the .NET 10 SDK.
set -euo pipefail
cd "$(dirname "$0")"; : "${VINTAGE_STORY:?set VINTAGE_STORY to the game folder}"
dotnet build Waywright.csproj -c Release --nologo -v q
v=$(python3 -c 'import json;print(json.load(open("modinfo.json"))["version"])'); mkdir -p dist
python3 - "dist/waywright_$v.zip" <<'PY'
import sys,zipfile
with zipfile.ZipFile(sys.argv[1],"w",zipfile.ZIP_DEFLATED) as z:
    z.write("modinfo.json"); z.write("bin/Release/net10.0/Waywright.dll","Waywright.dll")
PY
sha256sum "dist/waywright_$v.zip"
