// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Speech.Azure;

using Base;
using Common.Configuration;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text;
using System.Xml.Linq;

/// <summary>
/// Azure AI Speech synthesis over REST with RIFF PCM WAV output.
/// Reads the non-secret region from <see cref="AppSettings"/> and the subscription key from <see cref="ISpeechCredentialStore"/>.
/// </summary>
public sealed partial class AzureSpeechProvider(
    AppSettings settings,
    ISpeechCredentialStore credentialStore,
    HttpClient httpClient,
    ILogger<AzureSpeechProvider> logger) : ISpeechProvider
{
    /// <summary>RIFF WAV output format requested from Azure AI Speech.</summary>
    public const string OutputFormat = "riff-24khz-16bit-mono-pcm";
    /// <summary>Default German neural voice matching historical Azure Speech configuration.</summary>
    public const string DefaultGermanVoice = "de-DE-KatjaNeural";
    /// <summary>Default English neural voice when an English language tag is requested.</summary>
    public const string DefaultEnglishVoice = "en-US-JennyNeural";
    private const int MaximumRegionLength = 64;
    private const int MaximumAudioBytes = 16 * 1024 * 1024;
    private static readonly IReadOnlyList<SpeechVoice> BuiltInVoices =
    [
        new("de-DE-KatjaNeural", "de-DE"),
        new("de-DE-ConradNeural", "de-DE"),
        new("de-DE-AmalaNeural", "de-DE"),
        new("de-DE-BerndNeural", "de-DE"),
        new("de-DE-ChristophNeural", "de-DE"),
        new("de-DE-ElkeNeural", "de-DE"),
        new("de-DE-GiselaNeural", "de-DE"),
        new("de-DE-KasperNeural", "de-DE"),
        new("de-DE-KillianNeural", "de-DE"),
        new("de-DE-KlarissaNeural", "de-DE"),
        new("de-DE-KlausNeural", "de-DE"),
        new("de-DE-LouisaNeural", "de-DE"),
        new("de-DE-MajaNeural", "de-DE"),
        new("de-DE-RalfNeural", "de-DE"),
        new("de-DE-TanjaNeural", "de-DE"),
        new("en-US-JennyNeural", "en-US"),
        new("en-US-GuyNeural", "en-US"),
        new("en-GB-SoniaNeural", "en-GB"),
        new("en-GB-RyanNeural", "en-GB")
    ];

    private readonly AppSettings _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    private readonly ISpeechCredentialStore _credentialStore = credentialStore ?? throw new ArgumentNullException(nameof(credentialStore));
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly ILogger<AzureSpeechProvider> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <inheritdoc />
    public string Id => "azure";
    /// <inheritdoc />
    public string DisplayName => "Azure AI Speech";
    /// <inheritdoc />
    public bool IsLocal => false;

    /// <inheritdoc />
    public Task<SpeechCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var region = _settings.Speech.Azure.Region;
        if (string.IsNullOrWhiteSpace(region))
        {
            return Task.FromResult(new SpeechCapabilities(BuiltInVoices, true, true, false,
                "Azure speech region is not configured."));
        }
        if (!IsValidRegion(region))
        {
            return Task.FromResult(new SpeechCapabilities(BuiltInVoices, true, true, false,
                "Azure speech region is invalid."));
        }

        string secret;
        try
        {
            secret = _credentialStore.GetSecret(Id);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            CredentialStoreUnavailable(_logger);
            return Task.FromResult(new SpeechCapabilities(BuiltInVoices, true, true, false,
                "Windows Credential Manager is unavailable."));
        }

        var hasKey = !string.IsNullOrWhiteSpace(secret);
        return Task.FromResult(new SpeechCapabilities(BuiltInVoices, true, true, hasKey,
            hasKey ? string.Empty : "Azure speech key is not configured."));
    }

    /// <inheritdoc />
    public PreparedSpeechSynthesis PrepareSynthesis(SpeechRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capturedRegion = _settings.Speech.Azure.Region;
        var capturedDefaultVoice = _settings.Speech.Azure.DefaultVoiceName;
        var voice = ResolveVoice(request.VoiceName, capturedDefaultVoice, request.Language);
        // Credentials never enter the options fingerprint or cache file names (FR-009).
        var fingerprint = SpeechCacheKey.Fingerprint([capturedRegion.ToUpperInvariant(), OutputFormat, voice.Name, voice.Language]);
        return new PreparedSpeechSynthesis(fingerprint,
            token => SynthesizeCapturedAsync(request, capturedRegion, voice, token));
    }

    /// <inheritdoc />
    public Task<SpeechResult> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken = default) =>
        PrepareSynthesis(request).SynthesizeAsync(cancellationToken);

    private async Task<SpeechResult> SynthesizeCapturedAsync(
        SpeechRequest request,
        string region,
        SpeechVoice voice,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Text) || request.Rate is < -10 or > 10 || request.Volume > 100)
        {
            return SpeechResult.Failure(SpeechFailureKind.InvalidRequest, "Invalid speech text, rate or volume.");
        }
        if (string.IsNullOrWhiteSpace(region))
        {
            return SpeechResult.Failure(SpeechFailureKind.Unavailable, "Azure speech region or key is not configured.", isTransient: false);
        }
        if (!IsValidRegion(region))
        {
            return SpeechResult.Failure(SpeechFailureKind.InvalidRequest, "Azure speech region is invalid.");
        }

        string apiKey;
        try
        {
            apiKey = _credentialStore.GetSecret(Id);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            CredentialStoreUnavailable(_logger);
            return SpeechResult.Failure(SpeechFailureKind.Unavailable, "Windows Credential Manager is unavailable.", isTransient: false);
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return SpeechResult.Failure(SpeechFailureKind.Unavailable, "Azure speech region or key is not configured.", isTransient: false);
        }

        var endpoint = new Uri(string.Create(CultureInfo.InvariantCulture,
            $"https://{region}.tts.speech.microsoft.com/cognitiveservices/v1"));
        var ssml = BuildSsml(request.Text, voice, request.Rate, request.Volume);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
        httpRequest.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", apiKey);
        httpRequest.Headers.TryAddWithoutValidation("X-Microsoft-OutputFormat", OutputFormat);
        httpRequest.Headers.UserAgent.ParseAdd("MOBAflow/1.0");
        httpRequest.Content = new StringContent(ssml, Encoding.UTF8, "application/ssml+xml");

        try
        {
            using var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!response.IsSuccessStatusCode)
            {
                SynthesisHttpFailed(_logger, region, (int)response.StatusCode);
                return MapFailureStatus(response.StatusCode);
            }

            if (response.Content.Headers.ContentLength > MaximumAudioBytes)
            {
                InvalidWaveReceived(_logger, region);
                return SpeechResult.Failure(SpeechFailureKind.Failed, "Azure speech audio exceeded the maximum supported size.");
            }

            using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var audio = await ReadBoundedBytesAsync(responseStream, cancellationToken).ConfigureAwait(false);
            if (audio is null)
            {
                InvalidWaveReceived(_logger, region);
                return SpeechResult.Failure(SpeechFailureKind.Failed, "Azure speech audio exceeded the maximum supported size.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                _ = WaveAudio.GetDuration(audio);
            }
            catch (InvalidDataException)
            {
                InvalidWaveReceived(_logger, region);
                return SpeechResult.Failure(SpeechFailureKind.Unavailable, "Azure speech returned invalid audio data.");
            }

            return SpeechResult.Success(audio);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            SynthesisUnreachable(_logger, region);
            return SpeechResult.Failure(SpeechFailureKind.Unavailable, "Azure speech request timed out.");
        }
        catch (HttpRequestException)
        {
            SynthesisUnreachable(_logger, region);
            return SpeechResult.Failure(SpeechFailureKind.Unavailable, "Azure speech service is unreachable.");
        }
    }

    private static SpeechVoice ResolveVoice(string requestedVoice, string configuredDefaultVoice, string requestedLanguage)
    {
        var offeredRequested = FindOfferedVoice(requestedVoice);
        if (offeredRequested is not null) return offeredRequested;

        var offeredDefault = FindOfferedVoice(configuredDefaultVoice);
        if (offeredDefault is not null) return offeredDefault;

        if (IsCustomNeuralVoiceName(configuredDefaultVoice))
        {
            return new SpeechVoice(configuredDefaultVoice.Trim(), ExtractLocale(configuredDefaultVoice.Trim()));
        }

        if (requestedLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase))
        {
            return BuiltInVoices.First(voice => string.Equals(voice.Name, DefaultEnglishVoice, StringComparison.Ordinal));
        }

        return BuiltInVoices[0];
    }

    private static SpeechVoice? FindOfferedVoice(string voiceName) =>
        string.IsNullOrWhiteSpace(voiceName)
            ? null
            : BuiltInVoices.FirstOrDefault(voice => string.Equals(voice.Name, voiceName.Trim(), StringComparison.OrdinalIgnoreCase));

    private static bool IsCustomNeuralVoiceName(string voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName)) return false;
        var parts = voiceName.Trim().Split('-');
        return parts.Length >= 3 &&
            parts[0].Length is 2 or 3 && parts[0].All(char.IsAsciiLetter) &&
            parts[1].Length is >= 2 and <= 4 && parts[1].All(char.IsAsciiLetterOrDigit) &&
            parts[^1].EndsWith("Neural", StringComparison.Ordinal);
    }

    private static string ExtractLocale(string voiceName)
    {
        var parts = voiceName.Split('-');
        return parts.Length >= 2 ? $"{parts[0]}-{parts[1]}" : "de-DE";
    }

    private static string BuildSsml(string text, SpeechVoice voice, int rate, uint volume)
    {
        var ratePercent = rate switch
        {
            < 0 => string.Create(CultureInfo.InvariantCulture, $"{rate * 10}%"),
            > 0 => string.Create(CultureInfo.InvariantCulture, $"+{rate * 10}%"),
            _ => "0%"
        };
        var volumeValue = volume.ToString(CultureInfo.InvariantCulture);
        XNamespace synthesisNs = "http://www.w3.org/2001/10/synthesis";
        var speak = new XElement(synthesisNs + "speak",
            new XAttribute("version", "1.0"),
            new XAttribute(XNamespace.Xml + "lang", voice.Language),
            new XElement(synthesisNs + "voice",
                new XAttribute("name", voice.Name),
                new XElement(synthesisNs + "prosody",
                    new XAttribute("rate", ratePercent),
                    new XAttribute("volume", volumeValue),
                    text)));
        return speak.ToString(SaveOptions.DisableFormatting);
    }

    private static bool IsValidRegion(string region)
    {
        if (string.IsNullOrWhiteSpace(region) || region.Length > MaximumRegionLength) return false;
        if (!char.IsAsciiLetterOrDigit(region[0]) || !char.IsAsciiLetterOrDigit(region[^1])) return false;
        var previousHyphen = false;
        foreach (var ch in region)
        {
            if (ch == '-')
            {
                if (previousHyphen) return false;
                previousHyphen = true;
            }
            else if (char.IsAsciiLetterOrDigit(ch))
            {
                previousHyphen = false;
            }
            else
            {
                return false;
            }
        }
        return true;
    }

    private static async Task<byte[]?> ReadBoundedBytesAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            total += read;
            if (total > MaximumAudioBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    private static SpeechResult MapFailureStatus(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            SpeechResult.Failure(SpeechFailureKind.Unavailable, "Azure speech authentication failed. Check region and key.", isTransient: false),
        HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError =>
            SpeechResult.Failure(SpeechFailureKind.Unavailable, "Azure speech service is temporarily unavailable."),
        _ => SpeechResult.Failure(SpeechFailureKind.Failed, "Azure speech rejected the synthesis request.")
    };

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Windows Credential Manager is unavailable for Azure speech.")]
    private static partial void CredentialStoreUnavailable(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Azure speech synthesis failed in region {Region} with HTTP {StatusCode}.")]
    private static partial void SynthesisHttpFailed(ILogger logger, string region, int statusCode);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Azure speech service in region {Region} is unreachable.")]
    private static partial void SynthesisUnreachable(ILogger logger, string region);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Azure speech service in region {Region} returned non-WAV audio.")]
    private static partial void InvalidWaveReceived(ILogger logger, string region);
}
