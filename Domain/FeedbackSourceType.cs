// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Domain;

using System.Text.Json.Serialization;

/// <summary>
/// Recognition technology of a modular feedback source.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FeedbackSourceType
{
    Occupancy,
    Rfid,
    Camera
}
