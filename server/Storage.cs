using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace MoldChecker;

public class Database(DbContextOptions<Database> options) : DbContext(options)
{
    public DbSet<Entry> Entries => Set<Entry>();
}

public class Entry
{
    public required string Id { get; set; }
    public required string Json { get; set; }
    public long Updated { get; set; }
}

public class Storage(IDbContextFactory<Database> factory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<T?> Get<T>(string id, CancellationToken token, TimeSpan? lifetime = null)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var item = await db.Entries.FindAsync([id], token);
        if (item == null || (lifetime != null && item.Updated < DateTime.UtcNow.Subtract(lifetime.Value).Ticks))
            return default;
        return JsonSerializer.Deserialize<T>(item.Json, Json);
    }

    public async Task<Dictionary<TKey, T>> GetMany<TKey, T>(IEnumerable<TKey> keys, Func<TKey, string> entryId,
        CancellationToken token, TimeSpan? lifetime = null) where TKey : notnull where T : class
    {
        token.ThrowIfCancellationRequested();
        var byId = keys.Distinct().ToDictionary(entryId);
        var result = new Dictionary<TKey, T>();
        if (byId.Count == 0) return result;

        var cutoff = lifetime == null ? long.MinValue : DateTime.UtcNow.Subtract(lifetime.Value).Ticks;
        await using var db = await factory.CreateDbContextAsync(token);
        foreach (var chunk in byId.Keys.Chunk(500))
        {
            var rows = await db.Entries.Where(row => chunk.Contains(row.Id) && row.Updated >= cutoff)
                .Select(row => new { row.Id, row.Json }).ToArrayAsync(token);
            foreach (var row in rows)
                if (JsonSerializer.Deserialize<T>(row.Json, Json) is { } value)
                    result.Add(byId[row.Id], value);
        }
        return result;
    }

    private static Task Put(Database db, string id, object data, CancellationToken token)
    {
        var json = JsonSerializer.Serialize(data, Json);
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT OR REPLACE INTO Entries (Id, Json, Updated) VALUES ({id}, {json}, {DateTime.UtcNow.Ticks})", token);
    }

    public async Task Cache(string id, object data, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        await Put(db, id, data, token);
    }

    public async Task Save(Batch batch)
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var complete = batch.Reports.Where(r => !r.Partial).ToArray();
        if (complete.Length > 0)
            await Put(db, "last", new Batch(batch.Id, complete), default);
        if (batch.Reports.LastOrDefault() is { Partial: true } partial)
            await Put(db, "partial", new Batch(batch.Id, [partial]), default);
        foreach (var report in complete.Where(r => r.ProfileState == "ok" || r.Checked > 0))
            await Put(db, "archive:" + report.Target.Key, report, default);
        await db.Database.ExecuteSqlRawAsync("""
            DELETE FROM Entries WHERE Id IN (
                SELECT Id FROM Entries WHERE Id LIKE 'archive:%' ORDER BY Updated DESC LIMIT -1 OFFSET 250)
            """);
        await transaction.CommitAsync();
    }

    public async Task<Library> Read()
    {
        await using var db = await factory.CreateDbContextAsync();
        var rows = await db.Entries.Where(e => e.Id.StartsWith("archive:"))
            .OrderByDescending(e => e.Updated).Select(e => e.Json).ToArrayAsync();
        return new(await Get<Batch>("last", default), await Get<Batch>("partial", default),
            rows.Select(s => JsonSerializer.Deserialize<Report>(s, Json)!).ToArray());
    }

    public async Task Delete(string section, string? key)
    {
        await using var db = await factory.CreateDbContextAsync();
        if (section == "archive" && key == null)
            await db.Entries.Where(e => e.Id.StartsWith("archive:")).ExecuteDeleteAsync();
        else if (section is "archive" or "last" or "partial")
        {
            var id = section == "archive" ? "archive:" + key : section;
            await db.Entries.Where(e => e.Id == id).ExecuteDeleteAsync();
        }
    }
}
