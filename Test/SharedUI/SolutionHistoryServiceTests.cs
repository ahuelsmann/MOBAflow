// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;

[TestFixture]
internal static class SolutionHistoryServiceTests
{
    private static readonly string[] ExpectedRollbackOrder = ["undo-3", "undo-1"];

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
    public static void BlockedStep_KeepsItsEntryAndExplainsWhy_ForUndoAndRedo()
    {
        var history = new SolutionHistoryService();
        var (value, blocked) = (0, true);
        history.Record("Delete X", () => value = 0, () => value = 1, blockedReason: undo => blocked && !undo ? "Redo blocked." : null);

        var undone = history.Undo();
        var redoBlocked = history.Redo();
        var statusWhileBlocked = history.StatusMessage;
        var countsWhileBlocked = (history.UndoCount, history.RedoCount, value);
        blocked = false;
        var redone = history.Redo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undone, Is.True);
            Assert.That(redoBlocked, Is.False);
            Assert.That(statusWhileBlocked, Is.EqualTo("Redo blocked."));
            Assert.That(countsWhileBlocked, Is.EqualTo((0, 1, 0)));
            Assert.That(redone, Is.True);
            Assert.That((history.UndoCount, history.RedoCount, value), Is.EqualTo((1, 0, 1)));
        }
    }

    [Test]
    public static void BlockedUndo_LeavesTheEntryOnTheUndoStack()
    {
        var history = new SolutionHistoryService();
        var value = 1;
        history.Record("Add X", () => value = 0, () => value = 1, blockedReason: undo => undo ? "Undo blocked." : null);

        var undone = history.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undone, Is.False);
            Assert.That((history.UndoCount, history.RedoCount, value), Is.EqualTo((1, 0, 1)));
            Assert.That(history.StatusMessage, Is.EqualTo("Undo blocked."));
        }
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

        var ex = Assert.Throws<AggregateException>(() => history.Undo());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex?.InnerException, Is.TypeOf<InvalidOperationException>());
            Assert.That(applied, Is.EqualTo(1), "A failed step still notifies so partial changes are persisted.");
            Assert.That(history.UndoCount, Is.EqualTo(1));
            Assert.That(history.RedoCount, Is.Zero);
            Assert.That(history.IsApplyingHistory, Is.False);
            Assert.That(history.StatusMessage, Does.Contain("failed"));
        }
    }

    [Test]
    public static void NestedScopes_CollapseIntoOneStepReplayedInOrder()
    {
        var (history, log) = (new SolutionHistoryService(), new List<string>());
        using (var outer = history.BeginScope("Compound"))
        {
            history.Record("S1", () => log.Add("undo-1"), () => log.Add("redo-1"));
            using (var inner = history.BeginScope("Inner"))
            {
                history.Record("S2", () => log.Add("undo-2"), () => log.Add("redo-2"));
                inner.Complete();
            }

            outer.Complete();
        }

        history.Undo();
        history.Redo();
        Assert.That((history.UndoCount, history.UndoDescription, log), Is.EqualTo((1, "Compound", new List<string> { "undo-2", "undo-1", "redo-1", "redo-2" })));
    }

    [Test]
    public static void AbortedScope_RaisesStepAppliedWithOwnersSoItIsPersisted()
    {
        var history = new SolutionHistoryService();
        var (project, applied, flagsDuring) = (new object(), new List<HistoryAppliedEventArgs>(), new List<bool>());
        history.StepApplied += (_, e) => applied.Add(e);
        history.StepApplying += (_, _) => flagsDuring.Add(history.IsApplyingHistory);
        var value = 1;

        using (var scope = history.BeginScope("Aborted"))
        {
            value = 2;
            history.Record("Edit", () => value = 1, () => value = 2, owner: project);
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(value, Is.EqualTo(1));
            Assert.That(applied, Has.Count.EqualTo(1));
            Assert.That(applied[0].Owners, Is.EqualTo(new[] { project }));
            Assert.That(applied[0].IsUndo, Is.True);
            Assert.That(history.UndoCount, Is.Zero);
        }
    }

    [Test]
    public static void Rollback_ContinuesAfterFailureAndThrowsOneAggregate()
    {
        var history = new SolutionHistoryService();
        var log = new List<string>();
        var scope = history.BeginScope("Fail");
        history.Record("S1", () => log.Add("undo-1"), () => { });
        history.Record("S2", () => throw new InvalidOperationException("boom-2"), () => { });
        history.Record("S3", () => log.Add("undo-3"), () => { });

        var ex = Assert.Throws<AggregateException>(scope.Rollback);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(log, Is.EqualTo(ExpectedRollbackOrder));
            Assert.That(ex?.InnerExceptions, Has.Count.EqualTo(1));
            Assert.That(history.IsApplyingHistory, Is.False);
        }
    }

    [Test]
    public static void Dispose_DoesNotMaskInFlightException()
    {
        var history = new SolutionHistoryService();
        var rolledBack = false;
        var ex = Assert.Throws<InvalidOperationException>(() =>
        {
            using var scope = history.BeginScope("Fail");
            history.Record("S1", () => rolledBack = true, () => { });
            history.Record("S2", () => throw new ArgumentException("rollback failure"), () => { });
            throw new InvalidOperationException("original");
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex, Has.Message.EqualTo("original"));
            Assert.That(rolledBack, Is.True, "Remaining steps are still rolled back.");
            Assert.That(history.StatusMessage, Does.Contain("failed for 1 step"));
        }
    }

    [Test]
    public static void CompositeUndoFailingMidway_CompensatesAppliedPartAndKeepsStacksConsistent()
    {
        var (history, b, notified) = (new SolutionHistoryService(), 2, 0);
        using (var scope = history.BeginScope("Composite"))
        {
            history.Record("A", () => throw new InvalidOperationException("boom"), () => { });
            history.Record("B", () => b = 1, () => b = 2);
            scope.Complete();
        }

        history.Record("Redoable", () => { }, () => { });
        history.Undo();
        history.StepApplied += (_, _) => notified++;
        var ex = Assert.Throws<AggregateException>(() => history.Undo());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex?.InnerExceptions, Has.Count.EqualTo(1));
            Assert.That(b, Is.EqualTo(2), "Step B was undone first and compensated via its redo.");
            Assert.That((history.UndoCount, history.RedoCount), Is.EqualTo((1, 1)), "Both stacks stay as they were.");
            Assert.That(history.StatusMessage, Does.Contain("reverted"));
            Assert.That(notified, Is.EqualTo(1));
        }
    }

    [Test]
    public static void CompositeFailureWithFailingCompensation_ResetsHistory()
    {
        var history = new SolutionHistoryService();
        history.Record("Older", () => { }, () => { });
        history.Record("Redoable", () => { }, () => { });
        history.Undo();
        using (var scope = history.BeginScope("Composite"))
        {
            history.Record("A", () => throw new InvalidOperationException("boom"), () => { });
            history.Record("B", () => { }, () => throw new InvalidOperationException("no compensation"));
            scope.Complete();
        }

        var ex = Assert.Throws<AggregateException>(() => history.Undo());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex?.InnerExceptions, Has.Count.EqualTo(2));
            Assert.That(history.UndoCount, Is.Zero);
            Assert.That(history.RedoCount, Is.Zero, "No stale redo stack survives an unknown model state.");
            Assert.That(history.StatusMessage, Does.Contain("history was reset"));
        }
    }

    [Test]
    public static void ThrowingPropertyChangedSubscriber_NeverLeavesApplyFlagStuckOrLosesEntry()
    {
        var (history, value) = (new SolutionHistoryService(), 1);
        history.Record("Edit", () => value = 0, () => value = 1);
        history.PropertyChanged += (_, e) => throw new InvalidOperationException(e.PropertyName);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(history.Undo(), Is.True);
            Assert.That((value, history.IsApplyingHistory, history.RedoCount), Is.EqualTo((0, false, 1)));
        }
    }

    [Test]
    public static void ThrowingStepApplyingHandler_StillAppliesStepAndKeepsEntry()
    {
        var (history, value) = (new SolutionHistoryService(), 1);
        history.Record("Edit", () => value = 0, () => value = 1);
        history.StepApplying += (_, _) => throw new InvalidOperationException("handler");
        var scope = history.BeginScope("Scope");
        history.Record("Inner", () => value = 5, () => { });

        scope.Rollback();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(value, Is.EqualTo(5), "The scope rollback ran despite the failing handler.");
            Assert.That(history.IsApplyingHistory, Is.False);
            Assert.That(history.Undo(), Is.True);
            Assert.That((value, history.RedoCount), Is.EqualTo((0, 1)));
        }
    }

    [Test]
    public static void LeakedInnerScopeWithFailingRollback_SetsStatusAndOuterScopeStillCommits()
    {
        var history = new SolutionHistoryService();
        var outer = history.BeginScope("Outer");
        history.Record("Outer step", () => { }, () => { });
        _ = history.BeginScope("Leaked");
        history.Record("Leaked step", () => throw new InvalidOperationException("boom"), () => { });
        outer.Complete();

        outer.Dispose();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(history.StatusMessage, Does.Contain("Leaked").And.Contain("failed"));
            Assert.That((history.UndoCount, history.UndoDescription), Is.EqualTo((1, "Outer")));
        }
    }

    [Test]
    public static void ThrowingSubscriber_DoesNotBreakTheOperationAndIsReported()
    {
        var history = new SolutionHistoryService();
        var failures = new List<Exception>();
        history.SubscriberFailed += (_, e) => failures.Add(e.GetException());
        history.HistoryChanged += (_, _) => throw new InvalidOperationException("subscriber");
        var value = 0;

        history.Record("Edit", () => value = 0, () => value = 1);
        value = 1;
        var undone = history.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undone, Is.True);
            Assert.That(value, Is.Zero);
            Assert.That(failures, Is.Not.Empty);
            Assert.That(failures[0], Is.InstanceOf<InvalidOperationException>());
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
