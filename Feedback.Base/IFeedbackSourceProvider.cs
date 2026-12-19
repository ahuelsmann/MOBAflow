// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Feedback.Base;

using Domain;

/// <summary>
/// Factory contract registered in DI and resolved by <see cref="FeedbackSourceConfig.ProviderKey"/>.
/// Allows hosts to supply vendor/hardware libraries without coupling Backend to vendor SDKs.
/// </summary>
public interface IFeedbackSourceProvider
{
    string ProviderKey { get; }

    FeedbackSourceType SourceType { get; }

    IFeedbackSource Create(FeedbackSourceConfig config);
}
