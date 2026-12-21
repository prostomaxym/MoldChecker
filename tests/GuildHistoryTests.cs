using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MoldChecker;
using Xunit;

public sealed class GuildHistoryTests
{
    const string Target = "https://raider.io/characters/eu/tarren-mill/Qbit";

    private static async Task<ServiceProvider> Create(History fixture)
    {
        var services = new ServiceCollection();
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        services.AddDbContextFactory<Database>(o => o.UseSqlite($"Data Source={path}"));
        services.AddSingleton<Storage>();
        services.AddSingleton(new Mode(true));
        services.AddSingleton<Scanner>();
        Raider.Register(services);
        services.AddHttpClient("raider").ConfigurePrimaryHttpMessageHandler(() => fixture);
        var provider = services.BuildServiceProvider();
        await using var db = provider.GetRequiredService<IDbContextFactory<Database>>().CreateDbContext();
        await db.Database.EnsureCreatedAsync();
        return provider;
    }

    [Fact]
    public async Task DefaultDiscoversAllDungeonsAndLimitedDoesNotReuseFullScan()
    {
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<Links>(
            """{"profiles":"test","runs":""}""", System.Text.Json.JsonSerializerOptions.Web)!.FullHistory);
        var fixture = new History { ProvideCharacterId = true };
        await using var provider = await Create(fixture);
        var scanner = provider.GetRequiredService<Scanner>();
        var target = Player.Parse(Target);
        var report = await scanner.Scan(target, [], (_, _) => {}, default);
        Assert.True(report.FullHistory);
        Assert.Equal(8, fixture.Listings.Distinct().Count());
        Assert.Equal(8, fixture.Listings.Count);
        Assert.Equal(5, report.Discovered);
        Assert.Equal(5, fixture.Rosters.Count);
        Assert.Equal(4, report.MatchedPlayers);
        Assert.Equal(3, report.MatchedRuns);
        Assert.NotNull(report.HistoryWarning);
        Assert.StartsWith("Повна історія · Raider.IO", report.Source);
        var storage = provider.GetRequiredService<Storage>();
        await storage.Save(new(Guid.NewGuid(), [report]));
        var limited = await scanner.Scan(target, [], (_, _) => {}, default, fullHistory: false);
        Assert.False(limited.FullHistory);
        Assert.Equal(2, limited.Checked);
        Assert.Equal(0, limited.MatchedPlayers);
        Assert.Equal(8, fixture.Listings.Count);
        Assert.Equal(5, limited.HistoryIds!.Length);
        await storage.Save(new(Guid.NewGuid(), [limited]));
        fixture.HistoryFailed = true;
        var fallback = await scanner.Scan(target, [], (_, _) => {}, default);
        Assert.Equal(4, fallback.MatchedPlayers);
        Assert.NotNull(fallback.HistoryWarning);
        Assert.Equal(16, fixture.Listings.Count);
    }

    [Fact]
    public async Task WarmFullScanVerifiesTheSameIdsAndFindsNewIdsWithUnchangedTotals()
    {
        var fixture = new History { ProvideCharacterId = true };
        await using var provider = await Create(fixture);
        var scanner = provider.GetRequiredService<Scanner>();
        var target = Player.Parse(Target);
        var cold = await scanner.Scan(target, [], (_, _) => {}, default);
        await provider.GetRequiredService<Storage>().Save(new(Guid.NewGuid(), [cold]));

        fixture.Rosters.Clear();
        var warm = await scanner.Scan(target, [], (_, _) => {}, default);
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, cold.VerifiedIds!);
        Assert.Equal(cold.VerifiedIds!, warm.VerifiedIds!);
        Assert.Equal(cold.Discovered, warm.Discovered);
        Assert.Equal(cold.Checked, warm.Checked);
        Assert.Equal(cold.MatchedRuns, warm.MatchedRuns);
        Assert.Equal(cold.HistoryWarning, warm.HistoryWarning);
        Assert.Empty(fixture.Rosters);

        fixture.ReplaceRun = true;
        var updated = await scanner.Scan(target, [], (_, _) => {}, default);
        Assert.Equal(warm.SeasonTotal, updated.SeasonTotal);
        Assert.Equal(new long[] { 1, 2, 3, 4, 5, 8 }, updated.VerifiedIds!);
        Assert.Equal(6, updated.Discovered);
        Assert.Equal(6, updated.Checked);
        Assert.Equal(8, Assert.Single(fixture.Rosters));
    }

    [Fact]
    public async Task ScansEachDungeonFromOneUrlAndSeparatesHistoryFromRosters()
    {
        var fixture = new History { IncludeSeeds = true };
        await using var provider = await Create(fixture);
        var scanner = provider.GetRequiredService<Scanner>();
        var report = await scanner.Scan(Player.Parse(Target), [], (_, _) => {}, default, fullHistory: false);
        Assert.Equal(236, report.SeasonTotal);
        Assert.Equal(8, fixture.Reviews.Distinct().Count());
        Assert.Equal(8, fixture.Reviews.Count);
        Assert.Equal(8, report.Checked);
        Assert.Equal(8, report.Discovered);
        Assert.All(report.Dungeons!, row =>
        {
            Assert.Equal(1, row.Checked);
            Assert.Equal(0, row.Matched);
            if (row.Dungeon.ZoneId == 9526)
            {
                Assert.True(row.ReviewFailed);
                Assert.Single(row.Runs);
                return;
            }
            Assert.False(row.ReviewFailed);
            Assert.Equal(2, row.Runs.Length);
            Assert.True(row.Runs[0].Verified);
            Assert.Null(row.Runs[1].Ref);
            Assert.False(row.Runs[1].Verified);
        });

        await provider.GetRequiredService<Storage>().Save(new(Guid.NewGuid(), [report]));
        fixture.Later = true;
        var next = await scanner.Scan(Player.Parse(Target), [], (_, _) => {}, default);
        Assert.Equal(3, next.Dungeons!.First().Runs.Length);
        Assert.Equal(236, next.SeasonTotal);
        Assert.Equal(8, next.Checked);
    }

    [Fact]
    public async Task ImportVerifiesRostersAndRetainsCyrillicGuildsOnRescan()
    {
        var fixture = new History();
        await using var provider = await Create(fixture);
        var scanner = provider.GetRequiredService<Scanner>();
        var (targets, manual) = new Links(Target, "#1 #3 #3 #4 #5 #6").Validate();
        var target = Assert.Single(targets);
        var limited = await scanner.Scan(target, [], (_, _) => {}, default);
        Assert.Equal(2, limited.Checked);
        Assert.Equal(236, limited.SeasonTotal);
        Assert.Equal(8, limited.Dungeons!.Length);
        Assert.Equal(2, limited.Dungeons!.Sum(d => d.Checked));
        Assert.Equal(219, limited.Dungeons!.Sum(d => d.Dungeon.Timed));
        Assert.Empty(limited.Findings);

        var report = await scanner.Scan(target, manual, (_, _) => {}, default);
        Assert.Equal(6, report.Discovered);
        Assert.Equal(5, report.Checked);
        Assert.Equal(1, report.Excluded);
        Assert.Equal(3, report.MatchedRuns);
        Assert.Equal(4, report.MatchedPlayers);
        Assert.Equal(3, report.Dungeons!.Sum(d => d.Matched));
        Assert.Equal(1, report.Dungeons!.Single(d => d.Dungeon.Name == "Altar of Fangs").Matched);
        Assert.All(report.Findings, f => Assert.Equal(History.Guilds[f.Player!.Name], f.Guild));
        Assert.Equal(2, report.Findings.Count(f => f.Runs.Single().Level == 20 && f.Runs.Single().Dungeon == "Altar of Fangs"));
        Assert.DoesNotContain(6L, report.VerifiedIds!);
        await provider.GetRequiredService<Storage>().Save(new(Guid.NewGuid(), [report]));
        var rescan = await scanner.Scan(target, [], (_, _) => {}, default);
        Assert.Equal(4, rescan.MatchedPlayers);
        Assert.Equal(5, rescan.Checked);
        fixture.Season = "season-next";
        var next = await scanner.Scan(target, [], (_, _) => {}, default);
        Assert.Equal(2, next.Checked);
        Assert.Empty(next.Findings);
    }

    [Fact]
    public void CachedIdsRequireOneCharacter()
    {
        Assert.Throws<FormatException>(() => new Links(Target + "\n" + Target + "x", "#1").Validate());
        Assert.Throws<FormatException>(() => new Links(Target, "#0").Validate());
    }

    // Synthetic IDs for the screenshot scenario. No guild data is present in the rosters.
    private sealed class History : HttpMessageHandler
    {
        public string Season = "season-mn-2";
        public bool IncludeSeeds, Later, ProvideCharacterId, HistoryFailed, ReplaceRun;
        public readonly System.Collections.Concurrent.ConcurrentBag<int> Listings = [];
        public readonly System.Collections.Concurrent.ConcurrentBag<int> Rosters = [];
        public readonly System.Collections.Concurrent.ConcurrentBag<int> Reviews = [];
        public static readonly Dictionary<string, string> Guilds = new()
        {
            ["Pastelgirl"] = "Погибли при загрузке", ["Angelerio"] = "Блэкбёрд",
            ["Eskaonlypma"] = "Рак Гейминг", ["Eskabigd"] = "Рак Гейминг"
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            static Task<HttpResponseMessage> Ok(object body) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
            var url = request.RequestUri!;
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(url.Query);
            const string completion = "2026-10-10T12:30:00Z";
            if (url.AbsolutePath == "/api/characters/mythic-plus-runs")
            {
                Assert.Equal("raiderio.com", url.Host);
                Assert.Equal("235590277", query["characterId"].ToString());
                Assert.Equal(Season, query["season"].ToString());
                Assert.Equal("scored", query["mode"].ToString());
                Assert.Equal("all", query["date"].ToString());
                var zone = int.Parse(query["dungeonId"].ToString());
                Listings.Add(zone);
                if (HistoryFailed) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                var replacement = ReplaceRun ? 8 : 3;
                int[] ids = zone switch { 16865 => [1, replacement, replacement], 9526 => [4], 9527 => [5], _ => [] };
                return Ok(new { runs = ids.Select(id => (object)new { summary = new { keystone_run_id = id, season = Season } })
                    .Append(new { summary = new { keystone_run_id = 7, season = "season-old" } })
                    .Append(new { summary = new { keystone_run_id = -1 } }) });
            }
            if (url.AbsolutePath.EndsWith("run-review"))
            {
                var zone = int.Parse(query["dungeonId"].ToString());
                Reviews.Add(zone);
                Assert.Equal("Qbit", query["name"].ToString());
                Assert.Equal("20", query["keyLevel"].ToString());
                Assert.Equal("1000000", query["clearTimeMs"].ToString());
                Assert.Equal(DateTimeOffset.Parse(completion), DateTimeOffset.Parse(query["completedAt"].ToString()));
                if (zone == 9526) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
                var older = new { completedAt = Later ? "2026-10-09T09:30:00Z" : "2026-10-01T10:30:00Z",
                    keyLevel = 18, clearTimeMs = 1234567, timed = false };
                return Ok(new { pastRuns = new[] {
                    new { completedAt = completion, keyLevel = 20, clearTimeMs = 1000000, timed = true },
                    older, older
                } });
            }
            if (url.AbsolutePath.EndsWith("profile"))
            {
                var name = query["name"].ToString();
                if (name != "Qbit") return Ok(new { name, guild = new { name = Guilds[name] } });
                Assert.Contains("mythic_plus_alternate_runs:all", query["fields"].ToString());
                var prefix = $"https://raiderio.com/mythic-plus-runs/{Season}/";
                var pool = new[] {16865,16368,9526,16091,14063,9527,16359,16425};
                return Ok(new { name, mythic_plus_recent_runs = IncludeSeeds ? pool.Select(zone => new {
                        zone_id = zone, url = prefix + zone, mythic_level = 20, clear_time_ms = 1000000, completed_at = completion
                    }).Cast<object>().ToArray() : [new { url = prefix + "1" }],
                    mythic_plus_alternate_runs = new[] { new { url = prefix + (IncludeSeeds ? "16865" : "2") } },
                    mythic_plus_dungeon_run_counts = new[] {
                        new { zone_id = 16865, dungeon = "Altar of Fangs", season_runs_total = 31, season_runs_timed = 27 },
                        new { zone_id = 16368, dungeon = "Den of Nalorakk", season_runs_total = 25, season_runs_timed = 24 },
                        new { zone_id = 9526, dungeon = "Kings' Rest", season_runs_total = 28, season_runs_timed = 25 },
                        new { zone_id = 16091, dungeon = "Murder Row", season_runs_total = 42, season_runs_timed = 40 },
                        new { zone_id = 14063, dungeon = "Ruby Life Pools", season_runs_total = 25, season_runs_timed = 24 },
                        new { zone_id = 9527, dungeon = "Temple of Sethraliss", season_runs_total = 29, season_runs_timed = 26 },
                        new { zone_id = 16359, dungeon = "The Blinding Vale", season_runs_total = 24, season_runs_timed = 23 },
                        new { zone_id = 16425, dungeon = "Voidscar Arena", season_runs_total = 32, season_runs_timed = 30 }
                    } });
            }
            Assert.Equal(Season, query["season"].ToString());
            static object Member(string name, string slug = "kazzak") =>
                new { character = new { name, realm = new { slug }, region = new { slug = "eu" } } };
            object me = ProvideCharacterId
                ? new { character = new { id = 235590277, name = "Qbit", realm = new { slug = "tarren-mill" } } }
                : Member("Qbit", "tarren-mill");
            var id = int.Parse(query["id"].ToString());
            Rosters.Add(id);
            object[] roster = id switch {
                3 => [me, Member("Pastelgirl","silvermoon"), Member("Angelerio")],
                4 => [me, Member("Eskaonlypma")],
                5 => [me, Member("Eskabigd")],
                6 => [Member("Qbit"), Member("Pastelgirl","silvermoon")],
                _ => [me]
            };
            return Ok(new { roster, mythic_level = id == 5 ? 16 : 20, dungeon = new {
                name = id switch { 3 or 8 => "Altar of Fangs", 4 => "Kings' Rest", _ => "Temple of Sethraliss" }
            }});
        }
    }
}
