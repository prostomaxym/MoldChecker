using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MoldChecker;
using Xunit;

public sealed class ScannerTests
{
    const string Target = "https://raider.io/characters/eu/test/Hero";
    const string Other = "https://raider.io/characters/eu/test/Other";
    const string Run = "https://raider.io/mythic-plus-runs/season-test/";
    static readonly Player Hero = Player.Parse(Target);

    [Fact]
    public void ValidatesAndNormalizes()
    {
        var links = new Links("https://www.raiderio.com/characters/EU/Test/%D0%AF?x=1\n" +
            "http://raider.io/characters/eu/test/я/", Run + "10-foo " + Run + "10");
        var (targets, manual) = links.Validate();
        Assert.Equal("Я", Assert.Single(targets).Name);
        Assert.Equal(10, Assert.Single(manual).Id);
        foreach (var value in new[] { Target.Replace(".io", ".io.evil.test"), Target + "%2F", "text", Other.Replace("eu/", "xx/") })
            Assert.Throws<FormatException>(() => Player.Parse(value));
        Assert.Throws<FormatException>(() => RunId.Parse(Target));
    }

    static WebApplicationFactory<Program> Server(Fixture fixture, string? db = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("MOLDCHECKER_DATA", db ?? Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));
            b.ConfigureServices(s => s.AddHttpClient("raider").ConfigurePrimaryHttpMessageHandler(() => fixture));
        });

    [Fact]
    public async Task SamplesVerifiedRunsAndRetainsOtherRealms()
    {
        var fixture = new Fixture();
        await using var app = Server(fixture);
        var scanner = app.Services.GetRequiredService<Scanner>();
        var report = await scanner.Scan(Hero, [new("season-test", 3),new("season-previous", 1)], (_,_)=>{}, default);
        Assert.Equal(4, report.Discovered);
        Assert.Equal(3, report.Checked);
        Assert.Equal(1, report.Excluded);
        Assert.Equal(2, report.Seasons.Length);
        Assert.Equal(2, report.MatchedPlayers);
        Assert.Equal(3, report.MatchedRuns);
        var hero = Assert.Single(report.Findings, f => f.Player?.Name == "Hero");
        Assert.Equal("other", hero.Player!.Realm);
        Assert.Equal(3, hero.Runs.Length);
        Assert.Contains(report.Findings, f => f.Match && f.Player!.Name == "Єнот");
        Assert.Contains(report.Findings, f => f.State == "missing");
        Assert.Contains(report.Findings, f => f.State == "failed");
        Assert.Contains(report.Findings, f => f.State == "anonymous");
        Assert.DoesNotContain(report.Findings, f => f.Player?.Key == Hero.Key);
    }

    [Fact]
    public async Task CachesSurviveRestartAndFailuresAreRetried()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var fixture = new Fixture();
        await using (var app = Server(fixture, folder))
        {
            var report = await app.Services.GetRequiredService<Scanner>().Scan(Hero, [], (_,_)=>{}, default);
            // The 2.9 script counts two runs but drops the second Hero by name.
            Assert.Equal(2, report.MatchedRuns);
            Assert.Equal(2, report.MatchedPlayers);
            Assert.Equal(3, report.Findings.Count(f => f.State != "ok"));
            var db = app.Services.GetRequiredService<Storage>();
            await db.Save(new(Guid.NewGuid(), [report]));
            await db.Save(new(Guid.NewGuid(), [report with { Partial = true }]));
        }
        var second = new Fixture();
        await using var next = Server(second, folder);
        var store = next.Services.GetRequiredService<Storage>();
        var library = await store.Read();
        Assert.Single(library.Archive);
        Assert.NotNull(library.Partial);
        Assert.NotNull(library.Last);
        await store.Delete("last", null);
        Assert.Single((await store.Read()).Archive);
        await store.Delete("archive", Hero.Key);
        Assert.NotNull((await store.Read()).Partial);
        Assert.Empty((await store.Read()).Archive);
        await next.Services.GetRequiredService<Scanner>().Scan(Hero, [], (_,_)=>{}, default);
        Assert.DoesNotContain(second.Calls, s => s.Contains("run-details") || s.Contains("realm=other"));
        Assert.Contains(second.Calls, s => s.Contains("name=Broken"));
        await using var context = next.Services.GetRequiredService<IDbContextFactory<Database>>().CreateDbContext();
        await context.Entries.Where(e => e.Id.StartsWith("guild:")).ExecuteUpdateAsync(s => s.SetProperty(e=>e.Updated,0L));
        await next.Services.GetRequiredService<Scanner>().Scan(Hero, [], (_,_)=>{}, default);
        Assert.Contains(second.Calls, s => s.Contains("realm=other"));
    }

    [Fact]
    public async Task BatchCacheReadIncludesLaterChunksAndFiltersExpiredGuilds()
    {
        await using var app = Server(new Fixture());
        var store = app.Services.GetRequiredService<Storage>();
        var api = app.Services.GetRequiredService<Raider>();
        var keys = Enumerable.Range(0, 502).Select(i => $"eu|test|player{i}").ToArray();
        var profile = new Profile("Гільдія", [], null, null);
        foreach (var key in new[] { keys[0], keys[500], keys[501] })
            await store.Cache("guild:" + key, profile, default);
        await using var db = app.Services.GetRequiredService<IDbContextFactory<Database>>().CreateDbContext();
        var expired = "guild:" + keys[500];
        await db.Entries.Where(e => e.Id == expired).ExecuteUpdateAsync(s => s.SetProperty(e => e.Updated, 0L));

        var cached = await api.CachedGuilds(keys, default);
        Assert.Equal(new[] { keys[0], keys[501] }, cached.Keys.Order());
        Assert.All(cached.Values, entry => Assert.Equal(profile.Guild, entry.Guild));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionIsolationSnapshotAndStopModes(bool immediate)
    {
        var fixture = new Fixture { Hold = true };
        await using var app = Server(fixture);
        using var client = app.CreateClient();
        using var outsider = app.CreateClient();
        var response = await client.PostAsJsonAsync("/api/scans", new Links(Target + " " + Other, null));
        var job = await response.Content.ReadFromJsonAsync<Snapshot>();
        await fixture.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var status = await client.GetFromJsonAsync<JsonElement>("/api/status");
        Assert.Equal(job!.Id, status.GetProperty("job").GetProperty("id").GetGuid());
        var path = "/api/scans/" + job.Id;
        var stopPath = path + "/stop?now=" + immediate;
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsync(stopPath,null)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await outsider.GetFromJsonAsync<JsonElement>("/api/status")).GetProperty("job").ValueKind);
        (await client.PostAsync(stopPath,null)).EnsureSuccessStatusCode();
        if (!immediate) fixture.Resume.SetResult();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while ((await client.GetAsync(path,timeout.Token)).StatusCode == HttpStatusCode.NotFound)
            await Task.Delay(20, timeout.Token);
        var result = await client.GetFromJsonAsync<Batch>(path);
        Assert.Equal(immediate, Assert.Single(result!.Reports).Partial);
        Assert.DoesNotContain(fixture.Calls, x => x.Contains("name=Other"));
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/library")).StatusCode);
    }

    [Fact]
    public async Task RateLimitBlocksOtherClientsAndWaitCanBeCancelled()
    {
        var fixture = new Fixture { RateLimit = true };
        await using var app = Server(fixture);
        var api = app.Services.GetRequiredService<Raider>();
        using var cancel = new CancellationTokenSource();
        var first = api.Character(Hero, true, cancel.Token);
        await fixture.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(80);
        var second = api.Character(Player.Parse(Other), true, cancel.Token);
        await Task.Delay(100);
        Assert.Single(fixture.Calls);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentLookupsShareRequestsAndCancelIndependently(bool guild)
    {
        var fixture = new Fixture { HoldLookup = true };
        await using var app = Server(fixture);
        var api = app.Services.GetRequiredService<Raider>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var firstToken = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);

        async Task<object?> Lookup(CancellationToken token) => guild
            ? (await api.Character(Hero, false, token)).Value
            : await api.Details(new("season-test", 1), token);

        var first = Lookup(firstToken.Token);
        await fixture.Started.Task.WaitAsync(timeout.Token);
        var second = Lookup(timeout.Token);
        firstToken.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await first.WaitAsync(timeout.Token));
        Assert.False(second.IsCompleted);
        fixture.Resume.SetResult();
        Assert.NotNull(await second);
        Assert.False(fixture.LookupCancelled.Task.IsCompleted);
        Assert.Single(fixture.Calls);
    }

    [Fact]
    public async Task RosterRequestCanRestartAfterItsLastCallerCancels()
    {
        var fixture = new Fixture { HoldLookup = true };
        await using var app = Server(fixture);
        var api = app.Services.GetRequiredService<Raider>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var id = new RunId("season-test", 1);
        var first = api.Details(id, cancel.Token);
        await fixture.Started.Task.WaitAsync(timeout.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await first.WaitAsync(timeout.Token));
        await fixture.LookupCancelled.Task.WaitAsync(timeout.Token);

        var retry = api.Details(id, timeout.Token);
        fixture.Resume.SetResult();
        Assert.NotNull(await retry);
        Assert.Equal(2, fixture.Calls.Count);
    }

    sealed class Fixture : HttpMessageHandler
    {
        public bool Hold, RateLimit, HoldLookup;
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource LookupCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ConcurrentBag<string> Calls = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!.PathAndQuery;
            Calls.Add(url);
            if (HoldLookup)
            {
                Started.TrySetResult();
                try { await Resume.Task.WaitAsync(token); }
                catch (OperationCanceledException)
                {
                    LookupCancelled.TrySetResult();
                    throw;
                }
            }
            if (RateLimit)
            {
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));
                Started.TrySetResult();
                return response;
            }
            static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
            if (url.Contains("run-details"))
            {
                static object Member(int id, string name, string realm = "test") =>
                    new { character = new { id, name, realm = new { slug = realm }, region = new { slug = "eu" } } };
                object[] roster = url.EndsWith("id=3") ? [Member(2,"Hero","other")] :
                    [Member(1,"Hero"),Member(2,"Hero","other"), Member(3,"Єнот"),Member(4,"Hidden"),
                    Member(5,"Broken"),Member(6,"Anonymous")];
                return Ok(new { mythic_level = 15, dungeon = new { name = "Dungeon" }, roster });
            }
            if (url.Contains("mythic_plus_recent_runs"))
            {
                if (Hold)
                {
                    Started.TrySetResult();
                    await Resume.Task.WaitAsync(token);
                }
                return Ok(new { name = "Hero", realm = "Test",
                    mythic_plus_recent_runs = new[] { new { url = Run + "1-test" } },
                    mythic_plus_best_runs = new[] { new { url = Run + "1" } },
                    mythic_plus_previous_weekly_highest_level_runs = new[] { new { url = Run + "2" } } });
            }
            if (url.Contains("Hidden")) return new(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new { message = "Could not find requested character" })
            };
            if (url.Contains("Broken")) return new(HttpStatusCode.BadRequest);
            return Ok(new { name = "Player", guild = new { name = url.Contains("realm=other") ? "Облік" : "Guild" } });
        }
    }
}
