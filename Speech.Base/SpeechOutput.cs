// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Speech.Base;

using Common.Configuration;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Runtime.InteropServices;

/// <summary>Resolves current settings, shares cache misses, falls back locally and owns cancellable announcement playback.</summary>
public sealed partial class SpeechOutput : ISpeechOutput, IAsyncDisposable
{
    private readonly AppSettings _settings;
    private readonly Dictionary<string, ISpeechProvider> _providers;
    private readonly IWavePlayer _player;
    private readonly ILogger<SpeechOutput> _logger;
    private readonly IAudioCache _cache;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SharedSpeechSynthesis _synthesis;
    private readonly PendingSynthesisQueue _pendingQueue;
    private readonly Lock _lifetimeGate = new();
    private readonly Lock _diagnosticGate = new();
    private SpeechDiagnostic? _lastDiagnostic;
    private string? _reportedUnknownProviderId;
    private TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _activeCalls;
    private Task? _shutdownTask;

    /// <summary>Creates one shared output for the host's provider registry, player and cache.</summary>
    public SpeechOutput(AppSettings settings, IEnumerable<ISpeechProvider> providers, IWavePlayer player,
        ILogger<SpeechOutput> logger, IAudioCache cache, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(cache);
        _settings = settings;
        _providers = providers.ToDictionary(provider => provider.Id, StringComparer.Ordinal);
        _player = player;
        _logger = logger;
        _cache = cache;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _synthesis = new SharedSpeechSynthesis(_shutdown.Token);
        _pendingQueue = new PendingSynthesisQueue(_cache, _timeProvider, _shutdown.Token, ReportCacheUnavailable);
        _drained.SetResult();
    }

    /// <summary>Most recent diagnostic entry recorded by this output, or null when none occurred.</summary>
    public SpeechDiagnostic? LastDiagnostic
    {
        get
        {
            lock (_diagnosticGate) { return _lastDiagnostic; }
        }
    }

    /// <summary>Number of unique cache keys awaiting deferred synthesis.</summary>
    public int PendingSynthesisCount => _pendingQueue.Count;

    /// <summary>Raised whenever a fallback, skipped announcement, unknown provider or cache warning is recorded.</summary>
    public event EventHandler<SpeechDiagnosticEventArgs>? DiagnosticRecorded;

    /// <summary>Resolves the current selection, diagnosing unknown or missing IDs.</summary>
    public ISpeechProvider? ResolveProvider()
    {
        var id = _settings.Speech.ProviderId;
        if (!string.IsNullOrWhiteSpace(id) && _providers.TryGetValue(id, out var selected))
        {
            lock (_diagnosticGate) { _reportedUnknownProviderId = null; }
            return selected;
        }
        // Record once per distinct invalid ID so repeated health ticks do not flood the diagnostics.
        var invalidId = id ?? string.Empty;
        bool firstReport;
        lock (_diagnosticGate)
        {
            firstReport = !string.Equals(_reportedUnknownProviderId, invalidId, StringComparison.Ordinal);
            _reportedUnknownProviderId = invalidId;
        }
        if (!firstReport) return _providers.GetValueOrDefault("system-speech");
        UnknownProvider(_logger);
        RecordDiagnostic(SpeechDiagnosticKind.UnknownProvider, id ?? string.Empty, "system-speech",
            "Unknown or missing speech provider ID; selecting system-speech.");
        return _providers.GetValueOrDefault("system-speech");
    }

    /// <inheritdoc />
    public Task<SpeechResult> SpeakAsync(string text, CancellationToken cancellationToken = default) =>
        TrackAsync(token => SpeakCoreAsync(text, token), cancellationToken);

    /// <summary>Returns retained WAV bytes for the Settings size display.</summary>
    public Task<long> GetCacheSizeAsync(CancellationToken cancellationToken = default) =>
        TrackAsync(token => _cache.GetSizeAsync(token), cancellationToken);

    /// <summary>Clears cached audio; older syntheses and pre-clear pending items cannot refill the cleared generation.</summary>
    public async Task ClearCacheAsync(CancellationToken cancellationToken = default) =>
        await TrackAsync(async token =>
        {
            await _cache.ClearAsync(token).ConfigureAwait(false);
            _pendingQueue.RemoveStale(_cache.Generation);
            return true;
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>Cancels and awaits synthesis, pending retries and playback. Shutdown is asynchronous only, so callers cannot skip the wait.</summary>
    public ValueTask DisposeAsync() => new(BeginShutdown());

    private async Task<SpeechResult> SpeakCoreAsync(string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text)) return SpeechResult.Failure(SpeechFailureKind.InvalidRequest, "Speech text is empty.");
        var provider = ResolveProvider();
        if (provider is null) return ReportSkipped(string.Empty, SpeechResult.Failure(SpeechFailureKind.Unavailable, "No speech provider is available."));
        var speech = _settings.Speech;
        if (!TryNormalize(text, out var normalized))
        {
            return ReportSkipped(provider.Id, SpeechResult.Failure(SpeechFailureKind.InvalidRequest, "Speech text contains invalid characters."));
        }
        var request = new SpeechRequest(normalized, speech.VoiceName, speech.Language, speech.Rate, speech.Volume);
        PreparedSpeechSynthesis prepared;
        string key;
        AudioCacheLookup lookup;
        try
        {
            prepared = provider.PrepareSynthesis(request);
            key = SpeechCacheKey.Create(provider.Id, prepared.OptionsFingerprint, request);
            // The generation comes from the same locked lookup, so a clear after it rejects this miss's audio.
            lookup = await ReadCacheAsync(key, cancellationToken).ConfigureAwait(false);
            if (lookup.Audio is { } cached)
            {
                return await PlayAsync(provider.Id, SpeechResult.Success(cached.ToArray()),
                    () => _cache.MarkPlayedAsync(key, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (IsExpectedSpeechException(ex))
        {
            return ReportSkipped(provider.Id, SpeechResult.Failure(SpeechFailureKind.Failed, "Speech synthesis or playback failed."));
        }

        var playbackStarted = false;
        try
        {
            // Playback and storage run inside the shared flight, so an overlapping identical request joins it instead
            // of synthesizing again. Only audio that played successfully enters the cache.
            return await _synthesis.RunAsync(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{lookup.Generation}:{key}"),
                token => SynthesizeSharedAsync(key, prepared, token),
                result =>
                {
                    if (!result.IsSuccess)
                    {
                        return HandlePrimaryFailureAsync(provider, key, lookup.Generation, request, prepared, result, cancellationToken);
                    }
                    playbackStarted = true;
                    return PlayAsync(provider.Id, result, () => result.IsCacheable
                        ? _cache.StoreAsync(key, result.WaveAudio, lookup.Generation, cancellationToken)
                        : Task.CompletedTask, cancellationToken);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (IsExpectedSpeechException(ex))
        {
            var failure = SpeechResult.Failure(SpeechFailureKind.Failed, "Speech synthesis or playback failed.");
            if (playbackStarted) return ReportSkipped(provider.Id, failure);
            return await HandlePrimaryFailureAsync(provider, key, lookup.Generation, request, prepared, failure, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<SpeechResult> HandlePrimaryFailureAsync(
        ISpeechProvider failedProvider,
        string key,
        long generation,
        SpeechRequest request,
        PreparedSpeechSynthesis prepared,
        SpeechResult failure,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (failure.FailureKind == SpeechFailureKind.InvalidRequest)
        {
            return ReportSkipped(failedProvider.Id, failure);
        }

        foreach (var candidate in GetFallbackCandidates(failedProvider.Id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            SpeechCapabilities capabilities;
            try { capabilities = await candidate.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (IsExpectedSpeechException(ex)) { continue; }
            if (!capabilities.IsAvailable) continue;

            SpeechResult fallbackResult;
            try { fallbackResult = await candidate.SynthesizeAsync(request, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (IsExpectedSpeechException(ex)) { continue; }
            if (!fallbackResult.IsSuccess) continue;

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await PlayWaveAsync(fallbackResult.WaveAudio, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (IsExpectedSpeechException(ex))
            {
                return ReportSkipped(failedProvider.Id, SpeechResult.Failure(SpeechFailureKind.Failed, "Speech synthesis or playback failed."));
            }

            cancellationToken.ThrowIfCancellationRequested();
            FallbackUsed(_logger, failedProvider.Id, candidate.Id, failure.Reason);
            RecordDiagnostic(SpeechDiagnosticKind.FallbackUsed, failedProvider.Id, candidate.Id,
                $"Speech provider '{failedProvider.DisplayName}' was unavailable ({failure.Reason}); spoke with '{candidate.DisplayName}'.");
            EnqueueDeferredIfEligible(failedProvider, key, generation, prepared, failure);
            return fallbackResult;
        }

        cancellationToken.ThrowIfCancellationRequested();
        EnqueueDeferredIfEligible(failedProvider, key, generation, prepared, failure);
        return ReportSkipped(failedProvider.Id, failure);
    }

    private void EnqueueDeferredIfEligible(
        ISpeechProvider failedProvider,
        string key,
        long generation,
        PreparedSpeechSynthesis prepared,
        SpeechResult failure)
    {
        if (!failedProvider.IsLocal && failure.FailureKind == SpeechFailureKind.Unavailable && failure.IsTransientFailure)
        {
            _pendingQueue.Enqueue(key, generation, prepared);
        }
    }

    private IEnumerable<ISpeechProvider> GetFallbackCandidates(string failedProviderId)
    {
        // An empty fallback ID is the explicit "None" choice: no fallback at all.
        if (string.IsNullOrWhiteSpace(_settings.Speech.FallbackProviderId)) yield break;
        var seen = new HashSet<string>(StringComparer.Ordinal) { failedProviderId };
        var preferredIds = new[] { _settings.Speech.FallbackProviderId, "piper", "system-speech" };
        foreach (var candidateId in preferredIds)
        {
            if (string.IsNullOrWhiteSpace(candidateId) || !seen.Add(candidateId)) continue;
            if (_providers.TryGetValue(candidateId, out var preferred) && preferred.IsLocal)
            {
                yield return preferred;
            }
        }
        foreach (var provider in _providers.Values)
        {
            if (provider.IsLocal && seen.Add(provider.Id))
            {
                yield return provider;
            }
        }
    }

    private static bool IsExpectedSpeechException(Exception ex) =>
        ex is InvalidOperationException or IOException or ArgumentException or NotSupportedException or Win32Exception or UnauthorizedAccessException or TimeoutException or COMException or HttpRequestException;

    /// <summary>Canonical normalization; user text with an unpaired UTF-16 surrogate cannot be normalized.</summary>
    private static bool TryNormalize(string text, out string normalized)
    {
        try
        {
            normalized = text.Normalize();
            return true;
        }
        catch (ArgumentException)
        {
            normalized = string.Empty;
            return false;
        }
    }

    private async Task<SpeechResult> PlayAsync(string providerId, SpeechResult result, Func<Task> recordPlayback, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!result.IsSuccess) return ReportSkipped(providerId, result);
        var completed = await PlayWaveAsync(result.WaveAudio, cancellationToken).ConfigureAwait(false);
        if (!completed) return result;
        await UseCacheAsync(recordPlayback).ConfigureAwait(false);
        return result;
    }

    private async Task<bool> PlayWaveAsync(ReadOnlyMemory<byte> waveAudio, CancellationToken cancellationToken)
    {
        try
        {
            await _player.PlayAsync(waveAudio, cancellationToken).ConfigureAwait(false);
        }
        catch (WavePlaybackInterruptedException)
        {
            // A newer announcement took over playback: the call still succeeded, but partly heard audio is not
            // recorded as played or stored.
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return true;
    }

    private async Task<SpeechResult> SynthesizeSharedAsync(string key, PreparedSpeechSynthesis prepared, CancellationToken token)
    {
        // Recheck inside the shared flight: another caller may have stored this audio after the first miss.
        var lookup = await ReadCacheAsync(key, token).ConfigureAwait(false);
        if (lookup.Audio is { } audio) return SpeechResult.Success(audio.ToArray());
        var result = await prepared.SynthesizeAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return result;
    }

    private async Task<AudioCacheLookup> ReadCacheAsync(string key, CancellationToken token)
    {
        // Read before the lookup: if it fails, a clear completing meanwhile must still reject this request's audio.
        var generationBefore = _cache.Generation;
        try { return await _cache.TryGetAsync(key, token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportCacheUnavailable();
            return new AudioCacheLookup((ReadOnlyMemory<byte>?)null, generationBefore);
        }
    }

    private async Task UseCacheAsync(Func<Task> operation)
    {
        try { await operation().ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ReportCacheUnavailable(); }
    }

    private void ReportCacheUnavailable()
    {
        CacheUnavailable(_logger);
        RecordDiagnostic(SpeechDiagnosticKind.CacheUnavailable, _settings.Speech.ProviderId, null,
            "Speech cache unavailable; announcement continues without cache storage.");
    }

    /// <summary>Counts the operation for shutdown, which cancels it and waits before dependent services are disposed.</summary>
    private async Task<T> TrackAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeginCall();
        try
        {
            using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            return await operation(call.Token).ConfigureAwait(false);
        }
        finally { EndCall(); }
    }

    private void BeginCall()
    {
        lock (_lifetimeGate)
        {
            ObjectDisposedException.ThrowIf(_shutdownTask is not null, this);
            if (_activeCalls++ == 0) _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private void EndCall()
    {
        lock (_lifetimeGate) { if (--_activeCalls == 0) _drained.TrySetResult(); }
    }

    private Task BeginShutdown()
    {
        lock (_lifetimeGate) { return _shutdownTask ??= StopAsync(_drained.Task); }
    }

    private async Task StopAsync(Task callersDrained)
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);
        await _synthesis.DrainAsync().ConfigureAwait(false);
        await _pendingQueue.DrainAsync().ConfigureAwait(false);
        await callersDrained.ConfigureAwait(false);
        _shutdown.Dispose();
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Unknown or missing speech provider ID; selecting system-speech.")]
    private static partial void UnknownProvider(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Announcement skipped: {FailureKind}. {Reason}")]
    private static partial void AnnouncementSkipped(ILogger logger, SpeechFailureKind? failureKind, string reason);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Speech cache unavailable; announcement continues without cache storage.")]
    private static partial void CacheUnavailable(ILogger logger);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Speech provider {ProviderId} unavailable ({Reason}); speaking with fallback provider {FallbackProviderId}.")]
    private static partial void FallbackUsed(ILogger logger, string providerId, string fallbackProviderId, string reason);

    private SpeechResult ReportSkipped(string providerId, SpeechResult result)
    {
        AnnouncementSkipped(_logger, result.FailureKind, result.Reason);
        RecordDiagnostic(SpeechDiagnosticKind.AnnouncementSkipped, providerId, null,
            $"Announcement skipped: {result.Reason}");
        return result;
    }

    private void RecordDiagnostic(SpeechDiagnosticKind kind, string providerId, string? fallbackProviderId, string message)
    {
        var diagnostic = new SpeechDiagnostic(kind, _timeProvider.GetUtcNow(), providerId, fallbackProviderId, message);
        lock (_diagnosticGate) { _lastDiagnostic = diagnostic; }
        DiagnosticRecorded?.Invoke(this, new SpeechDiagnosticEventArgs(diagnostic));
    }
}
