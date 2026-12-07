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
    /// <param name="removeGuard">
    /// Optional check that returns the reason when removing the item is not allowed right now (for example a
    /// runtime-controlled locomotive); it guards every removal, so also the undo of this add.
    /// </param>
    /// <param name="onSaveFailed">Optional handler for a failed save after the step (logging or a visible message).</param>
    public static void Add<TModel, TView>(
        ISolutionSession session, string description, Project project,
        IList<TModel> models, IList<TView> views, TModel model, TView view, Action? changed = null,
        Func<string?>? removeGuard = null, Action<Exception>? onSaveFailed = null)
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

        Run(session, description, project, new Edit<TModel, TView>(models, views, model, view, models.Count, views.Count, changed), add: true, removeGuard, onSaveFailed);
    }

    /// <summary>Removes <paramref name="model"/> and <paramref name="view"/> as one step and saves once.</summary>
    /// <returns>
    /// <see langword="false"/> when the item or its wrapper is not part of the collections or <paramref name="removeGuard"/>
    /// forbids the removal (nothing is recorded or changed).
    /// </returns>
    public static bool Remove<TModel, TView>(
        ISolutionSession session, string description, Project project,
        IList<TModel> models, IList<TView> views, TModel model, TView view, Action? changed = null,
        Func<string?>? removeGuard = null, Action<Exception>? onSaveFailed = null)
        where TModel : class
        where TView : class
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(view);
        var (modelIndex, viewIndex) = (models.IndexOf(model), views.IndexOf(view));
        if (modelIndex < 0 || viewIndex < 0 || removeGuard?.Invoke() is not null)
        {
            return false;
        }

        Run(session, description, project, new Edit<TModel, TView>(models, views, model, view, modelIndex, viewIndex, changed), add: false, removeGuard, onSaveFailed);
        return true;
    }

    /// <summary>
    /// Appends a wrapper whose persisted list is derived from the wrapper list itself (the actions of a workflow are
    /// written back from their editors), as one step.
    /// </summary>
    public static void AddWrapper<TView>(
        ISolutionSession session, string description, Project project, IList<TView> views, TView view,
        Action? changed = null, Func<string?>? removeGuard = null, Action<Exception>? onSaveFailed = null)
        where TView : class =>
        Add(session, description, project, views, views, view, view, changed, removeGuard, onSaveFailed);

    /// <summary>Removes a wrapper whose persisted list is derived from the wrapper list as one step.</summary>
    /// <returns><see langword="false"/> when nothing was removed (see <see cref="Remove{TModel, TView}"/>).</returns>
    public static bool RemoveWrapper<TView>(
        ISolutionSession session, string description, Project project, IList<TView> views, TView view,
        Action? changed = null, Func<string?>? removeGuard = null, Action<Exception>? onSaveFailed = null)
        where TView : class =>
        Remove(session, description, project, views, views, view, view, changed, removeGuard, onSaveFailed);

    /// <summary>Gets a refresh that renews the consist rows of every train of <paramref name="project"/> that uses the vehicle.</summary>
    public static Action RefreshConsists(ProjectViewModel project, Guid vehicleId) => () =>
    {
        foreach (var train in project.Trains.Where(train => train.Model.Vehicles.Any(vehicle => vehicle.VehicleId == vehicleId)).ToList())
        {
            train.RefreshVehicleItems();
        }
    };

    private static void Run<TModel, TView>(ISolutionSession session, string description, Project project, Edit<TModel, TView> edit, bool add,
        Func<string?>? removeGuard, Action<Exception>? onSaveFailed)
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
            // Undo of an add and redo of a delete remove the item: the guard can veto them without dropping the step.
            session.History.Record(
                description, backward, forward, () => session.Solution.Projects.Contains(project), owner: project,
                blockedReason: isUndo => add == isUndo ? removeGuard?.Invoke() : null);
            forward();
            scope.Complete();
        }

        // Suppressed auto-save (loading, batch edits) stays suppressed for steps too.
        // The runtime works on its own snapshot of the project: it must see an added or removed item right away.
        // Undo and redo refresh it through the history (StepApplied); only the forward step is announced here.
        if (!session.IsAutoSaveSuppressed)
        {
            session.NotifyProjectEdited(project);
            session.SaveSolutionInternalAsync().Observe(onSaveFailed);
        }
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
