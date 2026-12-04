// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;

[TestFixture]
internal static class SolutionHistoryServiceTests
{
    [Test]
    public static void Record_BeyondMaxCapacity_EvictsOldestAndKeeps100Steps()
    {
        var history = new SolutionHistoryService();
        var value = 0;
        for (var i = 1; i <= 105; i++)
        {
            var (prev, next) = (i - 1, i);
            history.Record($"Step {i}", () => value = prev, () => value = next);
        }

        var undone = 0;
        while (history.Undo())
        {
            undone++;
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(history.MaxCapacity, Is.EqualTo(100));
            Assert.That(undone, Is.EqualTo(100));
            Assert.That(value, Is.EqualTo(5), "Steps 1..5 were evicted.");
            Assert.That(history.RedoCount, Is.EqualTo(100));
        }
    }

    [Test]
    public static void ReplayAndRecordGuards_IgnoreRecordsWhileApplying()
    {
        var history = new SolutionHistoryService();
        var results = new List<HistoryRecordResult>();
        history.Record("Edit", () => results.Add(history.Record("loop", () => { }, () => { })), () => { });
        history.Undo();
        Assert.That(results, Is.EqualTo(new[] { HistoryRecordResult.Ignored }));
    }

    [Test]
    public static void SkippedTarget_SetsStatusMessageAndDropsStep()
    {
        var (history, exists) = (new SolutionHistoryService(), true);
        history.Record("Edit", () => { }, () => { }, () => exists);
        exists = false;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(history.Undo(), Is.False);
            Assert.That(history.StatusMessage, Does.Contain("no longer exists"));
            Assert.That(history.CanUndo, Is.False);
        }
    }

    [Test]
    public static void StepApplied_ReportsOwnerOfUndoAndRedo()
    {
        var (history, project, owners) = (new SolutionHistoryService(), new object(), new List<IReadOnlyList<object>>());
        history.StepApplied += (_, e) => owners.Add(e.Owners);
        history.Record("A", () => { }, () => { }, owner: project);
        history.Record("B", () => { }, () => { });
        history.Undo();
        history.Undo();
        history.Redo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(owners, Has.Count.EqualTo(3));
            Assert.That(owners[1], Is.EqualTo(new[] { project }));
            Assert.That(owners[0], Is.Empty);
        }
    }

    [Test]
    public static void FailingStep_ResetsApplyFlagSetsStatusAndRethrows()
    {
        var history = new SolutionHistoryService();
        history.Record("Fail", () => throw new InvalidOperationException("original"), () => { });
        var ex = Assert.Throws<InvalidOperationException>(() => history.Undo());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex, Has.Message.EqualTo("original"));
            Assert.That(history.IsApplyingHistory, Is.False);
            Assert.That(history.StatusMessage, Does.Contain("failed"));
        }
    }
}
