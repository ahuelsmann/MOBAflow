// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Speech.Base;

/// <summary>OS credential storage for cloud speech provider secrets, keyed by provider ID.</summary>
public interface ISpeechCredentialStore
{
    /// <summary>Reads the stored secret for <paramref name="providerId"/>, or empty when none is stored.</summary>
    string GetSecret(string providerId);
    /// <summary>Stores or replaces the secret for <paramref name="providerId"/>; empty deletes it.</summary>
    void SetSecret(string providerId, string secret);
    /// <summary>Removes any stored secret for <paramref name="providerId"/>.</summary>
    void DeleteSecret(string providerId);
}

/// <summary>No-op credential store for hosts and tests without OS credential persistence.</summary>
public sealed class NullSpeechCredentialStore : ISpeechCredentialStore
{
    /// <inheritdoc />
    public string GetSecret(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        return string.Empty;
    }

    /// <inheritdoc />
    public void SetSecret(string providerId, string secret) => ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

    /// <inheritdoc />
    public void DeleteSecret(string providerId) => ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
}
