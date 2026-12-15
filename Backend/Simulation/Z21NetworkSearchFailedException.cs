// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using Discovery;

/// <summary>
/// Thrown by the Z21 finder when the search of the local network failed while the simulator is on. It still carries
/// the entries that need no network, so the simulated Z21 stays listed and the failure is still shown. The message
/// is the message of the network failure, which is the <see cref="Exception.InnerException"/>.
/// </summary>
public sealed class Z21NetworkSearchFailedException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Z21NetworkSearchFailedException"/> class.
    /// </summary>
    /// <param name="found">The entries found without the network, such as the simulated Z21.</param>
    /// <param name="innerException">The failure of the network search.</param>
    public Z21NetworkSearchFailedException(IReadOnlyList<DiscoveredZ21> found, Exception innerException)
        : base(innerException?.Message, innerException)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(innerException);
        Found = found;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Z21NetworkSearchFailedException"/> class.
    /// </summary>
    public Z21NetworkSearchFailedException()
        : base("The Z21 network search failed.")
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Z21NetworkSearchFailedException"/> class with a message.
    /// </summary>
    /// <param name="message">The error message.</param>
    public Z21NetworkSearchFailedException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Z21NetworkSearchFailedException"/> class with a message and cause.
    /// </summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The failure of the network search.</param>
    public Z21NetworkSearchFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Gets the entries found without the network; empty when the exception was created without them.</summary>
    public IReadOnlyList<DiscoveredZ21> Found { get; } = [];
}
