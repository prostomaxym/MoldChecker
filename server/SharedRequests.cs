namespace MoldChecker;

// Each caller can stop waiting independently. The upstream request belongs to all active callers.
internal sealed class SharedRequests<TKey, TResult> where TKey : notnull
{
    private sealed class Pending
    {
        public readonly CancellationTokenSource Source = new();
        public readonly TaskCompletionSource<TResult> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waiters;
        public Task? Cancellation;
    }

    private readonly object sync = new();
    private readonly Dictionary<TKey, Pending> requests = [];

    public async Task<TResult> Run(TKey key, Func<CancellationToken, Task<TResult>> work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Pending pending;
        bool start;
        lock (sync)
        {
            start = !requests.TryGetValue(key, out pending!);
            if (start) requests.Add(key, pending = new());
            pending.Waiters++;
        }

        if (start) _ = Complete(key, pending, work);
        try
        {
            return await pending.Result.Task.WaitAsync(token);
        }
        finally
        {
            lock (sync)
            {
                if (--pending.Waiters == 0 && Remove(key, pending))
                    pending.Cancellation = pending.Source.CancelAsync();
            }
        }
    }

    // A new request may already own the key if all callers abandoned the old one.
    private bool Remove(TKey key, Pending pending) =>
        requests.TryGetValue(key, out var current) && ReferenceEquals(current, pending) && requests.Remove(key);

    private async Task Complete(TKey key, Pending pending, Func<CancellationToken, Task<TResult>> work)
    {
        try
        {
            TResult result;
            try { result = await work(pending.Source.Token); }
            finally
            {
                Task? cancellation;
                lock (sync)
                {
                    Remove(key, pending);
                    cancellation = pending.Cancellation;
                }
                try { if (cancellation != null) await cancellation; }
                finally { pending.Source.Dispose(); }
            }
            pending.Result.SetResult(result);
        }
        catch (OperationCanceledException ex)
        {
            pending.Result.SetCanceled(ex.CancellationToken);
        }
        catch (Exception ex)
        {
            pending.Result.SetException(ex);
            // All waiters may have left before the operation failed.
            _ = pending.Result.Task.Exception;
        }
    }
}
