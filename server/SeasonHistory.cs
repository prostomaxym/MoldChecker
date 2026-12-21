namespace MoldChecker;

// A review has completion data but no run ID. It can fill out the timeline,
// never establish roster membership or add to the official season count.
public sealed class SeasonHistory
{
    private readonly DungeonCount[] pool;
    private readonly Dictionary<int, RunStamp[]> reviews = [];
    private readonly Dictionary<int, List<RunStamp>> previous = [];
    private readonly Dictionary<RunId, RunStamp> known = [];
    private readonly Dictionary<RunId, (Run Run, int Zone)> verified = [];

    public SeasonHistory(Profile? profile, string? season, DungeonHistory[]? earlier = null)
    {
        pool = profile?.Counts ?? [];
        foreach (var row in earlier ?? [])
        {
            var zone = row.Dungeon.ZoneId;
            previous[zone] = [];
            foreach (var run in row.Runs)
            {
                if (run.CompletedAt is not { } date || run.ClearTimeMs is not int ms) continue;
                var stamp = new RunStamp(zone, run.Level, date, ms, run.Timed, run.Ref);
                if (run.Ref is { } id && run.Verified && id.Season == season) known[id] = stamp;
                else if (run.Ref == null) previous[zone].Add(stamp);
            }
        }
        foreach (var stamp in profile?.Stamps ?? [])
            if (stamp.Ref is { } id && id.Season == season)
                known[id] = stamp;
    }

    public void Verify(Roster roster)
    {
        var id = roster.Run.Ref;
        if (roster.Stamp != null) known[id] = roster.Stamp;
        // Older desktop caches only have the dungeon name.
        var zone = known.GetValueOrDefault(id)?.ZoneId ??
            pool.FirstOrDefault(d => d.Name.Equals(roster.Run.Dungeon, StringComparison.OrdinalIgnoreCase))?.ZoneId;
        if (zone != null) verified[id] = (roster.Run, zone.Value);
    }

    public RunStamp[] Seeds() => known.Values
        .Where(s => pool.Any(d => d.ZoneId == s.ZoneId && d.Total > 0))
        .GroupBy(s => s.ZoneId).Select(g => g.MaxBy(s => s.CompletedAt)!).ToArray();

    public void AddReview(int zoneId, RunStamp[] stamps)
    {
        lock (reviews) reviews[zoneId] = stamps;
    }

    public DungeonHistory[] Build(HashSet<RunId> matches)
    {
        return pool.Select(dungeon =>
        {
            var rows = new List<HistoryRun>();
            var seen = new HashSet<(long, int, int)>();
            foreach (var stamp in known.Values.Where(s => s.ZoneId == dungeon.ZoneId)
                         .Concat(reviews.GetValueOrDefault(dungeon.ZoneId) ?? [])
                         .Concat(previous.GetValueOrDefault(dungeon.ZoneId) ?? []))
            {
                var key = (stamp.CompletedAt.ToUnixTimeSeconds(), stamp.Level, stamp.ClearTimeMs);
                // Preserve distinct authoritative IDs even if their times coincide.
                if (!seen.Add(key) && stamp.Ref == null) continue;
                var confirmed = stamp.Ref != null && verified.ContainsKey(stamp.Ref);
                rows.Add(new(stamp.Ref, stamp.Level, stamp.CompletedAt, stamp.ClearTimeMs, stamp.Timed,
                    confirmed, confirmed && matches.Contains(stamp.Ref!)));
            }
            foreach (var (id, entry) in verified)
                if (entry.Zone == dungeon.ZoneId && !known.ContainsKey(id))
                    rows.Add(new(id, entry.Run.Level, null, null, null, true, matches.Contains(id)));
            return new DungeonHistory(dungeon, [.. rows.OrderByDescending(r => r.CompletedAt)],
                dungeon.Total > rows.Count && !reviews.ContainsKey(dungeon.ZoneId));
        }).ToArray();
    }
}
