#if WINDOWS
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Speech;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moba.Common.Configuration;
using Moba.Speech.Azure;
using Moba.Speech.Base;
using System.ComponentModel;
using System.Net;
using System.Xml.Linq;

[TestFixture]
internal static partial class AzureSpeechProviderTests
{
    [Test]
    public static async Task SynthesizeAsync_SendsRestSsmlRequestAndReturnsRiffWaveAudio()
    {
        var settings = new AppSettings();
        settings.Speech.Azure.Region = "GermanyWestCentral";
        settings.Speech.VoiceName = "de_DE-thorsten-medium"; // Stale Piper voice falls back to Azure default.
        var store = new InMemoryCredentialStore();
        store.SetSecret("azure", "unit-test-placeholder-value");

        var expectedWave = TestWaveAudio.Create([321, -321]);
        Uri? capturedUri = null;
        string? capturedFormat = null;
        string? capturedKeyHeader = null;
        string? capturedUserAgent = null;
        string? capturedMediaType = null;
        string? capturedSsml = null;

        using var handler = new FakeHttpMessageHandler(async (request, token) =>
        {
            capturedUri = request.RequestUri;
            capturedFormat = request.Headers.GetValues("X-Microsoft-OutputFormat").Single();
            capturedKeyHeader = request.Headers.GetValues("Ocp-Apim-Subscription-Key").Single();
            capturedUserAgent = request.Headers.UserAgent.ToString();
            capturedMediaType = request.Content!.Headers.ContentType?.MediaType;
            capturedSsml = await request.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(expectedWave)
            };
        });
        using var httpClient = new HttpClient(handler);
        var provider = new AzureSpeechProvider(settings, store, httpClient, NullLogger<AzureSpeechProvider>.Instance);

        var result = await provider.SynthesizeAsync(
            new SpeechRequest("Frankfurt (Main) Hbf & Süd <Gleis 3>", settings.Speech.VoiceName, string.Empty, -2, 85))
            .ConfigureAwait(false);

        var document = XDocument.Parse(capturedSsml!);
        XNamespace ns = "http://www.w3.org/2001/10/synthesis";
        var voiceElement = document.Root!.Element(ns + "voice")!;
        var prosodyElement = voiceElement.Element(ns + "prosody")!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.WaveAudio.ToArray(), Is.EqualTo(expectedWave));
            Assert.That(capturedUri, Is.EqualTo(new Uri("https://germanywestcentral.tts.speech.microsoft.com/cognitiveservices/v1")));
            Assert.That(capturedFormat, Is.EqualTo(AzureSpeechProvider.OutputFormat));
            Assert.That(capturedKeyHeader, Is.EqualTo("unit-test-placeholder-value"));
            Assert.That(capturedUserAgent, Does.Contain("MOBAflow"));
            Assert.That(capturedMediaType, Is.EqualTo("application/ssml+xml"));
            Assert.That(voiceElement.Attribute("name")?.Value, Is.EqualTo(AzureSpeechProvider.DefaultGermanVoice));
            Assert.That(prosodyElement.Attribute("rate")?.Value, Is.EqualTo("-20%"));
            Assert.That(prosodyElement.Attribute("volume")?.Value, Is.EqualTo("85"));
            Assert.That(prosodyElement.Value, Is.EqualTo("Frankfurt (Main) Hbf & Süd <Gleis 3>"));
        }
    }

    [Test]
    public static async Task CapabilitiesAndVoiceSelection_ReflectRegionKeyAndLanguage()
    {
        var settings = new AppSettings();
        var store = new InMemoryCredentialStore();
        using var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(TestWaveAudio.Create([10]))
            }));
        using var httpClient = new HttpClient(handler);
        var provider = new AzureSpeechProvider(settings, store, httpClient, NullLogger<AzureSpeechProvider>.Instance);

        var missingRegion = await provider.GetCapabilitiesAsync().ConfigureAwait(false);
        settings.Speech.Azure.Region = "bad/region?query=1";
        var invalidRegion = await provider.GetCapabilitiesAsync().ConfigureAwait(false);
        var invalidRegionSynthesis = await provider.SynthesizeAsync(new SpeechRequest("Test", "", "", 0, 90)).ConfigureAwait(false);

        settings.Speech.Azure.Region = "westeurope";
        var missingKey = await provider.GetCapabilitiesAsync().ConfigureAwait(false);
        store.SetSecret("azure", "configured-value");
        var ready = await provider.GetCapabilitiesAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(provider.Id, Is.EqualTo("azure"));
            Assert.That(provider.IsLocal, Is.False);
            Assert.That(missingRegion.IsAvailable, Is.False);
            Assert.That(missingRegion.Voices, Has.Some.Matches<SpeechVoice>(v => v is not null && v.Name == "de-DE-KatjaNeural"));
            Assert.That(invalidRegion.IsAvailable, Is.False);
            Assert.That(invalidRegionSynthesis.FailureKind, Is.EqualTo(SpeechFailureKind.InvalidRequest));
            Assert.That(missingKey.IsAvailable, Is.False);
            Assert.That(ready.IsAvailable, Is.True);
            Assert.That(ready.SupportsRate, Is.True);
            Assert.That(ready.SupportsVolume, Is.True);
            Assert.That(ready.Reason, Is.Empty);
        }
    }

    [TestCase(HttpStatusCode.Unauthorized, SpeechFailureKind.Unavailable)]
    [TestCase(HttpStatusCode.Forbidden, SpeechFailureKind.Unavailable)]
    [TestCase(HttpStatusCode.TooManyRequests, SpeechFailureKind.Unavailable)]
    [TestCase(HttpStatusCode.ServiceUnavailable, SpeechFailureKind.Unavailable)]
    [TestCase(HttpStatusCode.BadRequest, SpeechFailureKind.Failed)]
    public static async Task HttpErrorsNetworkFailuresAndNonWaveBodies_ReturnSafeStructuredFailures(
        HttpStatusCode statusCode,
        SpeechFailureKind expectedKind)
    {
        var settings = new AppSettings();
        settings.Speech.Azure.Region = "westeurope";
        var store = new InMemoryCredentialStore();
        store.SetSecret("azure", "configured-value");

        using var statusHandler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent("upstream internal detail")
            }));
        using var statusClient = new HttpClient(statusHandler);
        var statusProvider = new AzureSpeechProvider(settings, store, statusClient, NullLogger<AzureSpeechProvider>.Instance);
        var statusResult = await statusProvider.SynthesizeAsync(new SpeechRequest("Test", "", "en-US", 2, 90)).ConfigureAwait(false);

        using var networkHandler = new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("socket detail"));
        using var networkClient = new HttpClient(networkHandler);
        var networkProvider = new AzureSpeechProvider(settings, store, networkClient, NullLogger<AzureSpeechProvider>.Instance);
        var networkResult = await networkProvider.SynthesizeAsync(new SpeechRequest("Test", "", "", 0, 90)).ConfigureAwait(false);

        using var invalidWaveHandler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>captive portal</html>")
            }));
        using var invalidWaveClient = new HttpClient(invalidWaveHandler);
        var invalidWaveProvider = new AzureSpeechProvider(settings, store, invalidWaveClient, NullLogger<AzureSpeechProvider>.Instance);
        var invalidWaveResult = await invalidWaveProvider.SynthesizeAsync(new SpeechRequest("Test", "", "", 0, 90)).ConfigureAwait(false);

        using var timeoutHandler = new FakeHttpMessageHandler((_, _) => throw new TaskCanceledException("HTTP timeout"));
        using var timeoutClient = new HttpClient(timeoutHandler);
        var timeoutProvider = new AzureSpeechProvider(settings, store, timeoutClient, NullLogger<AzureSpeechProvider>.Instance);
        var timeoutResult = await timeoutProvider.SynthesizeAsync(new SpeechRequest("Test", "", "", 0, 90)).ConfigureAwait(false);

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert.CatchAsync<OperationCanceledException>(() =>
            statusProvider.SynthesizeAsync(new SpeechRequest("Test", "", "", 0, 90), cancellation.Token)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(statusResult.FailureKind, Is.EqualTo(expectedKind));
            Assert.That(statusResult.IsTransientFailure, Is.EqualTo(expectedKind == SpeechFailureKind.Unavailable && statusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)));
            Assert.That(statusResult.Reason, Does.Not.Contain("upstream internal detail"));
            Assert.That(networkResult.FailureKind, Is.EqualTo(SpeechFailureKind.Unavailable));
            Assert.That(networkResult.IsTransientFailure, Is.True);
            Assert.That(networkResult.Reason, Does.Not.Contain("socket detail"));
            Assert.That(invalidWaveResult.FailureKind, Is.EqualTo(SpeechFailureKind.Unavailable));
            Assert.That(timeoutResult.FailureKind, Is.EqualTo(SpeechFailureKind.Unavailable));
            Assert.That(timeoutResult.IsTransientFailure, Is.True);
        }
    }

    [Test]
    public static async Task SecretKey_NeverReachesLogsDiagnosticsFingerprintsOrCacheFiles()
    {
        const string sentinelSecret = "SENTINEL-CREDENTIAL-DO-NOT-LEAK-739182";
        var cacheDir = Path.Combine(Path.GetTempPath(), "mobaflow-azure-secret-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var cache = new AudioCache(cacheDir, () => 1_000_000, TimeProvider.System);
            var settings = new AppSettings();
            settings.Speech.ProviderId = "azure";
            settings.Speech.Azure.Region = "germanywestcentral";
            var store = new InMemoryCredentialStore();
            store.SetSecret("azure", sentinelSecret);

            var failFirst = true;
            using var handler = new FakeHttpMessageHandler((_, _) =>
            {
                if (failFirst)
                {
                    failFirst = false;
                    // Even if an upstream proxy echoes the secret in an error body, MOBAflow must never surface or log it.
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        Content = new StringContent("Rejected key: " + sentinelSecret)
                    });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(TestWaveAudio.Create([55]))
                });
            });
            using var httpClient = new HttpClient(handler);
            using var logSink = new CapturingLoggerProvider();
            using var loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logSink));
            var azure = new AzureSpeechProvider(settings, store, httpClient, loggerFactory.CreateLogger<AzureSpeechProvider>());
            var system = new SpeechOutputTests.FakeProvider("system-speech");
            var output = new SpeechOutput(settings, (ISpeechProvider[])[azure, system], new SpeechOutputTests.FakePlayer(),
                loggerFactory.CreateLogger<SpeechOutput>(), cache);
            var recordedDiagnostics = new List<SpeechDiagnostic>();
            output.DiagnosticRecorded += (_, args) => recordedDiagnostics.Add(args.Diagnostic);

            await using (output.ConfigureAwait(false))
            {
                var request = new SpeechRequest("Next stop Central.", "de-DE-ConradNeural", "de-DE", 0, 90);
                var prepared = azure.PrepareSynthesis(request);
                var cacheKey = SpeechCacheKey.Create(azure.Id, prepared.OptionsFingerprint, request);
                var capabilities = await azure.GetCapabilitiesAsync().ConfigureAwait(false);

                // First call: 401 -> fallback + diagnostic; second call: 200 -> cached on disk.
                var fallbackCall = await output.SpeakAsync("Next stop Central.").ConfigureAwait(false);
                var successCall = await output.SpeakAsync("Next stop Central.").ConfigureAwait(false);

                var filesOnDisk = Directory.GetFiles(cacheDir, "*", SearchOption.AllDirectories);
                var indexText = await File.ReadAllTextAsync(Path.Combine(cacheDir, "index.json")).ConfigureAwait(false);

                using (Assert.EnterMultipleScope())
                {
                    Assert.That(fallbackCall.IsSuccess, Is.True);
                    Assert.That(successCall.IsSuccess, Is.True);
                    Assert.That(prepared.OptionsFingerprint, Does.Not.Contain(sentinelSecret).IgnoreCase);
                    Assert.That(cacheKey, Does.Not.Contain(sentinelSecret).IgnoreCase);
                    Assert.That(capabilities.Reason, Does.Not.Contain(sentinelSecret).IgnoreCase);
                    Assert.That(logSink.Messages, Has.None.Contains(sentinelSecret));
                    Assert.That(recordedDiagnostics.Select(d => d.Message), Has.None.Contains(sentinelSecret));
                    Assert.That(filesOnDisk.Select(Path.GetFileName), Has.None.Contains(sentinelSecret));
                    Assert.That(indexText, Does.Not.Contain(sentinelSecret).IgnoreCase);
                }
            }
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public static void WindowsSpeechCredentialStore_StoresReadsUpdatesAndDeletesIsolatedTarget()
    {
        var prefix = "MOBAflow.UnitTests:" + Guid.NewGuid().ToString("N") + ":";
        var store = new WindowsSpeechCredentialStore(prefix);
        try
        {
            Assert.That(store.GetSecret("azure"), Is.Empty);

            store.SetSecret("azure", "  roundtrip-value-123  ");
            Assert.That(store.GetSecret("azure"), Is.EqualTo("roundtrip-value-123"));

            store.SetSecret("azure", "updated-value-456");
            Assert.That(store.GetSecret("azure"), Is.EqualTo("updated-value-456"));

            store.SetSecret("azure", "   ");
            Assert.That(store.GetSecret("azure"), Is.Empty);

            Assert.DoesNotThrow(() => store.DeleteSecret("azure"));
        }
        finally
        {
            store.DeleteSecret("azure");
        }
    }

    [Test]
    public static void WindowsSpeechCredentialStore_SetSecretAboveSizeLimit_ThrowsArgumentExceptionBeforeAnyOsCall()
    {
        // 1025 UTF-16 characters are 2050 bytes, above the 2048-byte limit; the size check runs before Credential Manager is touched.
        var store = new WindowsSpeechCredentialStore("MOBAflow.UnitTests:" + Guid.NewGuid().ToString("N") + ":");
        var oversized = new string('x', 1025);

        var exception = Assert.Throws<ArgumentException>(() => store.SetSecret("azure", oversized));

        Assert.That(exception!.ParamName, Is.EqualTo("secret"));
    }

    [Test]
    public static async Task CredentialStoreFailure_ReturnsUnavailableWithoutThrowing()
    {
        var settings = new AppSettings();
        settings.Speech.Azure.Region = "westeurope";
        using var handler = new FakeHttpMessageHandler((_, _) => throw new InvalidOperationException("HTTP must not be called."));
        using var httpClient = new HttpClient(handler);
        var provider = new AzureSpeechProvider(settings, new ThrowingCredentialStore(), httpClient, NullLogger<AzureSpeechProvider>.Instance);

        var capabilities = await provider.GetCapabilitiesAsync().ConfigureAwait(false);
        var synthesis = await provider.SynthesizeAsync(new SpeechRequest("Test", "", "", 0, 90)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(capabilities.IsAvailable, Is.False);
            Assert.That(capabilities.Reason, Does.Not.Contain("private-win32-detail"));
            Assert.That(synthesis.FailureKind, Is.EqualTo(SpeechFailureKind.Unavailable));
            Assert.That(synthesis.Reason, Does.Not.Contain("private-win32-detail"));
        }
    }

    [Test]
    public static async Task ConfigurationFailures_AreNotTransientSoTheyAreNeverQueued()
    {
        using var handler = new FakeHttpMessageHandler((_, _) => throw new InvalidOperationException("HTTP must not be called."));
        using var httpClient = new HttpClient(handler);
        var request = new SpeechRequest("Test", "", "", 0, 90);

        var noRegion = new AppSettings();
        noRegion.Speech.Azure.Region = string.Empty;
        var noRegionResult = await new AzureSpeechProvider(noRegion, new InMemoryCredentialStore(), httpClient, NullLogger<AzureSpeechProvider>.Instance)
            .SynthesizeAsync(request).ConfigureAwait(false);

        var noKey = new AppSettings();
        noKey.Speech.Azure.Region = "westeurope";
        var noKeyResult = await new AzureSpeechProvider(noKey, new InMemoryCredentialStore(), httpClient, NullLogger<AzureSpeechProvider>.Instance)
            .SynthesizeAsync(request).ConfigureAwait(false);

        var storeResult = await new AzureSpeechProvider(noKey, new ThrowingCredentialStore(), httpClient, NullLogger<AzureSpeechProvider>.Instance)
            .SynthesizeAsync(request).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(noRegionResult.FailureKind, Is.EqualTo(SpeechFailureKind.Unavailable));
            Assert.That(noRegionResult.IsTransientFailure, Is.False);
            Assert.That(noKeyResult.FailureKind, Is.EqualTo(SpeechFailureKind.Unavailable));
            Assert.That(noKeyResult.IsTransientFailure, Is.False);
            Assert.That(storeResult.FailureKind, Is.EqualTo(SpeechFailureKind.Unavailable));
            Assert.That(storeResult.IsTransientFailure, Is.False);
        }
    }

    private sealed partial class FakeHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return responder(request, cancellationToken);
        }
    }

    private sealed class InMemoryCredentialStore : ISpeechCredentialStore
    {
        private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

        public string GetSecret(string providerId) => _secrets.GetValueOrDefault(providerId, string.Empty);

        public void SetSecret(string providerId, string secret)
        {
            if (string.IsNullOrWhiteSpace(secret)) _secrets.Remove(providerId);
            else _secrets[providerId] = secret.Trim();
        }

        public void DeleteSecret(string providerId) => _secrets.Remove(providerId);
    }

    private sealed class ThrowingCredentialStore : ISpeechCredentialStore
    {
        public string GetSecret(string providerId) => throw new Win32Exception(5, "private-win32-detail");
        public void SetSecret(string providerId, string secret) => throw new Win32Exception(5, "private-win32-detail");
        public void DeleteSecret(string providerId) => throw new Win32Exception(5, "private-win32-detail");
    }

    private sealed partial class CapturingLoggerProvider : ILoggerProvider
    {
        public List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => new SinkLogger(Messages);
        public void Dispose() { }

        private sealed class SinkLogger(List<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lock (messages)
                {
                    messages.Add(formatter(state, exception));
                    if (exception is not null) messages.Add(exception.ToString());
                }
            }
        }
    }
}
#endif
