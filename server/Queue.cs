using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;

namespace MoldChecker;

public record Mode(bool Desktop);
public record Snapshot(Guid Id, Player[] Targets, int Index, int Percent, string Message,
    string State, bool Stopping, int Revision);

public class Job(string owner, Player[] targets, RunId[] manual, Dictionary<string, SavedRuns>? previous,
    bool fullHistory)
{
    public readonly bool FullHistory = fullHistory;
    public readonly string Owner = owner;
    public readonly RunId[] Manual = manual;
    public SavedRuns? Previous(Player target) => previous?.GetValueOrDefault(target.Key);
    public readonly CancellationTokenSource Abort = new();
    public readonly List<Report> Reports = [];
    public Snapshot Status { get; private set; } = new(Guid.NewGuid(), targets, 0, 0, "У черзі", "queued", false, 0);
    public DateTime Finished { get; private set; } = DateTime.MaxValue;
    public bool Active => Status.State is "queued" or "running";

    public void Update(Snapshot value)
    {
        Status = value with { Revision = Status.Revision + 1 };
        if (!Active) Finished = DateTime.UtcNow;
    }
}

public class ProgressHub : Hub
{
    public override Task OnConnectedAsync() =>
        Groups.AddToGroupAsync(Context.ConnectionId, (string)Context.GetHttpContext()!.Items["owner"]!);
}

public class Jobs(Scanner scanner, Storage storage, Mode mode, IHubContext<ProgressHub> hub,
    ILogger<Jobs> logger) : BackgroundService
{
    private readonly Dictionary<string, Job> jobs = [];
    private readonly Channel<Job> queue = Channel.CreateBounded<Job>(32);

    public Snapshot? Enqueue(string owner, Links links)
    {
        var (targets, manual) = links.Validate();
        lock (jobs)
        {
            foreach (var key in jobs.Where(kv => kv.Value.Finished < DateTime.UtcNow.AddHours(-1))
                .Select(kv => kv.Key).ToArray()) jobs.Remove(key);
            if (jobs.TryGetValue(owner, out var previous) && previous.Active) return null;
            var job = new Job(owner, targets, manual, mode.Desktop ? null : links.Previous, links.FullHistory);
            if (!queue.Writer.TryWrite(job)) return null;
            jobs[owner] = job;
            return job.Status;
        }
    }

    public Snapshot? Status(string owner)
    {
        lock (jobs) return jobs.GetValueOrDefault(owner)?.Status;
    }

    public Batch? Result(string owner, Guid id)
    {
        lock (jobs)
            return jobs.TryGetValue(owner, out var job) && job.Status.Id == id && !job.Active
                ? new(id, [.. job.Reports]) : null;
    }

    public Snapshot? Stop(string owner, Guid id, bool now)
    {
        lock (jobs)
        {
            if (!jobs.TryGetValue(owner, out var job) || job.Status.Id != id || !job.Active) return null;
            job.Update(job.Status with { Stopping = true });
            if (now) job.Abort.Cancel();
            return job.Status;
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Worker(stoppingToken)));

    private async Task Worker(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.Reader.ReadAllAsync(stoppingToken))
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, job.Abort.Token);
            void Notify() => _ = hub.Clients.Group(job.Owner).SendAsync("progress", job.Status);
            try
            {
                var targets = job.Status.Targets;
                for (int i = 0; i < targets.Length; i++)
                {
                    lock (jobs)
                    {
                        if (job.Status.Stopping || linked.IsCancellationRequested) break;
                        job.Update(job.Status with { Index = i, Percent = 0, State = "running" });
                    }
                    job.Reports.Add(await scanner.Scan(targets[i], job.Manual, (pct, message) =>
                    {
                        lock (jobs)
                        {
                            job.Update(job.Status with { Percent = pct, Message = message });
                            Notify();
                        }
                    }, linked.Token, job.Previous(targets[i]), job.FullHistory));
                }
                if (mode.Desktop && job.Reports.Count > 0)
                    await storage.Save(new(job.Status.Id, [.. job.Reports]));
                lock (jobs)
                {
                    var stop = job.Status.Stopping || linked.IsCancellationRequested;
                    job.Update(job.Status with { State = stop ? "stopped" : "done",
                        Percent = stop ? job.Status.Percent : 100, Message = stop ? "Сканування зупинено" : "Сканування завершено" });
                }
            }
            catch (Exception e)
            {
                logger.LogError(e, "Scan failed");
                lock (jobs) job.Update(job.Status with { State = "error", Message = "Не вдалося завершити перевірку" });
            }
            Notify();
        }
    }
}
