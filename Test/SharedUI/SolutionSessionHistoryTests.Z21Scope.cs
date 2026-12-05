// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Discovery;
using Moba.Domain;
using Moba.SharedUI.Desktop.ViewModel;

using Moq;

internal static partial class SolutionSessionHistoryTests
{
    [Test]
    public static async Task Z21Assignment_IsOneUndoStepThatRestoresIpPortAndSerialNumber()
    {
        var project = new Project { Name = "A" };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var discovery = new Mock<IZ21DiscoveryService>();
        discovery.Setup(x => x.DiscoverAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((DiscoveredZ21[])[new DiscoveredZ21("192.168.0.50", 21105, 7)]);
        var assignment = new Z21AssignmentViewModel(session, discovery.Object, NullLogger<Z21AssignmentViewModel>.Instance);
        await assignment.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);
        var before = (project.Z21.IpAddress, project.Z21.Port, project.Z21.SerialNumber);

        assignment.AssignToProject(assignment.UnassignedZ21s[0], session.SelectedProject!);
        var steps = session.History.UndoCount;
        session.History.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(steps, Is.EqualTo(1));
            Assert.That((project.Z21.IpAddress, project.Z21.Port, project.Z21.SerialNumber), Is.EqualTo(before));
            Assert.That(session.History.UndoCount, Is.Zero);
        }
    }
}
