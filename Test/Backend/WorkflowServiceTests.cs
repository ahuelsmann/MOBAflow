// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Test.Helpers;
using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Domain;
using Moba.Domain.Enum;

using Moq;

/// <summary>Compatibility-boundary tests for callers that supply a workflow and context directly.</summary>
[TestFixture]
internal sealed class WorkflowServiceTests
{
    [Test]
    public async Task ExecuteAsync_ActionList_UsesSequenceExecutor()
    {
        var executor = new Mock<IActionExecutor>();
        executor
            .Setup(value => value.ExecuteAsync(
                It.IsAny<WorkflowAction>(),
                It.IsAny<ActionExecutionContext>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var service = TestWorkflowServices.Workflow(executor.Object);
        var workflow = CreateWorkflow();
        var project = new Project { Workflows = [workflow] };

        await service.ExecuteAsync(
            workflow,
            new ActionExecutionContext { Z21 = Mock.Of<IZ21>(), CurrentProject = project });

        executor.Verify(value => value.ExecuteAsync(
            It.IsAny<WorkflowAction>(),
            It.IsAny<ActionExecutionContext>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task ExecuteAsync_EmptyList_ThrowsWithoutCallingActionExecutor()
    {
        var executor = new Mock<IActionExecutor>(MockBehavior.Strict);
        var service = TestWorkflowServices.Workflow(executor.Object);
        var workflow = new Workflow();
        var project = new Project { Workflows = [workflow] };

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(
            workflow,
            new ActionExecutionContext { Z21 = Mock.Of<IZ21>(), CurrentProject = project })).ConfigureAwait(false);
        executor.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ExecuteAsync_PreCancelledToken_ThrowsCancellationWithoutCallingActionExecutor()
    {
        var executor = new Mock<IActionExecutor>(MockBehavior.Strict);
        var service = TestWorkflowServices.Workflow(executor.Object);
        var workflow = CreateWorkflow();
        var project = new Project { Workflows = [workflow] };
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync().ConfigureAwait(false);

        await Assert.CatchAsync<OperationCanceledException>(() => service.ExecuteAsync(
            workflow,
            new ActionExecutionContext { Z21 = Mock.Of<IZ21>(), CurrentProject = project },
            default,
            cancellation.Token)).ConfigureAwait(false);
        executor.VerifyNoOtherCalls();
    }

    private static Workflow CreateWorkflow() => new()
    {
        Actions = [new WorkflowAction { Type = ActionType.Command, Command = new CommandActionPayload { BytesBase64 = "BAAQAA==" } }]
    };
}
