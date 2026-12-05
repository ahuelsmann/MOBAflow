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
    /// <summary>Marks the collections that already report to <see cref="OnWrapperCollectionChanged"/>.</summary>
    private readonly ConditionalWeakTable<INotifyCollectionChanged, object> _watchedCollections = [];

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
        foreach (var item in collection.Cast<object>().ToList())
        {
            TrackWrapper(item, owner);
        }

        if (collection is not INotifyCollectionChanged observable || _watchedCollections.TryGetValue(observable, out _))
        {
            return;
        }

        _watchedCollections.Add(observable, new object());
        observable.CollectionChanged += (sender, e) => OnWrapperCollectionChanged(sender, e, owner);
    }

    private void OnWrapperCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e, ProjectViewModel? owner)
    {
        if (e.Action == NotifyCollectionChangedAction.Move)
        {
            return;
        }

        // A reset carries no items: track what the collection holds now.
        var added = e.Action == NotifyCollectionChangedAction.Reset ? (sender as IEnumerable)?.Cast<object>() : e.NewItems?.Cast<object>();
        foreach (var removed in e.OldItems?.Cast<object>() ?? [])
        {
            UntrackWrapper(removed);
        }

        foreach (var item in added?.ToList() ?? [])
        {
            TrackWrapper(item, owner);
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
