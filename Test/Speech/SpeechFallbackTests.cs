// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Speech;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moba.Common.Configuration;
using Moba.Speech.Base;
using Moba.Test.MOBAdisplay;
using Moq;

[TestFixture]
internal static class SpeechFallbackTests
{
    [Test]
    public static async Task UnreachableCloudService_FallsBackToConfiguredLocalProviderAndFillsCacheLaterWithoutReplay()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var clock = new ManualTimeProvider();
            using var cache = new AudioCache(tempDir, () => 1_000_000, clock);
            var settings = new AppSettings();
            settings.Speech.ProviderId = "azure";
            settings.Speech.FallbackProviderId = "piper";

            var cloudAvailable = false;
            var cloudAudio = TestWaveAudio.Create([99]);
            var fallbackAudio = TestWaveAudio.Create([11]);
            var cloudSynthesized = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var azure = new SpeechOutputTests.FakeProvider("azure")
            {
                IsLocal = false,
                Synthesize = (_, _) =>
                {
                    if (!cloudAvailable)
                    {
                        return Task.FromResult(SpeechResult.Failure(SpeechFailureKind.Unavailable, "Azure speech service is unreachable."));
                    }
                    cloudSynthesized.TrySetResult();
                    return Task.FromResult(SpeechResult.Success(cloudAudio));
                }
            };
            var piper = new SpeechOutputTests.FakeProvider("piper")
            {
                Result = SpeechResult.Success(fallbackAudio)
            };
            var system = new SpeechOutputTests.FakeProvider("system-speech");
            var played = new List<byte[]>();
            var player = new Mock<IWavePlayer>();
            player.Setup(value => value.PlayAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
                .Callback((ReadOnlyMemory<byte> audio, CancellationToken _) => played.Add(audio.ToArray()))
                .Returns(Task.CompletedTask);
            var diagnostics = new List<SpeechDiagnostic>();
            var logger = new Mock<ILogger<SpeechOutput>>();
            logger.Setup(value => value.IsEnabled(LogLevel.Warning)).Returns(true);

            var output = new SpeechOutput(settings, (ISpeechProvider[])[azure, piper, system], player.Object, logger.Object, cache, clock);
            output.DiagnosticRecorded += (_, args) => diagnostics.Add(args.Diagnostic);
            await using (output.ConfigureAwait(false))
            {
                var first = await output.SpeakAsync("Next stop Central.").ConfigureAwait(false);
                var cacheSizeAfterFallback = await output.GetCacheSizeAsync().ConfigureAwait(false);

                using (Assert.EnterMultipleScope())
                {
                    Assert.That(first.IsSuccess, Is.True);
                    Assert.That(played, Has.Count.EqualTo(1));
                    Assert.That(played[0], Is.EqualTo(fallbackAudio));
                    Assert.That(piper.Requests, Has.Count.EqualTo(1));
                    Assert.That(system.Requests, Is.Empty);
                    Assert.That(cacheSizeAfterFallback, Is.Zero);
                    Assert.That(output.PendingSynthesisCount, Is.EqualTo(1));
                    Assert.That(output.LastDiagnostic?.Kind, Is.EqualTo(SpeechDiagnosticKind.FallbackUsed));
                    Assert.That(output.LastDiagnostic?.ProviderId, Is.EqualTo("azure"));
                    Assert.That(output.LastDiagnostic?.FallbackProviderId, Is.EqualTo("piper"));
                    Assert.That(diagnostics, Has.Count.EqualTo(1));
                }
                logger.Verify(value => value.Log(LogLevel.Warning, It.Is<EventId>(id => id.Id == 4),
                    It.IsAny<It.IsAnyType>(), null, It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);

                // First retry at +5s still fails -> exponential backoff schedules +10s.
                await WaitForTimerAsync(clock).ConfigureAwait(false);
                clock.Advance(TimeSpan.FromSeconds(5));
                await WaitForRequestCountAsync(azure, 2).ConfigureAwait(false);
                await WaitForTimerAsync(clock).ConfigureAwait(false);
                Assert.That(output.PendingSynthesisCount, Is.EqualTo(1));

                // +5s is not enough for the doubled 10s backoff; +10s triggers synthesis into cache without playback.
                cloudAvailable = true;
                clock.Advance(TimeSpan.FromSeconds(5));
                Assert.That(GetRequestCount(azure), Is.EqualTo(2));
                clock.Advance(TimeSpan.FromSeconds(5));
                await cloudSynthesized.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                await WaitUntilAsync(() => output.PendingSynthesisCount == 0).ConfigureAwait(false);

                using (Assert.EnterMultipleScope())
                {
                    Assert.That(played, Has.Count.EqualTo(1), "Deferred synthesis must never replay audio.");
                    Assert.That(await output.GetCacheSizeAsync().ConfigureAwait(false), Is.EqualTo(cloudAudio.Length));
                }

                // Subsequent announcement plays the cached cloud WAV without calling Azure or Piper again.
                var second = await output.SpeakAsync("Next stop Central.").ConfigureAwait(false);
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(second.IsSuccess, Is.True);
                    Assert.That(played, Has.Count.EqualTo(2));
                    Assert.That(played[1], Is.EqualTo(cloudAudio));
                    Assert.That(azure.Requests, Has.Count.EqualTo(3));
                    Assert.That(piper.Requests, Has.Count.EqualTo(1));
                }
            }
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [TestCase(SpeechFailureKind.Unavailable)]
    [TestCase(SpeechFailureKind.Failed)]
    public static async Task FailingLocalPiper_FallsBackToSystemSpeechWithoutRetryingPiper(SpeechFailureKind failureKind)
    {
        var settings = new AppSettings();
        settings.Speech.ProviderId = "piper";
        settings.Speech.FallbackProviderId = "piper";
        var piper = new SpeechOutputTests.FakeProvider("piper")
        {
            Result = SpeechResult.Failure(failureKind, "Piper did not produce speech audio.")
        };
        var systemAudio = TestWaveAudio.Create([42]);
        var system = new SpeechOutputTests.FakeProvider("system-speech")
        {
            Result = SpeechResult.Success(systemAudio)
        };
        var player = new SpeechOutputTests.FakePlayer();
        var clock = new ManualTimeProvider();
        var output = new SpeechOutput(settings, (ISpeechProvider[])[piper, system], player, NullLogger<SpeechOutput>.Instance, TestSpeechCache.Empty(), clock);
        await using var lifetime = output.ConfigureAwait(false);

        var result = await output.SpeakAsync("Next stop West.").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.WaveAudio.ToArray(), Is.EqualTo(systemAudio));
            Assert.That(piper.Requests, Has.Count.EqualTo(1));
            Assert.That(system.Requests, Has.Count.EqualTo(1));
            Assert.That(player.PlayCount, Is.EqualTo(1));
            Assert.That(output.PendingSynthesisCount, Is.Zero);
            Assert.That(output.LastDiagnostic?.Kind, Is.EqualTo(SpeechDiagnosticKind.FallbackUsed));
            Assert.That(output.LastDiagnostic?.FallbackProviderId, Is.EqualTo("system-speech"));
        }
    }

    [Test]
    public static async Task FallbackSelection_HonorsConfiguredFallbackAndSkipsUnavailableLocalProviders()
    {
        var settings = new AppSettings();
        settings.Speech.ProviderId = "azure";
        settings.Speech.FallbackProviderId = "system-speech";
        var azure = new SpeechOutputTests.FakeProvider("azure")
        {
            IsLocal = false,
            Result = SpeechResult.Failure(SpeechFailureKind.Unavailable, "Offline.")
        };
        var piper = new SpeechOutputTests.FakeProvider("piper");
        var system = new SpeechOutputTests.FakeProvider("system-speech");
        var player = new SpeechOutputTests.FakePlayer();
        var clock = new ManualTimeProvider();
        var output = new SpeechOutput(settings, (ISpeechProvider[])[azure, piper, system], player, NullLogger<SpeechOutput>.Instance, TestSpeechCache.Empty(), clock);
        await using var lifetime = output.ConfigureAwait(false);

        await output.SpeakAsync("Prefer System Speech").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(system.Requests, Has.Count.EqualTo(1));
            Assert.That(piper.Requests, Is.Empty);
        }

        // When configured fallback is unavailable, fall through to Piper if available, then System Speech.
        settings.Speech.FallbackProviderId = "piper";
        var unavailablePiper = new SpeechOutputTests.FakeProvider("piper")
        {
            Capabilities = new SpeechCapabilities([], true, true, false, "Piper model missing.")
        };
        var systemFallback = new SpeechOutputTests.FakeProvider("system-speech");
        var secondOutput = new SpeechOutput(settings, (ISpeechProvider[])[azure, unavailablePiper, systemFallback],
            player, NullLogger<SpeechOutput>.Instance, TestSpeechCache.Empty(), clock);
        await using var secondLifetime = secondOutput.ConfigureAwait(false);

        await secondOutput.SpeakAsync("Piper unconfigured").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(unavailablePiper.Requests, Is.Empty);
            Assert.That(systemFallback.Requests, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public static async Task PendingMergesDuplicateKeys_AndClearCacheDropsStalePendingEntries()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var clock = new ManualTimeProvider();
            using var cache = new AudioCache(tempDir, () => 1_000_000, clock);
            var settings = new AppSettings();
            settings.Speech.ProviderId = "azure";
            var cloudOnline = false;
            var azure = new SpeechOutputTests.FakeProvider("azure")
            {
                IsLocal = false,
                Synthesize = (_, _) => Task.FromResult(cloudOnline
                    ? SpeechResult.Success(TestWaveAudio.Create([7]))
                    : SpeechResult.Failure(SpeechFailureKind.Unavailable, "Offline."))
            };
            var system = new SpeechOutputTests.FakeProvider("system-speech");
            var output = new SpeechOutput(settings, (ISpeechProvider[])[azure, system], new SpeechOutputTests.FakePlayer(),
                NullLogger<SpeechOutput>.Instance, cache, clock);
            await using var lifetime = output.ConfigureAwait(false);

            await output.SpeakAsync("Duplicate announcement").ConfigureAwait(false);
            await output.SpeakAsync("Duplicate announcement").ConfigureAwait(false);
            Assert.That(output.PendingSynthesisCount, Is.EqualTo(1));

            await output.ClearCacheAsync().ConfigureAwait(false);
            Assert.That(output.PendingSynthesisCount, Is.Zero);

            cloudOnline = true;
            await WaitForTimerAsync(clock).ConfigureAwait(false);
            clock.Advance(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() => clock.ScheduledTimerCount == 0).ConfigureAwait(false);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(GetRequestCount(azure), Is.EqualTo(2), "Cleared pre-generation pending item must not synthesize.");
                Assert.That(await output.GetCacheSizeAsync().ConfigureAwait(false), Is.Zero);
            }
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test]
    public static async Task OneCancelledWaiterDoesNotStopSharedFallback_AndAllCancelledWaitersStartNoFallbackOrQueue()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var clock = new ManualTimeProvider();
            using var cache = new AudioCache(tempDir, () => 1_000_000, clock);
            var settings = new AppSettings();
            settings.Speech.ProviderId = "azure";

            var primaryStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releasePrimary = new TaskCompletionSource<SpeechResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var azure = new SpeechOutputTests.FakeProvider("azure")
            {
                IsLocal = false,
                Synthesize = async (_, token) =>
                {
                    primaryStarted.TrySetResult(token);
                    return await releasePrimary.Task.WaitAsync(token).ConfigureAwait(false);
                }
            };
            var system = new SpeechOutputTests.FakeProvider("system-speech");
            var player = new SpeechOutputTests.FakePlayer();
            var output = new SpeechOutput(settings, (ISpeechProvider[])[azure, system], player,
                NullLogger<SpeechOutput>.Instance, cache, clock);
            await using var lifetime = output.ConfigureAwait(false);

            using var cancelledCaller = new CancellationTokenSource();
            var firstCall = output.SpeakAsync("Shared miss", cancelledCaller.Token);
            var secondCall = output.SpeakAsync("Shared miss");
            _ = await primaryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

            await cancelledCaller.CancelAsync().ConfigureAwait(false);
            await Assert.CatchAsync<OperationCanceledException>(() => firstCall.WaitAsync(TimeSpan.FromSeconds(5))).ConfigureAwait(false);

            releasePrimary.SetResult(SpeechResult.Failure(SpeechFailureKind.Unavailable, "Cloud down."));
            var activeResult = await secondCall.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(activeResult.IsSuccess, Is.True);
                Assert.That(azure.Requests, Has.Count.EqualTo(1));
                Assert.That(system.Requests, Has.Count.EqualTo(1));
                Assert.That(player.PlayCount, Is.EqualTo(1));
                Assert.That(output.PendingSynthesisCount, Is.EqualTo(1));
            }

            // Now test ALL waiters cancelling on a new text: neither fallback nor pending synthesis may start.
            var allCancelStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var neverCompletes = new TaskCompletionSource<SpeechResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancellingAzure = new SpeechOutputTests.FakeProvider("azure")
            {
                IsLocal = false,
                Synthesize = async (_, token) =>
                {
                    allCancelStarted.TrySetResult(token);
                    return await neverCompletes.Task.WaitAsync(token).ConfigureAwait(false);
                }
            };
            var cleanSystem = new SpeechOutputTests.FakeProvider("system-speech");
            var cleanPlayer = new SpeechOutputTests.FakePlayer();
            var secondOutput = new SpeechOutput(settings, (ISpeechProvider[])[cancellingAzure, cleanSystem], cleanPlayer,
                NullLogger<SpeechOutput>.Instance, TestSpeechCache.Empty(), clock);
            await using var secondLifetime = secondOutput.ConfigureAwait(false);

            using var callerA = new CancellationTokenSource();
            using var callerB = new CancellationTokenSource();
            var waitA = secondOutput.SpeakAsync("Cancelled by all", callerA.Token);
            var waitB = secondOutput.SpeakAsync("Cancelled by all", callerB.Token);
            var sharedToken = await allCancelStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

            await callerA.CancelAsync().ConfigureAwait(false);
            await callerB.CancelAsync().ConfigureAwait(false);
            await Assert.CatchAsync<OperationCanceledException>(() => waitA.WaitAsync(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
            await Assert.CatchAsync<OperationCanceledException>(() => waitB.WaitAsync(TimeSpan.FromSeconds(5))).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(sharedToken.IsCancellationRequested, Is.True);
                Assert.That(cleanSystem.Requests, Is.Empty);
                Assert.That(cleanPlayer.PlayCount, Is.Zero);
                Assert.That(secondOutput.PendingSynthesisCount, Is.Zero);
            }
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test]
    public static async Task CancellationDuringFallbackPlayback_DoesNotQueueDeferredSynthesis()
    {
        var settings = new AppSettings();
        settings.Speech.ProviderId = "azure";
        var azure = new SpeechOutputTests.FakeProvider("azure")
        {
            IsLocal = false,
            Result = SpeechResult.Failure(SpeechFailureKind.Unavailable, "Offline.")
        };
        var system = new SpeechOutputTests.FakeProvider("system-speech");
        using var cancellation = new CancellationTokenSource();
        var player = new Mock<IWavePlayer>();
        player.Setup(value => value.PlayAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .Returns(async (ReadOnlyMemory<byte> _, CancellationToken token) =>
            {
                await cancellation.CancelAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            });
        var output = new SpeechOutput(settings, (ISpeechProvider[])[azure, system], player.Object,
            NullLogger<SpeechOutput>.Instance, TestSpeechCache.Empty(), new ManualTimeProvider());
        await using var lifetime = output.ConfigureAwait(false);

        await Assert.CatchAsync<OperationCanceledException>(() => output.SpeakAsync("Cancel fallback", cancellation.Token))
            .ConfigureAwait(false);
        Assert.That(output.PendingSynthesisCount, Is.Zero);
    }

    [TestCase(SpeechFailureKind.Unavailable, false)]
    [TestCase(SpeechFailureKind.Failed, false)]
    public static async Task NonTransientFailure_DoesNotEnqueueDeferredSynthesis(SpeechFailureKind kind, bool isTransient)
    {
        var settings = new AppSettings();
        settings.Speech.ProviderId = "azure";
        var azure = new SpeechOutputTests.FakeProvider("azure")
        {
            IsLocal = false,
            Result = SpeechResult.Failure(kind, "Non-transient failure.", isTransient)
        };
        var system = new SpeechOutputTests.FakeProvider("system-speech");
        var output = new SpeechOutput(settings, (ISpeechProvider[])[azure, system], new SpeechOutputTests.FakePlayer(),
            NullLogger<SpeechOutput>.Instance, TestSpeechCache.Empty(), new ManualTimeProvider());
        await using var lifetime = output.ConfigureAwait(false);

        var result = await output.SpeakAsync("Do not retry auth failure").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(output.PendingSynthesisCount, Is.Zero);
        }
    }

    [Test]
    public static async Task PendingQueue_DropsAfterMaxAttemptsBoundsCapacityAndRestartsAfterDrain()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var clock = new ManualTimeProvider();
            using var cache = new AudioCache(tempDir, () => 1_000_000, clock);
            var settings = new AppSettings();
            settings.Speech.ProviderId = "azure";

            var cloudAvailable = false;
            var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var azure = new SpeechOutputTests.FakeProvider("azure")
            {
                IsLocal = false,
                Synthesize = (_, _) =>
                {
                    if (!cloudAvailable)
                    {
                        return Task.FromResult(SpeechResult.Failure(SpeechFailureKind.Unavailable, "Offline."));
                    }
                    recovered.TrySetResult();
                    return Task.FromResult(SpeechResult.Success(TestWaveAudio.Create([88])));
                }
            };
            var system = new SpeechOutputTests.FakeProvider("system-speech");
            var output = new SpeechOutput(settings, (ISpeechProvider[])[azure, system], new SpeechOutputTests.FakePlayer(),
                NullLogger<SpeechOutput>.Instance, cache, clock);
            await using var lifetime = output.ConfigureAwait(false);

            // Exhaust all 10 retry attempts for one transient failure until the worker drains cleanly.
            await output.SpeakAsync("Drop after ten retries").ConfigureAwait(false);
            Assert.That(output.PendingSynthesisCount, Is.EqualTo(1));
            for (var attempt = 0; attempt < 10; attempt++)
            {
                await WaitForTimerAsync(clock).ConfigureAwait(false);
                clock.Advance(TimeSpan.FromSeconds(60));
            }
            await WaitUntilAsync(() => output.PendingSynthesisCount == 0 && clock.ScheduledTimerCount == 0).ConfigureAwait(false);

            // Enqueue again after the worker stopped to prove restart reliability, and verify capacity bound (>64).
            for (var index = 0; index < 70; index++)
            {
                await output.SpeakAsync($"Bounded item {index}").ConfigureAwait(false);
            }
            Assert.That(output.PendingSynthesisCount, Is.EqualTo(64));

            cloudAvailable = true;
            await WaitForTimerAsync(clock).ConfigureAwait(false);
            clock.Advance(TimeSpan.FromSeconds(5));
            await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await WaitUntilAsync(() => output.PendingSynthesisCount == 0).ConfigureAwait(false);
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test]
    public static void NullSpeechCredentialStore_ValidatesProviderIdAndReturnsEmpty()
    {
        var store = new NullSpeechCredentialStore();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(store.GetSecret("azure"), Is.Empty);
            Assert.DoesNotThrow(() => store.SetSecret("azure", "ignored"));
            Assert.DoesNotThrow(() => store.DeleteSecret("azure"));
            Assert.Throws<ArgumentException>(() => store.GetSecret(" "));
            Assert.Throws<ArgumentException>(() => store.SetSecret("", "secret"));
            Assert.Throws<ArgumentException>(() => store.DeleteSecret(""));
        }
    }

    private static string CreateTempDirectory() =>
        Path.Combine(Path.GetTempPath(), "mobaflow-fallback-tests-" + Guid.NewGuid().ToString("N"));

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    private static async Task WaitForTimerAsync(ManualTimeProvider clock) =>
        await WaitUntilAsync(() => clock.ScheduledTimerCount > 0).ConfigureAwait(false);

    private static int GetRequestCount(SpeechOutputTests.FakeProvider provider)
    {
        lock (provider.Requests) { return provider.Requests.Count; }
    }

    private static async Task WaitForRequestCountAsync(SpeechOutputTests.FakeProvider provider, int count) =>
        await WaitUntilAsync(() => GetRequestCount(provider) >= count).ConfigureAwait(false);

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting for asynchronous condition.");
            await Task.Delay(10).ConfigureAwait(false);
        }
    }
}
