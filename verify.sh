#!/usr/bin/env bash
# Everything there is to check: planner tests, then every course and a 100-NPC town on throwaway local servers.
# Needs VINTAGE_STORY, DOTNET_ROOT and WW_WORK (a scratch folder). Takes about a minute and a half on a fast machine.
set -euo pipefail
cd "$(dirname "$0")"
dotnet run --project tests/Tests.csproj -c Release
dotnet build Waywright.csproj -c Release --nologo -v q; dotnet build lab/WwLab.csproj -c Release --nologo -v q
BRIEF=1 lab/all.sh waywright "${1:-3}" 6
WWLAB_TOWN=100 lab/run.sh waywright 1
