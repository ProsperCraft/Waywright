"""Usage: report.py walks.jsonl [player|npc] [how many]. Groups the places where Waywright and people disagree."""
import collections, json, sys
rows = [json.loads(l) for l in open(sys.argv[1]) if l.strip().endswith("}")]
body = sys.argv[2] if len(sys.argv) > 2 else None; most = int(sys.argv[3]) if len(sys.argv) > 3 else 8
for b in ("player", "npc"):
    s = [r for r in rows if r.get("body") == b and "place" not in r]
    if s: print(b, len(s), "stretches:", dict(collections.Counter(r["how"] for r in s)), "route/walked %.2f" % (sum(r["route"] for r in s if r["how"] == "same") / max(1, sum(r["walked"] for r in s if r["how"] == "same"))), "speed %.1f blocks/s" % (sum(r["walked"] for r in s) / max(1, sum(r["seconds"] for r in s))))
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
