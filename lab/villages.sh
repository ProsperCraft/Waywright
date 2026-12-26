#!/usr/bin/env bash
# Usage: villages.sh <vanilla|waywright> [seconds] [clock multiplier]
# Runs real villages from a copy of a world (WWLAB_SAVE) with the real mod set (WWLAB_MODS) and reports how the villagers got about.
set -eu
here="$(cd "$(dirname "$0")" && pwd)"; : "${WWLAB_SAVE:?}" "${WWLAB_MODS:?}" "${WWLAB_SARA:?}" "${WWLAB_VILLAGES:?}"
export WWLAB_SECONDS=${2:-240} WWLAB_CLOCK=${3:-4} WWLAB_TIMEOUT=${WWLAB_TIMEOUT:-1500} WWLAB_FOLLOW=$(( $(tr -cd ';' <<< "$WWLAB_VILLAGES" | wc -c) ))
"$here/run.sh" "$1" 1 "" hearthandhold:villager-male "$WWLAB_MODS"/*
