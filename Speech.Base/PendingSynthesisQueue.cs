// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Speech.Base;

using System.ComponentModel;
using System.Runtime.InteropServices;

/// <summary>
/// Retries unavailable syntheses in the background with exponential backoff and writes completed WAVs into
/// <see cref="IAudioCache"/> without audible playback. Duplicate requests for the same cache key are merged.
/// </summary>
internal sealed class PendingSynthesisQueue(
    IAudioCache cache,
    TimeProvider timeProvider,
    CancellationToken shutdownToken,
    Action? onCacheUnavailable = null)
{
    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumBackoff = TimeSpan.FromSeconds(60);
    private readonly IAudioCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PendingEntry> _entries = new(StringComparer.Ordinal);
    private Task _worker = Task.CompletedTask;

    /// <summary>Number of unique cache keys currently awaiting deferred synthesis.</summary>
    public int Count
    {
        get
        {
            lock (_gate) { return _entries.Count; }
        }
    }

    /// <summary>Enqueues or merges a deferred synthesis for <paramref name="key"/> and starts the retry worker if idle.</summary>
    public void Enqueue(string key, long generation, PreparedSpeechSynthesis prepared)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(prepared);
        if (shutdownToken.IsCancellationRequested) return;
        lock (_gate)
        {
            if (shutdownToken.IsCancellationRequested) return;
            if (_entries.TryGetValue(key, out var existing) && existing.Generation > generation) return;
            _entries[key] = new PendingEntry(key, generation, prepared);
            if (_worker.IsCompleted)
            {
                var run = Task.Run(ProcessAsync, CancellationToken.None);
                _worker = run.ContinueWith(static completed => { _ = completed.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    /// <summary>Drops pending items invalidated by a cache clear.</summary>
    public void RemoveStale(long minimumGeneration)
    {
        lock (_gate)
        {
            foreach (var (key, entry) in _entries.ToArray())
            {
                if (entry.Generation < minimumGeneration) _entries.Remove(key);
            }
        }
    }

    /// <summary>Awaits completion of the background retry worker during shutdown.</summary>
    public Task DrainAsync()
    {
        lock (_gate) { return _worker; }
    }

    private async Task ProcessAsync()
    {
        var backoff = InitialBackoff;
        try
        {
            while (!shutdownToken.IsCancellationRequested)
            {
                await Task.Delay(backoff, _timeProvider, shutdownToken).ConfigureAwait(false);
                var snapshot = GetSnapshot();
                if (snapshot.Length == 0) return;
                var anyTransientFailure = false;
                var anySucceeded = false;
                foreach (var entry in snapshot)
                {
                    shutdownToken.ThrowIfCancellationRequested();
                    var outcome = await TrySynthesizeEntryAsync(entry).ConfigureAwait(false);
                    if (outcome == EntryOutcome.Retry) anyTransientFailure = true;
                    else
                    {
                        RemoveIfUnchanged(entry);
                        if (outcome == EntryOutcome.Completed) anySucceeded = true;
                    }
                }
                lock (_gate)
                {
                    if (_entries.Count == 0) return;
                }
                backoff = anySucceeded || !anyTransientFailure
                    ? InitialBackoff
                    : TimeSpan.FromTicks(Math.Min(MaximumBackoff.Ticks, backoff.Ticks * 2));
            }
        }
        catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
        {
            // Shutdown stops background retries cleanly and discards session-only pending entries.
        }
    }

    private PendingEntry[] GetSnapshot()
    {
        lock (_gate) { return [.. _entries.Values]; }
    }

    private void RemoveIfUnchanged(PendingEntry completed)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(completed.Key, out var current) && ReferenceEquals(current, completed))
            {
                _entries.Remove(completed.Key);
            }
        }
    }

    private async Task<EntryOutcome> TrySynthesizeEntryAsync(PendingEntry entry)
    {
        if (entry.Generation != _cache.Generation) return EntryOutcome.Drop;
        try
        {
            var lookup = await _cache.TryGetAsync(entry.Key, shutdownToken).ConfigureAwait(false);
            if (lookup.Generation != entry.Generation || lookup.Audio is not null) return EntryOutcome.Drop;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onCacheUnavailable?.Invoke();
            return EntryOutcome.Retry;
        }

        SpeechResult result;
        try
        {
            result = await entry.Prepared.SynthesizeAsync(shutdownToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException or NotSupportedException or Win32Exception or UnauthorizedAccessException or TimeoutException or COMException or HttpRequestException)
        {
            return EntryOutcome.Retry;
        }

        shutdownToken.ThrowIfCancellationRequested();
        if (result.IsSuccess)
        {
            if (result.IsCacheable)
            {
                try { await _cache.StoreAsync(entry.Key, result.WaveAudio, entry.Generation, shutdownToken).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    onCacheUnavailable?.Invoke();
                    return EntryOutcome.Retry;
                }
            }
            return EntryOutcome.Completed;
        }

        return result.FailureKind == SpeechFailureKind.InvalidRequest ? EntryOutcome.Drop : EntryOutcome.Retry;
    }

    private enum EntryOutcome
    {
        Completed,
        Drop,
        Retry
    }

    private sealed record PendingEntry(string Key, long Generation, PreparedSpeechSynthesis Prepared);
}
