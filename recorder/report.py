"""Usage: report.py walks.jsonl [player|npc] [how many]. Groups the places where Waywright and people disagree."""
import collections, json, sys
rows = [json.loads(l) for l in open(sys.argv[1]) if l.strip().endswith("}")]
body = sys.argv[2] if len(sys.argv) > 2 else None; most = int(sys.argv[3]) if len(sys.argv) > 3 else 8
for b in ("player", "npc"):
    s = [r for r in rows if r.get("body") == b and "place" not in r]
    if s: print(b, len(s), "stretches:", dict(collections.Counter(r["how"] for r in s)), "route/walked %.2f" % (sum(r["route"] for r in s if r["how"] == "same") / max(1, sum(r["walked"] for r in s if r["how"] == "same"))), "speed %.1f blocks/s" % (sum(r["walked"] for r in s) / max(1, sum(r["seconds"] for r in s))))
walks = [r for r in rows if "npc" in r]
for kind in [None] + [k for k, _ in collections.Counter(r["npc"] for r in walks).most_common(12)]:
    w = [r for r in walks if kind in (None, r["npc"])]
    if not w: continue
    sec = max(.1, sum(r["seconds"] for r in w)); far = [r for r in w if r["straight"] > 5]
    print(f"{kind or 'ALL NPCs, as they really walked'}: {len(w)} walks, {sum(r['walked'] for r in w) / sec:.1f} blocks/s, standing {100 * sum(r['still'] for r in w) / sec:.0f}%, waiting for a route {100 * sum(r['waiting'] for r in w) / sec:.0f}%, walked/straight {sum(r['walked'] for r in far) / max(1, sum(r['straight'] for r in far)):.2f}, ended early:", dict(collections.Counter(r["problem"] for r in w if r["problem"])))
for r in [r for r in rows if "npcplace" in r][:int(sys.argv[3]) if len(sys.argv) > 3 else 8]: print("  NPC", r["npcplace"], repr(r["problem"]), "still", r["still"], "goal", r["goal"], "at", r["trail"][-1])
seen = set(); n = 0
for r in rows:
    if "place" not in r or (body and r["body"] != body): continue
    t = [x.split() for x in r["trail"]]; p = [tuple(map(float, x[0].split(","))) for x in t]; key = (r["body"], int(p[0][0]) // 3, int(p[0][2]) // 3)
    if key in seen: continue
    seen.add(key); n += 1
    if n > most: continue
    marks = "".join(sorted(set("".join(x[1] if len(x) > 1 else "" for x in t)))); rise = max([b[1] - a[1] for a, b in zip(p, p[1:])] + [0])
    print(f"\n{r['body']} {r['how']} {r.get('reason','')!r} walked {r['walked']} route {r.get('route','')} marks {marks} heights {' '.join('%.2f' % q[1] for q in p)[:150]}")
    print("   ", r["trail"][0], "->", r["trail"][-1]); print("    route:", " | ".join(r["points"])[:330])
print("\n", n, "different places")
