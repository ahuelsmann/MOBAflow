// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Speech;

using Moba.Common.Configuration;
using System.Text.Json;

[TestFixture]
internal sealed class SpeechSettingsTests
{
    [TestCase("{}")]
    [TestCase("{\"Speech\":{\"SpeakerEngineName\":\"PiperTts\",\"PiperExecutablePath\":\"old.exe\",\"PiperModelPath\":\"old.onnx\",\"PiperConfigPath\":\"old.json\",\"EnablePiperAudioDiagnostics\":true}}")]
    public void FreshOrRemovedFields_SelectSystemSpeechWithoutCopyingLegacyOptions(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json)!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(settings.Speech.ProviderId, Is.EqualTo("system-speech"));
            Assert.That(settings.Speech.FallbackProviderId, Is.EqualTo("piper"));
            Assert.That(settings.Speech.Piper.ExecutablePath, Is.Empty);
            Assert.That(settings.Speech.Piper.ModelPath, Is.Empty);
            Assert.That(settings.Speech.Piper.ConfigPath, Is.Empty);
            Assert.That(settings.Speech.Piper.EnableAudioDiagnostics, Is.False);
            Assert.That(settings.Speech.Azure.Region, Is.Empty);
            Assert.That(settings.Speech.Azure.DefaultVoiceName, Is.Empty);
        }
    }

    [TestCase(500, 500)]
    [TestCase(0, 0)]
    [TestCase(-1, 0)]
    public void CacheSizeLimitClampsNegativeValuesAndDefaultsTo500(int configured, int expected)
    {
        var settings = new AppSettings();
        Assert.That(settings.Speech.CacheSizeLimitMegabytes, Is.EqualTo(500));
        settings.Speech.CacheSizeLimitMegabytes = configured;
        Assert.That(settings.Speech.CacheSizeLimitMegabytes, Is.EqualTo(expected));
    }

    [Test]
    public void NewOptions_RoundTripWithoutRemovedFields()
    {
        var settings = new AppSettings();
        settings.Speech.ProviderId = "piper";
        settings.Speech.CacheSizeLimitMegabytes = 25;
        settings.Speech.Rate = 2;
        settings.Speech.Volume = 55;
        settings.Speech.Piper.ModelPath = "test.onnx";
        settings.Speech.Piper.SentenceSilenceSeconds = 0.4;
        settings.Speech.SystemSpeech.DefaultVoiceName = "Windows voice";
        settings.Speech.FallbackProviderId = "system-speech";
        settings.Speech.Azure.Region = " germanywestcentral ";
        settings.Speech.Azure.DefaultVoiceName = "de-DE-ConradNeural";
        var json = JsonSerializer.Serialize(settings);
        var restored = JsonSerializer.Deserialize<AppSettings>(json)!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(restored.Speech.ProviderId, Is.EqualTo("piper"));
            Assert.That(restored.Speech.FallbackProviderId, Is.EqualTo("system-speech"));
            Assert.That(restored.Speech.CacheSizeLimitMegabytes, Is.EqualTo(25));
            Assert.That(restored.Speech.Rate, Is.EqualTo(2));
            Assert.That(restored.Speech.Volume, Is.EqualTo(55));
            Assert.That(restored.Speech.Piper.ModelPath, Is.EqualTo("test.onnx"));
            Assert.That(restored.Speech.Piper.SentenceSilenceSeconds, Is.EqualTo(0.4));
            Assert.That(restored.Speech.SystemSpeech.DefaultVoiceName, Is.EqualTo("Windows voice"));
            Assert.That(restored.Speech.Azure.Region, Is.EqualTo("germanywestcentral"));
            Assert.That(restored.Speech.Azure.DefaultVoiceName, Is.EqualTo("de-DE-ConradNeural"));
            Assert.That(json, Does.Not.Contain("SpeakerEngineName"));
            Assert.That(json, Does.Not.Contain("PiperModelPath"));
            Assert.That(json, Does.Not.Contain("\"Key\""));
        }
    }

    [Test]
    public void FallbackAndAzureOptions_NormalizeNullAssignmentsToEmpty()
    {
        var settings = new AppSettings();
        settings.Speech.FallbackProviderId = null!;
        settings.Speech.Azure.Region = null!;
        settings.Speech.Azure.DefaultVoiceName = null!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(settings.Speech.FallbackProviderId, Is.Empty);
            Assert.That(settings.Speech.Azure.Region, Is.Empty);
            Assert.That(settings.Speech.Azure.DefaultVoiceName, Is.Empty);
        }
    }
}
