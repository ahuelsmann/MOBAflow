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
    public static void Coalescing_MergesUntilCommittedAndNewEditDiscardsRedo()
    {
        var history = new SolutionHistoryService();
        var r1 = history.Record("Rename", () => { }, () => { }, coalesceKey: "k");
        var r2 = history.Record("Rename", () => { }, () => { }, coalesceKey: "k");
        history.CommitCoalescing();
        var r3 = history.Record("Rename", () => { }, () => { }, coalesceKey: "k");
        history.Undo();
        history.Record("Other", () => { }, () => { });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(new[] { r1, r2, r3 }, Is.EqualTo(new[] { HistoryRecordResult.Recorded, HistoryRecordResult.Coalesced, HistoryRecordResult.Recorded }));
            Assert.That(history.UndoCount, Is.EqualTo(2));
            Assert.That(history.CanRedo, Is.False);
        }
    }

    [Test]
    public static void Coalescing_KeepsOriginalUndoValueAndLatestRedoValue()
    {
        var (history, name) = (new SolutionHistoryService(), "a");
        history.Record("Rename", () => name = "a", () => name = "ab", coalesceKey: "k");
        history.Record("Rename", () => name = "ab", () => name = "abc", coalesceKey: "k");
        name = "abc";
        history.Undo();
        var afterUndo = name;
        history.Redo();
        Assert.That((afterUndo, name), Is.EqualTo(("a", "abc")));
    }

    [Test]
    public static void EvictionAndRedoDiscard_ReleaseClosuresForGc()
    {
        var history = new SolutionHistoryService(maxCapacity: 1);
        var evicted = RecordWithPayload(history);
        var kept = RecordWithPayload(history);
        ForceGc();
        Assert.That(evicted.IsAlive, Is.False, "Evicted entry must release its closures.");

        history.Undo();
        history.Record("New branch", () => { }, () => { });
        ForceGc();
        Assert.That(kept.IsAlive, Is.False, "Discarded redo entry must release its closures.");
    }

    [Test]
    public static void FailingStep_KeepsItsPlaceRethrowsOriginalAndSurvivesFailingHandler()
    {
        var history = new SolutionHistoryService();
        var applied = 0;
        history.Record("Fail", () => throw new InvalidOperationException("original"), () => { });
        history.StepApplied += (_, _) =>
        {
            applied++;
            throw new NotSupportedException("handler");
        };

        var ex = Assert.Throws<InvalidOperationException>(() => history.Undo());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex, Has.Message.EqualTo("original"));
            Assert.That(applied, Is.EqualTo(1), "A failed step still notifies so partial changes are persisted.");
            Assert.That(history.UndoCount, Is.EqualTo(1));
            Assert.That(history.RedoCount, Is.Zero);
            Assert.That(history.IsApplyingHistory, Is.False);
            Assert.That(history.StatusMessage, Does.Contain("failed"));
        }
    }

    private static WeakReference RecordWithPayload(SolutionHistoryService history)
    {
        var payload = new byte[64 * 1024];
        history.Record("payload", () => _ = payload.Length, () => _ = payload.Length);
        return new WeakReference(payload);
    }

    private static void ForceGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
