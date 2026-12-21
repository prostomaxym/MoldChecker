using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.Timeout;

namespace MoldChecker;

public sealed class Throttle : IDisposable
{
    private readonly ConcurrencyLimiter limiter = new(new()
    {
        PermitLimit = 3, QueueLimit = 64, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });
    private readonly object sync = new();
    private DateTimeOffset resume;

    public void Pause(HttpResponseMessage response)
    {
        var after = response.Headers.RetryAfter;
        var until = after?.Date ?? DateTimeOffset.UtcNow.Add(after?.Delta ?? TimeSpan.FromSeconds(20));
        var minimum = DateTimeOffset.UtcNow.AddSeconds(3);
        if (until < minimum) until = minimum;
        lock (sync) if (until > resume) resume = until;
    }

    public async ValueTask<RateLimitLease> Enter(CancellationToken token)
    {
        while (true)
        {
            var lease = await limiter.AcquireAsync(1, token);
            if (!lease.IsAcquired) throw new HttpRequestException();
            TimeSpan wait;
            // Limit request starts as well as simultaneous requests. Fast guild
            // responses otherwise let three workers exhaust the quota in bursts.
            lock (sync)
            {
                var now = DateTimeOffset.UtcNow;
                wait = resume - now;
                if (wait <= TimeSpan.Zero)
                {
                    resume = now.AddMilliseconds(220);
                    return lease;
                }
            }
            lease.Dispose();
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(wait.TotalMilliseconds + 1, 60000)), token);
        }
    }

    public void Dispose() => limiter.Dispose();
}

public class Gate(Throttle throttle) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var lease = await throttle.Enter(token);
        var response = await base.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests) throttle.Pause(response);
        return response;
    }
}

public class Raider(IHttpClientFactory factory, Storage storage)
{
    private static readonly TimeSpan GuildLifetime = TimeSpan.FromHours(6);
    private readonly SharedRequests<RunId, Roster?> rosters = new();
    private readonly SharedRequests<(string Player, bool Discover), Lookup<Profile>> profiles = new();
    private readonly SharedRequests<string, RunId[]?> listings = new();
    private readonly SharedRequests<string, RunStamp[]?> reviews = new();

    private static readonly string[] Fields = [
        "mythic_plus_recent_runs", "mythic_plus_best_runs", "mythic_plus_highest_level_runs",
        "mythic_plus_weekly_highest_level_runs", "mythic_plus_previous_weekly_highest_level_runs",
        "mythic_plus_alternate_runs"
    ];

    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<Throttle>();
        services.AddTransient<Gate>();
        services.AddSingleton<Raider>();
        var client = services.AddHttpClient("raider", http =>
        {
            http.BaseAddress = new("https://raider.io/api/v1/");
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MoldChecker/1.4");
            http.Timeout = Timeout.InfiniteTimeSpan;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        client.AddResilienceHandler("retry", builder => builder.AddRetry(new HttpRetryStrategyOptions
        {
            MaxRetryAttempts = 2, Delay = TimeSpan.FromSeconds(1), ShouldRetryAfterHeader = false
        }));
        client.AddHttpMessageHandler<Gate>();
        client.AddResilienceHandler("timeout", builder => builder.AddTimeout(TimeSpan.FromSeconds(15)));
        client.AddHttpMessageHandler(() => new ReadBody());
    }

    private sealed class ReadBody : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await base.SendAsync(request, token);
            try
            {
                await response.Content.LoadIntoBufferAsync(4_000_000, token);
                return response;
            }
            catch { response.Dispose(); throw; }
        }
    }

    private async Task<Lookup<T>> Fetch<T>(string url, Func<JsonElement, T> read, CancellationToken token)
        where T : class
    {
        try
        {
            using var http = factory.CreateClient("raider");
            using var response = await http.GetAsync(url, token);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                return new(null, "missing");
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                using var problem = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
                var message = Field(problem.RootElement, "message");
                if (message == "Could not find requested character" ||
                    message?.Contains("private", StringComparison.OrdinalIgnoreCase) == true)
                    return new(null, "missing");
            }
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
            return new(read(doc.RootElement), "ok");
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or TimeoutRejectedException
            or InvalidOperationException or KeyNotFoundException or FormatException or IOException)
        {
            token.ThrowIfCancellationRequested();
            return new(null, "failed");
        }
    }

    private static string? Field(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) &&
        field.ValueKind is JsonValueKind.String or JsonValueKind.Number ? field.ToString() : null;

    private static string? Nested(JsonElement value, string name, string child) =>
        value.TryGetProperty(name, out var obj) ? Field(obj, child) : null;

    private static int? Number(JsonElement obj, string name) =>
        int.TryParse(Field(obj, name), out var value) ? value : null;

    private static RunStamp? ReadStamp(JsonElement item, RunId? id, int? zone)
    {
        if (zone is not > 0 ||
            (Number(item, "mythic_level") ?? Number(item, "keyLevel")) is not int level || level < 2 ||
            (Number(item, "clear_time_ms") ?? Number(item, "clearTimeMs")) is not int time || time <= 0 ||
            !DateTimeOffset.TryParse(Field(item, "completed_at") ?? Field(item, "completedAt"),
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal,
                out var completed)) return null;
        bool? timed = Number(item, "num_chests") is int chests ? chests > 0 : null;
        if (item.TryGetProperty("timed", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
            timed = flag.GetBoolean();
        return new(zone.Value, level, completed.ToUniversalTime(), time, timed, id);
    }

    private static DungeonCount[]? Counts(JsonElement json)
    {
        if (!json.TryGetProperty("mythic_plus_dungeon_run_counts", out var counts) ||
            counts.ValueKind != JsonValueKind.Array || counts.GetArrayLength() == 0) return null;
        var pool = new Dictionary<int, DungeonCount>();
        foreach (var row in counts.EnumerateArray())
        {
            if (Number(row, "zone_id") is not int zone || zone <= 0 ||
                Field(row, "dungeon") is not { Length: > 0 } name ||
                Number(row, "season_runs_total") is not int total || total < 0) return null;
            var timed = Number(row, "season_runs_timed");
            pool[zone] = new(zone, name, total, timed >= 0 && timed <= total ? timed : null);
        }
        return [.. pool.Values];
    }

    public Task<RunStamp[]?> Review(Player player, RunStamp seed, CancellationToken token)
    {
        // A real completion for this dungeon is required by the review API.
        var url = $"client/run-review?region={Uri.EscapeDataString(player.Region)}" +
            $"&realm={Uri.EscapeDataString(player.Realm)}&name={Uri.EscapeDataString(player.Name)}" +
            $"&dungeonId={seed.ZoneId}&keyLevel={seed.Level}&clearTimeMs={seed.ClearTimeMs}" +
            $"&completedAt={Uri.EscapeDataString(seed.CompletedAt.UtcDateTime.ToString("O"))}";
        return reviews.Run(url, async ct => (await Fetch(url, json =>
            json.GetProperty("pastRuns").EnumerateArray()
                .Select(item => ReadStamp(item, null, seed.ZoneId)).OfType<RunStamp>().ToArray(), ct)).Value, token);
    }

    // Same scored, all-roles, season-wide listing used by the 2.9 script.
    // Treat each ID as a candidate until run-details confirms the character.
    public Task<RunId[]?> ScoredRuns(long characterId, string season, int zone, CancellationToken token)
    {
        var url = "https://raiderio.com/api/characters/mythic-plus-runs" +
            $"?season={Uri.EscapeDataString(season)}&characterId={characterId}&dungeonId={zone}" +
            "&role=all&specId=0&mode=scored&affixes=all&date=all";
        return listings.Run(url, async ct => (await Fetch(url, Read, ct)).Value, token);

        RunId[] Read(JsonElement json)
        {
            var ids = new HashSet<RunId>();
            foreach (var row in json.GetProperty("runs").EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("summary", out var summary) ||
                    (Field(summary, "season") is { Length: > 0 } listedSeason && listedSeason != season) ||
                    !long.TryParse(Field(summary, "keystone_run_id"), out var id) || id <= 0) continue;
                ids.Add(new(season, id));
            }
            return ids.ToArray();
        }
    }

    private static string GuildKey(string playerKey) => "guild:" + playerKey;
    private static string RosterKey(RunId id) => $"run:{id.Season}:{id.Id}";

    public Task<Dictionary<string, Profile>> CachedGuilds(IEnumerable<string> playerKeys, CancellationToken token) =>
        storage.GetMany<string, Profile>(playerKeys, GuildKey, token, GuildLifetime);

    public Task<Dictionary<RunId, Roster>> CachedRosters(IEnumerable<RunId> ids, CancellationToken token) =>
        storage.GetMany<RunId, Roster>(ids, RosterKey, token);

    public Task<Lookup<Profile>> Character(Player player, bool discover, CancellationToken token) =>
        profiles.Run((player.Key, discover), ct => ReadCharacter(player, discover, ct), token);

    private async Task<Lookup<Profile>> ReadCharacter(Player player, bool discover, CancellationToken token)
    {
        var key = GuildKey(player.Key);
        // A concurrent scan may have filled a miss since the batch read.
        if (!discover && await storage.Get<Profile>(key, token, GuildLifetime) is { } cached)
            return new(cached, "ok");

        var fields = discover ? "," + string.Join(',', Fields.Select(f =>
            f is "mythic_plus_best_runs" or "mythic_plus_alternate_runs" ? f + ":all" : f))
            + ",mythic_plus_dungeon_run_counts" : "";
        var result = await Fetch($"characters/profile?region={Uri.EscapeDataString(player.Region)}" +
            $"&realm={Uri.EscapeDataString(player.Realm)}&name={Uri.EscapeDataString(player.Name)}&fields=guild{fields}",
            json =>
            {
                if (Field(json, "name") == null) throw new JsonException();
                var runs = new HashSet<RunId>();
                var stamps = new Dictionary<RunId, RunStamp>();
                if (discover)
                    foreach (var field in Fields)
                        if (json.TryGetProperty(field, out var list) && list.ValueKind == JsonValueKind.Array)
                            foreach (var entry in list.EnumerateArray())
                            {
                                if (Field(entry, "url") is not { } url) continue;
                                var id = RunId.Parse(url);
                                runs.Add(id);
                                if (ReadStamp(entry, id, Number(entry, "zone_id")) is { } stamp)
                                    stamps[id] = stamp;
                            }
                var counts = discover ? Counts(json) : null;
                return new Profile(Nested(json, "guild", "name"), [.. runs], Field(json, "id"), Field(json, "realm"),
                    counts?.Sum(d => d.Total), counts, [.. stamps.Values]);
            }, token);
        if (result.Value != null)
            await storage.Cache(key, result.Value with { Runs = [], Counts = null, Stamps = null }, token);
        return result;
    }

    public Task<Roster?> Details(RunId id, CancellationToken token) =>
        rosters.Run(id, ct => ReadDetails(id, ct), token);

    private async Task<Roster?> ReadDetails(RunId id, CancellationToken token)
    {
        var key = RosterKey(id);
        // Recheck under the shared request in case another scan finished after the batch read.
        if (await storage.Get<Roster>(key, token) is { } cached) return cached;
        var result = await Fetch($"mythic-plus/run-details?season={id.Season}&id={id.Id}", json =>
        {
            var run = new Run(id, Nested(json, "dungeon", "name") ?? Field(json, "dungeon") ?? "Підземелля",
                json.GetProperty("mythic_level").GetInt32());
            var members = new List<Member>();
            foreach (var item in json.GetProperty("roster").EnumerateArray())
            {
                if (!item.TryGetProperty("character", out var c) || c.ValueKind != JsonValueKind.Object)
                {
                    members.Add(new(null, null));
                    continue;
                }
                var name = Field(c, "name");
                var realm = Nested(c, "realm", "slug") ?? Nested(c, "realm", "name")?.Replace(' ', '-');
                var region = Nested(c, "region", "slug") ?? Field(c, "region") ?? Field(json, "region");
                var anon = string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(realm) ||
                    name.Equals("anonymous", StringComparison.OrdinalIgnoreCase) ||
                    realm.Equals("anonymous", StringComparison.OrdinalIgnoreCase);
                members.Add(new(Field(c, "id"), anon ? null : new(region ?? "", realm!, name!)));
            }
            if (members.Count == 0) throw new JsonException();
            var zone = int.TryParse(Nested(json, "dungeon", "id"), out var zoneId) ? zoneId : Number(json, "zone_id");
            return new Roster(run, [.. members], ReadStamp(json, id, zone));
        }, token);
        if (result.Value != null) await storage.Cache(key, result.Value, token);
        return result.Value;
    }
}
