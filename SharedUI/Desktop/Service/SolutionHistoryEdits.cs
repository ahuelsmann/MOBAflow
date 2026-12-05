// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.Service;

using Common.Extension;

using Domain;

using Moba.SharedUI.Interface;
using Moba.SharedUI.ViewModel;

/// <summary>
/// Records adding and removing items of a project's collections as one shared history step each (<c>FR-006</c>,
/// <c>FR-012</c>). The model list and the list of its wrappers change together; undo and redo restore the same
/// instances (so the same <c>Id</c>) at their original index. A removed item leaves references by <c>Id</c> in other
/// entities untouched, so restoring it also restores every reference.
/// </summary>
public static class SolutionHistoryEdits
{
    /// <summary>Appends <paramref name="model"/> and <paramref name="view"/> as one step and saves once.</summary>
    /// <param name="session">The session that owns the history.</param>
    /// <param name="description">Step description with the entity name, for example "Add locomotive BR 110".</param>
    /// <param name="project">The project that owns the collections.</param>
    /// <param name="models">The persisted list.</param>
    /// <param name="views">The list of wrappers (or of the same items) shown in the UI.</param>
    /// <param name="model">The new persisted item.</param>
    /// <param name="view">The new wrapper.</param>
    /// <param name="changed">Optional refresh that runs after every forward, undo and redo application.</param>
    public static void Add<TModel, TView>(
        ISolutionSession session, string description, Project project,
        IList<TModel> models, IList<TView> views, TModel model, TView view, Action? changed = null)
        where TModel : class
        where TView : class
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(view);
        if (models.Contains(model))
        {
            throw new ArgumentException("The item is already part of the collection.", nameof(model));
        }

        Run(session, description, project, new Edit<TModel, TView>(models, views, model, view, models.Count, views.Count, changed), add: true);
    }

    /// <summary>Removes <paramref name="model"/> and <paramref name="view"/> as one step and saves once.</summary>
    /// <returns><see langword="false"/> when the item is not part of the collection (nothing is recorded or changed).</returns>
    public static bool Remove<TModel, TView>(
        ISolutionSession session, string description, Project project,
        IList<TModel> models, IList<TView> views, TModel model, TView view, Action? changed = null)
        where TModel : class
        where TView : class
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(view);
        var modelIndex = models.IndexOf(model);
        if (modelIndex < 0)
        {
            return false;
        }

        var viewIndex = views.IndexOf(view);
        Run(session, description, project, new Edit<TModel, TView>(models, views, model, view, modelIndex, viewIndex < 0 ? views.Count : viewIndex, changed), add: false);
        return true;
    }

    /// <summary>Gets a refresh that renews the consist rows of every train of <paramref name="project"/> that uses the vehicle.</summary>
    public static Action RefreshConsists(ProjectViewModel project, Guid vehicleId) => () =>
    {
        foreach (var train in project.Trains.Where(train => train.Model.Vehicles.Any(vehicle => vehicle.VehicleId == vehicleId)).ToList())
        {
            train.RefreshVehicleItems();
        }
    };

    private static void Run<TModel, TView>(ISolutionSession session, string description, Project project, Edit<TModel, TView> edit, bool add)
        where TModel : class
        where TView : class
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        Action forward = add ? edit.Insert : edit.Delete;
        Action backward = add ? edit.Delete : edit.Insert;

        // A failing change rolls back through the scope: both actions tolerate a half-applied state.
        using (var scope = session.History.BeginScope(description))
        {
            session.History.Record(
                description, backward, forward, () => session.Solution.Projects.Contains(project), owner: project);
            forward();
            scope.Complete();
        }

        session.SaveSolutionInternalAsync().Observe();
    }

    private sealed class Edit<TModel, TView>(
        IList<TModel> models, IList<TView> views, TModel model, TView view, int modelIndex, int viewIndex, Action? changed)
        where TModel : class
        where TView : class
    {
        public void Insert()
        {
            if (!models.Contains(model))
            {
                models.Insert(Math.Min(modelIndex, models.Count), model);
            }

            if (!views.Contains(view))
            {
                views.Insert(Math.Min(viewIndex, views.Count), view);
            }

            changed?.Invoke();
        }

        public void Delete()
        {
            views.Remove(view);
            models.Remove(model);
            changed?.Invoke();
        }
    }
}
