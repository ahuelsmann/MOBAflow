// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Domain;

/// <summary>
/// Persisted per-project configuration of one modular feedback source instance.
/// </summary>
public sealed class FeedbackSourceDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string SourceInstanceId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public FeedbackSourceType SourceType { get; set; } = FeedbackSourceType.Occupancy;

    public string ProviderKey { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;

    public int CoalescingWindowMilliseconds { get; set; } = 1000;

    public List<FeedbackPortMapping> PortMappings { get; set; } = [];

    /// <summary>Returns the configured instance key, falling back to the entity identifier.</summary>
    public string ResolveSourceInstanceId() =>
        string.IsNullOrWhiteSpace(SourceInstanceId) ? Id.ToString("D") : SourceInstanceId.Trim();
}
