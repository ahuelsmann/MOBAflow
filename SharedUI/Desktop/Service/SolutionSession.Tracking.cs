// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.Service;

using Moba.SharedUI.ViewModel;

using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;

/// <summary>
/// Selection-independent change tracking (<c>FR-016</c>): every wrapper of the solution tree is attached to the
/// shared history when it enters its collection and detached when it leaves, whichever page is open.
/// </summary>
public sealed partial class SolutionSession
{
    /// <summary>The wrappers each watched collection held at its last change, so a reset can detach discarded ones.</summary>
    private readonly ConditionalWeakTable<INotifyCollectionChanged, HashSet<object>> _watchedCollections = [];

    private void TrackSolutionTree()
    {
        if (SolutionViewModel is { } root)
        {
            TrackWrapper(root, null);
        }
    }

    private void TrackWrapper(object wrapper, ProjectViewModel? owner)
    {
        owner = wrapper as ProjectViewModel ?? owner;
        if (wrapper is INotifyPropertyChanged source)
        {
            TrackChangesCore(source, owner);
        }

        foreach (var collection in ChildCollections(wrapper))
        {
            WatchCollection(collection, owner);
        }
    }

    private void UntrackWrapper(object wrapper)
    {
        if (wrapper is INotifyPropertyChanged source)
        {
            UntrackChanges(source);
        }

        foreach (var collection in ChildCollections(wrapper))
        {
            foreach (var child in collection.Cast<object>().ToList())
            {
                UntrackWrapper(child);
            }
        }
    }

    private void WatchCollection(IEnumerable collection, ProjectViewModel? owner)
    {
        var items = collection.Cast<object>().ToList();
        foreach (var item in items)
        {
            TrackWrapper(item, owner);
        }

        if (collection is not INotifyCollectionChanged observable || _watchedCollections.TryGetValue(observable, out _))
        {
            return;
        }

        _watchedCollections.Add(observable, new HashSet<object>(items, ReferenceEqualityComparer.Instance));
        observable.CollectionChanged += (sender, e) => OnWrapperCollectionChanged(sender, e, owner);
    }

    private void OnWrapperCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e, ProjectViewModel? owner)
    {
        if (e.Action == NotifyCollectionChangedAction.Move
            || sender is not IEnumerable collection
            || sender is not INotifyCollectionChanged observable
            || !_watchedCollections.TryGetValue(observable, out var known))
        {
            return;
        }

        // Compare with the wrappers known from the last change: a reset or replace carries no reliable item list.
        var current = collection.Cast<object>().ToList();
        var currentSet = new HashSet<object>(current, ReferenceEqualityComparer.Instance);
        foreach (var removed in known.Where(item => !currentSet.Contains(item)).ToList())
        {
            known.Remove(removed);
            UntrackWrapper(removed);
        }

        foreach (var added in current.Where(known.Add))
        {
            TrackWrapper(added, owner);
        }
    }

    // Rows that only mirror other state (vehicle items) are not wrappers of persisted entities.
    private static IEnumerable<IEnumerable> ChildCollections(object wrapper) => wrapper switch
    {
        SolutionViewModel s => [s.Projects],
        ProjectViewModel p => [p.Journeys, p.Stations, p.Workflows, p.Trains, p.Locomotives, p.Wagons, p.PassengerWagons, p.GoodsWagons],
        JourneyViewModel j => [j.Stations],
        StationViewModel st => [st.Platforms],
        WorkflowViewModel w => [w.Actions],
        _ => [],
    };
}
