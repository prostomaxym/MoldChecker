using System.Text.RegularExpressions;

namespace MoldChecker;

public record Player(string Region, string Realm, string Name)
{
    public string Key => $"{Region}|{Realm}|{Name}".Normalize().ToLowerInvariant();
    public string Url => $"https://raider.io/characters/{Region}/{Uri.EscapeDataString(Realm)}/{Uri.EscapeDataString(Name)}";

    public static Player Parse(string value)
    {
        var path = Links.Path(value);
        if (path.Length < 4 || path[0] != "characters") throw new FormatException();
        var region = path[1].ToLowerInvariant();
        var realm = Uri.UnescapeDataString(path[2]).Normalize().ToLowerInvariant().Replace(' ', '-');
        var name = Uri.UnescapeDataString(path[3]).Normalize();
        if (region is not ("eu" or "us" or "kr" or "tw" or "cn") ||
            !Regex.IsMatch(realm, @"^[\p{L}\p{M}\d][\p{L}\p{M}\d'-]{0,79}\z") ||
            !Regex.IsMatch(name, @"^\p{L}[\p{L}\p{M}]{0,39}\z")) throw new FormatException();
        return new(region, realm, name);
    }
}

public record RunId(string Season, long Id)
{
    public string Url => $"https://raider.io/mythic-plus-runs/{Season}/{Id}";

    public static RunId Parse(string value)
    {
        // The 2.9 cache stores numeric IDs without a season. Resolve them from
        // the target's live profile before making any run-details request.
        if (value.StartsWith('#') && Regex.IsMatch(value, @"^#[1-9][0-9]*\z") &&
            long.TryParse(value.AsSpan(1), out var cached))
            return new("", cached);
        var path = Links.Path(value);
        if (path.Length != 3 || path[0] != "mythic-plus-runs" ||
            !Regex.IsMatch(path[1], "^season-[a-z0-9-]{1,60}$") ||
            !long.TryParse(path[2].Split('-')[0], out var id) || id <= 0)
            throw new FormatException();
        return new(path[1], id);
    }
}

public record SavedRuns(string Season, long[] Ids);
public record Links(string Profiles, string? Runs, Dictionary<string, SavedRuns>? Previous = null,
    bool FullHistory = true)
{
    public static string[] Path(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || uri.UserInfo != "" || !uri.IsDefaultPort ||
            !Regex.IsMatch(uri.Host, @"^([a-z0-9-]+\.)*(raider\.io|raiderio\.com)$"))
            throw new FormatException();
        return uri.AbsolutePath.Trim('/').Split('/');
    }

    public (Player[] Targets, RunId[] Manual) Validate()
    {
        static string[] Split(string? text) => Regex.Split(text?.Trim() ?? "", @"[,\s]+")
            .Where(s => s.Length > 0).ToArray();
        var targets = Split(Profiles).Select(Player.Parse).DistinctBy(p => p.Key).ToArray();
        var runs = Split(Runs).Select(RunId.Parse).Distinct().ToArray();
        if (targets.Length is 0 or > 250 || runs.Length > (targets.Length == 1 ? 4000 : 250) ||
            (targets.Length > 1 && runs.Any(r => r.Season == ""))) throw new FormatException();
        if (Previous != null && Previous.Values.Any(s => s?.Ids == null || s.Ids.Length > 4000 ||
            s.Ids.Any(id => id <= 0))) throw new FormatException();
        return (targets, runs);
    }
}

public record Run(RunId Ref, string Dungeon, int Level);
public record Member(string? Id, Player? Player);
public record Roster(Run Run, Member[] Members, RunStamp? Stamp = null);
public record DungeonCount(int ZoneId, string Name, int Total, int? Timed);
public record RunStamp(int ZoneId, int Level, DateTimeOffset CompletedAt, int ClearTimeMs,
    bool? Timed, RunId? Ref);
public record Profile(string? Guild, RunId[] Runs, string? Id, string? Realm, int? SeasonTotal = null,
    DungeonCount[]? Counts = null, RunStamp[]? Stamps = null);
public record HistoryRun(RunId? Ref, int Level, DateTimeOffset? CompletedAt, int? ClearTimeMs,
    bool? Timed, bool Verified, bool Matched);
public record DungeonHistory(DungeonCount Dungeon, HistoryRun[] Runs, bool ReviewFailed)
{
    public int Checked => Runs.Count(r => r.Verified);
    public int Matched => Runs.Count(r => r.Matched);
}
public record Lookup<T>(T? Value, string State) where T : class;
public record Finding(Player? Player, string? Guild, string State, bool Match, Run[] Runs);
public record Report(Player Target, string? Guild, string Source, string[] Seasons,
    int Discovered, int Checked, int Excluded, int FailedRuns, int MatchedRuns,
    string ProfileState, Finding[] Findings, bool Partial, DateTimeOffset Date,
    int? SeasonTotal = null, string? CurrentSeason = null, long[]? VerifiedIds = null,
    DungeonHistory[]? Dungeons = null, bool? FullHistory = null, long[]? HistoryIds = null,
    string? HistoryWarning = null)
{
    public int Unchecked => Discovered - Checked - Excluded - FailedRuns;
    public int MatchedPlayers => Findings.Count(f => f.Match);
}

public record Batch(Guid Id, Report[] Reports);
public record Library(Batch? Last, Batch? Partial, Report[] Archive);
