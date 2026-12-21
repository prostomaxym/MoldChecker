using System.Text.RegularExpressions;

namespace MoldChecker;

public class Scanner(Raider api, Storage storage, Mode mode)
{
    private static readonly Regex Cyrillic = new(@"[\u0400-\u052f\u1c80-\u1c8f\u2de0-\u2dff\ua640-\ua69f]");

    public async Task<Report> Scan(Player target, RunId[] manual, Action<int,string> progress, CancellationToken token,
        SavedRuns? saved = null, bool fullHistory = true)
    {
        var ids = manual.ToHashSet();
        var source = fullHistory ? "Повна історія · Raider.IO" : "Обмежена історія · Raider.IO API";
        string? warning = null;
        var completeZones = new HashSet<int>();
        if (manual.Any(r => r.Season.Length > 0)) source += " + додані посилання";
        if (manual.Any(r => r.Season == "")) source += " + імпорт ID";
        string? season = null;
        DungeonHistory[]? earlier = null;
        var rosters = new List<Roster>();
        var findings = new List<Finding>();
        var profile = new Lookup<Profile>(null, "pending");
        var excluded = 0;
        var failed = 0;
        var sync = new object();

        IEnumerable<Member> Members(Roster roster) => roster.Members.Select(m =>
            m.Player is { Region: "" } p ? m with { Player = p with { Region = target.Region } } : m);
        bool SameNameRealm(Member member) => member.Player?.Key == target.Key;
        void RecordRoster(Roster? roster)
        {
            lock (sync)
            {
                if (roster != null) rosters.Add(roster);
                else failed++;
            }
        }

        async Task Process<T>(T[] items, int start, int end, string label, Func<T, CancellationToken, Task> work)
        {
            var done = 0;
            await Parallel.ForEachAsync(items, new ParallelOptions
            {
                MaxDegreeOfParallelism = 3, CancellationToken = token
            }, async (item, ct) =>
            {
                await work(item, ct);
                lock (sync)
                {
                    done++;
                    progress(start + (end - start) * done / items.Length, $"{label} · {done}/{items.Length}");
                }
            });
        }

        try
        {
            progress(2, "Пошук профілю");
            profile = await api.Character(target, true, token);
            ids.UnionWith(profile.Value?.Runs ?? []);
            season = profile.Value?.Runs.FirstOrDefault()?.Season;
            if (season != null)
            {
                ids.RemoveWhere(r => r.Season == "");
                ids.UnionWith(manual.Where(r => r.Season == "").Select(r => r with { Season = season }));
                if (mode.Desktop && await storage.Get<Report>("archive:" + target.Key, token) is { } archived
                    && archived.CurrentSeason == season)
                {
                    if (fullHistory) earlier = archived.Dungeons;
                    saved = new(season, archived.HistoryIds ?? archived.VerifiedIds ?? []);
                }
                if (fullHistory && saved?.Season == season)
                {
                    var before = ids.Count;
                    ids.UnionWith(saved.Ids.Select(id => new RunId(season, id)));
                    if (ids.Count > before || earlier?.Length > 0) source += " + архів";
                }
            }
            var sampled = new HashSet<RunId>();
            if (fullHistory && profile.Value?.SeasonTotal != 0)
            {
                var pools = profile.Value?.Counts?.Where(d => d.Total > 0).ToArray() ?? [];
                if (profile.Value == null || season == null || pools.Length == 0)
                    warning = "Не вдалося визначити сезон або перелік підземель. Перевірено лише доступні склади.";
                else
                {
                    // Profiles often omit the character ID. Resolve it only from a
                    // profile run, matching region and realm as well as the name.
                    progress(4, "Пошук ID персонажа");
                    long.TryParse(profile.Value.Id, out var characterId);
                    foreach (var sample in profile.Value.Runs.Where(r => r.Season == season))
                    {
                        if (characterId > 0) break;
                        sampled.Add(sample);
                        var roster = await api.Details(sample, token);
                        RecordRoster(roster);
                        if (roster != null)
                            long.TryParse(Members(roster).FirstOrDefault(SameNameRealm)?.Id, out characterId);
                    }
                    if (characterId <= 0)
                        warning = "ID персонажа недоступний. Перевірено лише доступні склади.";
                    else
                    {
                        await Process(pools, 5, 15, "Забіги за підземеллями", async (d, ct) =>
                        {
                            var found = await api.ScoredRuns(characterId, season, d.ZoneId, ct);
                            if (found == null) return;
                            lock (sync)
                            {
                                ids.UnionWith(found);
                                if (found.Length >= d.Total) completeZones.Add(d.ZoneId);
                            }
                        });
                        if (completeZones.Count < pools.Length)
                            warning = $"Неповні списки підземель — {pools.Length - completeZones.Count} із {pools.Length}. Перевірено доступні склади.";
                    }
                }
            }
            // Without a current season, bare IDs remain unchecked in the report.
            var candidates = ids.Where(r => r.Season != "" && !sampled.Contains(r)).ToArray();
            var cachedRosters = await api.CachedRosters(candidates, token);
            await Process(candidates, fullHistory ? 15 : 5, 50, "Склади груп", async (id, ct) =>
                RecordRoster(cachedRosters.TryGetValue(id, out var cached) ? cached : await api.Details(id, ct)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }

        var stableId = profile.Value?.Id ?? rosters.SelectMany(Members).FirstOrDefault(SameNameRealm)?.Id;
        bool IsTarget(Member m) => stableId != null && m.Id != null ? m.Id == stableId : SameNameRealm(m);

        var players = new Dictionary<string, (Player? Player, List<Run> Runs)>();
        var verified = new List<long>();
        var history = new SeasonHistory(profile.Value, season, earlier);
        foreach (var roster in rosters.OrderBy(r => r.Run.Ref.Season).ThenBy(r => r.Run.Ref.Id))
        {
            var group = Members(roster).ToArray();
            if (!group.Any(IsTarget)) { excluded++; continue; }
            if (roster.Run.Ref.Season == season)
            {
                verified.Add(roster.Run.Ref.Id);
                history.Verify(roster);
            }
            foreach (var m in group.Where(m => !IsTarget(m)))
            {
                var key = m.Player?.Key ?? "anonymous:" + (m.Id ?? $"{roster.Run.Ref.Id}:{players.Count}");
                if (!players.TryGetValue(key, out var entry))
                    players[key] = entry = (m.Player, []);
                if (!entry.Runs.Contains(roster.Run)) entry.Runs.Add(roster.Run);
            }
        }

        foreach (var mate in players.Values)
        {
            var player = mate.Player;
            findings.Add(new(player, null, player == null ? "anonymous" : "pending",
                player != null && Cyrillic.IsMatch(player.Name), [.. mate.Runs]));
        }

        try
        {
            var seeds = history.Seeds().Where(s => !completeZones.Contains(s.ZoneId)).ToArray();
            if (seeds.Length > 0) source += " + огляд підземель";
            await Process(seeds, 50, 55, "Історія підземель", async (seed, ct) =>
            {
                var review = await api.Review(target, seed, ct);
                if (review != null) history.AddReview(seed.ZoneId, review);
            });
            var indices = Enumerable.Range(0, findings.Count).Where(i => findings[i].Player != null).ToArray();
            var cachedGuilds = await api.CachedGuilds(indices.Select(i => findings[i].Player!.Key), token);
            await Process(indices, 55, 100, "Гільдії", async (i, ct) =>
            {
                Finding mate;
                lock (sync) mate = findings[i];
                var lookup = cachedGuilds.TryGetValue(mate.Player!.Key, out var cached)
                    ? new Lookup<Profile>(cached, "ok") : await api.Character(mate.Player, false, ct);
                var guild = lookup.Value?.Guild;
                lock (sync) findings[i] = mate with
                {
                    Guild = guild, State = lookup.State, Match = mate.Match || Cyrillic.IsMatch(guild ?? "")
                };
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }

        var matches = findings.Where(m => m.Match).SelectMany(m => m.Runs).Select(r => r.Ref).ToHashSet();
        return new(target, profile.Value?.Guild, source,
            ids.Select(r => r.Season).Where(s => s != "").Distinct().Order().ToArray(), ids.Count, rosters.Count - excluded,
            excluded, failed, matches.Count, profile.State, findings.Where(m => m.Match || m.State != "ok").ToArray(),
            token.IsCancellationRequested, DateTimeOffset.UtcNow, profile.Value?.SeasonTotal, season, [.. verified],
            history.Build(matches), fullHistory,
            saved != null && saved.Season == season ? verified.Union(saved.Ids).ToArray() : null, warning);
    }
}
