using System.Collections.Concurrent;

namespace Waywright;

/// <summary>
/// Places someone just failed to reach although the search went on to its limit, such as the bottom of a shaft.
/// NPCs ask for the same place again and again, so for a minute those searches get a small budget. When the next full search
/// fails as well it is two minutes, and then four: a way may be built, but rarely is.
/// It is still enough for anyone close by, and the first one to find a way clears the entry.
/// </summary>
sealed class HopelessGoals
{
    public const int Budget = 1200; const int Lasts = 60000, Longest = 240000;
    readonly ConcurrentDictionary<(int, int, int, int, string), (long End, int Lasts)> until = new(); internal long Spared;

    static (int, int, int, int, string) Key(double x, double y, double z, int dim, string who) => (BodySim.Floor(x) >> 1, BodySim.Floor(y) >> 1, BodySim.Floor(z) >> 1, dim, who);
    public void Add(double x, double y, double z, int dim, string who) => 
        until.AddOrUpdate(Key(x, y, z, dim, who), _ => (Environment.TickCount64 + Lasts, Lasts), (_, was) =>
        {
            long now = Environment.TickCount64; if (was.End > now) return was; // several gave up on it at about the same time
            int lasts = Math.Min(was.Lasts * 2, Longest); return (now + lasts, lasts);
        });
    public bool Has(double x, double y, double z, int dim, string who) => !until.IsEmpty && until.TryGetValue(Key(x, y, z, dim, who), out var t) && t.End > Environment.TickCount64;
    public void Remove(double x, double y, double z, int dim, string who) => until.TryRemove(Key(x, y, z, dim, who), out _);
    public void Sweep() { long now = Environment.TickCount64; foreach (var e in until) if (e.Value.End + Longest <= now) until.TryRemove(e.Key, out _); }
}
