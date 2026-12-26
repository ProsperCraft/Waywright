#!/usr/bin/env bash
# Usage: run.sh <vanilla|waywright> [rounds] [courses,comma,separated] [entity code] [extra mod zip/dir ...]
# Boots a throwaway dedicated server under $WW_WORK, walks every course, prints the results. Never touches a real server.
set -eu
: "${VINTAGE_STORY:?}" "${WW_WORK:?}" "${DOTNET_ROOT:?}"
here="$(cd "$(dirname "$0")" && pwd)"; mode=$1; rounds=${2:-3}; only=${3:-}; ent=${4:-wwlab:walker}; shift $(( $# < 4 ? $# : 4 ))
data="$WW_WORK/lab-$mode-$$"; rm -rf "$data"; mkdir -p "$data/Mods/wwlab"
cp "$here/bin/Release/net10.0/WwLab.dll" "$here/modinfo.json" "$data/Mods/wwlab/"; cp -r "$here/assets" "$data/Mods/wwlab/"
if [ "$mode" != vanilla ]; then mkdir "$data/Mods/waywright"; cp "$here/../bin/Release/net10.0/Waywright.dll" "$here/../modinfo.json" "$data/Mods/waywright/"; [ -d "$here/../assets" ] && cp -r "$here/../assets" "$data/Mods/waywright/"; fi
if [ -n "${WWLAB_SARA:-}" ]; then
  # WWLAB_SARA = folder of a built ProsperSara (modinfo.json, bin/Release/ProsperSara.dll). Plays under a made-up lab identity.
  mkdir -p "$data/Mods/sara" "$data/ModConfig"; cp "$WWLAB_SARA/modinfo.json" "$WWLAB_SARA/bin/Release/ProsperSara.dll" "$data/Mods/sara/"
  python3 - "$data/ModConfig/ProsperSara.json" $((45000 + $$ % 2000 * 2)) "${WWLAB_FOLLOW:-}" <<'PY'
import json,sys
out,port,follow=sys.argv[1:]
one=lambda n: dict(PlayerName=f"LabWalker{n}",PlayerUid=f"LabWalkerUid0000000000{n}",ConnectDelaySeconds=1+n,ModelCode="",SkinParts={},ClassCode="commoner",StarterKitCommand="",NickCommand="",OwnerName="nobody",AutoAcceptTpaFrom=[],ApiPort=int(port)+n,ApiToken="lab")
json.dump({"Companions":[one(n) for n in range(int(follow or 0) + 1)]},open(out,"w"))
PY
fi
for m in "$@"; do cp -r "$m" "$data/Mods/"; done
# WWLAB_SAVE = a world to run in (a copy is used); WWLAB_CONFIG = a folder of mod settings.
[ -n "${WWLAB_SAVE:-}" ] && { mkdir -p "$data/Saves"; cp "$WWLAB_SAVE" "$data/Saves/lab.vcdbs"; }
[ -n "${WWLAB_CONFIG:-}" ] && { mkdir -p "$data/ModConfig"; cp -r "$WWLAB_CONFIG"/. "$data/ModConfig/"; }
port=$((43000 + $$ % 2000))
# Let the server write its own default config once, then point it at a private flat world on localhost.
tpl="$WW_WORK/serverconfig.template.json"
[ -f "$tpl" ] || { mkdir -p "$WW_WORK/tpl"; (cd "$WW_WORK/tpl"; timeout 120 "$DOTNET_ROOT/dotnet" "$VINTAGE_STORY/VintagestoryServer.dll" --dataPath "$WW_WORK/tpl" --genconfig < /dev/null > /dev/null 2>&1 || true); cp "$WW_WORK/tpl/serverconfig.json" "$tpl"; }
python3 - "$tpl" "$data" $port <<'PY'
import json,sys
t,data,port=sys.argv[1:]
d=json.load(open(t)); d.update(Ip="127.0.0.1",Port=int(port),AdvertiseServer=False,VerifyPlayerAuth=False,WhitelistMode=0,PassTimeWhenEmpty=True,MaxClients=4,ServerName="lab",ModPaths=["Mods",data+"/Mods"])
d["WorldConfig"].update(SaveFileLocation=data+"/Saves/lab.vcdbs",WorldName="lab",PlayStyle="creativebuilding",PlayStyleLangCode="creativebuilding",WorldType="superflat",MapSizeY=256)
json.dump(d,open(data+"/serverconfig.json","w"))
PY
export WWLAB_OUT="$data/result.jsonl" WWLAB_MODE=$mode WWLAB_ROUNDS=$rounds WWLAB_ENTITY=$ent; [ -n "$only" ] && export WWLAB_ONLY=$only
timeout ${WWLAB_TIMEOUT:-900} "$DOTNET_ROOT/dotnet" "$VINTAGE_STORY/VintagestoryServer.dll" --dataPath "$data" > "$data/out.txt" 2>&1 < /dev/null || true
[ -f "$WWLAB_OUT" ] || { echo "NO RESULT"; grep -E 'Error|Fatal|wwlab|aywright' "$data/out.txt" | head -40; tail -5 "$data/out.txt"; echo "$data"; exit 1; }
python3 - "$WWLAB_OUT" <<'PY'
import json,sys
t=ok=0
for l in open(sys.argv[1]):
    if l.startswith('ERROR'): print(open(sys.argv[1]).read()); break
    d=json.loads(l); t+=d['rounds']; ok+=d['ok']
    print(f"{d['course']:30} {d['expect']:6} {d['ok']}/{d['rounds']}  "+' | '.join(f"{x['why']} {x['sec']}s r{x['retries']} @{x['end']}"+(f" [{x['note']}]" if x['note'] else '') for x in d['detail']))
print(f"TOTAL {ok}/{t}")
PY
echo "$data"
