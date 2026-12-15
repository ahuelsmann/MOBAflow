// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.ViewModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Backend.Simulation;

using Domain;

using Interface;

using Moba.SharedUI.Service;

using System.Collections.ObjectModel;
using System.Net;

/// <summary>
/// ViewModel wrapper for Project model that maintains a hierarchical collection structure
/// for TreeView binding. Must be manually refreshed when model changes (models don't fire events).
/// </summary>
public sealed partial class ProjectViewModel : ObservableObject, IViewModelWrapper<Project>
{
    #region Fields
    // Model
    /// <summary>
    /// Gets the underlying project domain model represented by this ViewModel.
    /// </summary>
    public Project Model { get; }

    // Services passed to the nested workflow ViewModels
    private readonly SolutionViewModelServices _services;

    // Properties (ObservableProperty fields)
    [ObservableProperty]
    private string _name;

    // Statistics (computed from collections)
    /// <summary>
    /// Gets the number of journeys contained in this project.
    /// </summary>
    public int JourneyCount => Journeys.Count;
    public int StationCount => Stations.Count;
    /// <summary>
    /// Gets the number of workflows contained in this project.
    /// </summary>
    public int WorkflowCount => Workflows.Count;
    /// <summary>
    /// Gets the number of trains contained in this project.
    /// </summary>
    public int TrainCount => Trains.Count;
    /// <summary>
    /// Gets the number of locomotives contained in this project.
    /// </summary>
    public int LocomotiveCount => Locomotives.Count;
    /// <summary>
    /// Gets the number of wagons contained in this project.
    /// </summary>
    public int WagonCount => Wagons.Count;

    /// <summary>
    /// Gets the number of automation testbench scenarios contained in this project.
    /// </summary>
    public int AutomationScenarioCount => AutomationScenarios.Count;
    #endregion

    partial void OnNameChanged(string value)
    {
        // Synchronize back to Model
        Model.Name = value;
    }

    /// <summary>
    /// Gets or sets the IP address of the Z21 this project controls; empty when none is assigned.
    /// A different address clears the remembered serial number.
    /// </summary>
    public string Z21IpAddress
    {
        get => Model.Z21.IpAddress;
        set
        {
            if (SetProperty(Model.Z21.IpAddress, value?.Trim() ?? string.Empty, Model.Z21, (z21, ip) => z21.IpAddress = ip))
            {
                Z21SerialNumber = null;
                OnPropertyChanged(nameof(Z21Summary));
                OnPropertyChanged(nameof(IsZ21Simulated));
                RemoveZ21Command.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// Gets or sets the UDP port of the Z21 this project controls.
    /// </summary>
    public int Z21Port
    {
        get => Model.Z21.Port;
        set
        {
            if (SetProperty(Model.Z21.Port, value, Model.Z21, (z21, port) => z21.Port = port))
            {
                OnPropertyChanged(nameof(Z21Summary));
            }
        }
    }

    /// <summary>
    /// Gets or sets the serial number of the assigned Z21, when it is known from a network search.
    /// </summary>
    public uint? Z21SerialNumber
    {
        get => Model.Z21.SerialNumber;
        set => SetProperty(Model.Z21.SerialNumber, value, Model.Z21, (z21, serialNumber) => z21.SerialNumber = serialNumber);
    }

    /// <summary>
    /// Gets a short description of the assigned Z21 for lists.
    /// </summary>
    public string Z21Summary => Z21IpAddress switch
    {
        null or "" => "No Z21 assigned",
        _ when IsZ21Simulated => "Simulated Z21 (no hardware)",
        _ => $"Z21 {Z21IpAddress}:{Z21Port}"
    };

    /// <summary>
    /// Gets a value indicating whether the project uses the simulated Z21 (192.0.2.21) rather than a real command
    /// station. Other addresses of the reserved simulation range are not the simulator.
    /// </summary>
    public bool IsZ21Simulated => IsSimulatorAddress(Z21IpAddress);

    /// <summary>
    /// Gets the name screen readers announce for the project in lists: its name and its Z21, with the simulated Z21
    /// named as such. It raises no change notification of its own, because the session saves the project on every
    /// project property change; views bind <see cref="FormatAccessibleName"/> to the source properties instead.
    /// </summary>
    public string AccessibleName => FormatAccessibleName(Name, Z21IpAddress, Z21Summary);

    private static bool IsSimulatorAddress(string? address) =>
        !string.IsNullOrWhiteSpace(address)
        && IPAddress.TryParse(address.Trim(), out var parsed)
        && SimulatedZ21Address.IsSimulator(parsed);

    /// <summary>Formats <see cref="AccessibleName"/> from the properties it depends on.</summary>
    /// <param name="name">The project name.</param>
    /// <param name="z21IpAddress">The address of the project's Z21.</param>
    /// <param name="z21Summary">The project's <see cref="Z21Summary"/>.</param>
    public static string FormatAccessibleName(string? name, string? z21IpAddress, string? z21Summary) =>
        IsSimulatorAddress(z21IpAddress)
            ? $"{name}, Simulated Z21, no hardware"
            : $"{name}, {z21Summary}";

    /// <summary>
    /// Returns <see cref="AccessibleName"/>: WinUI list items read the item's text from it before the template's
    /// automation name.
    /// </summary>
    public override string ToString() => AccessibleName;

    /// <summary>
    /// Removes the Z21 assignment so the Z21 can be assigned to another project.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasZ21))]
    private void RemoveZ21()
    {
        // Address, serial number and port are one operator action, so one Undo step restores all of them.
        using var scope = HistoryScopeFactory?.Invoke($"Remove Z21 from project {Name}");
        // The serial number goes first: replaying the address change clears it too, and Undo must end with the old value.
        Z21SerialNumber = null;
        Z21IpAddress = string.Empty;
        Z21Port = Z21Endpoint.DefaultPort;
        scope?.Complete();
    }

    /// <summary>
    /// Gets or sets the factory the session sets so multi-property edits of this project become one history step;
    /// without a session (for example on mobile) edits are not grouped.
    /// </summary>
    internal Func<string, ISolutionHistoryScope>? HistoryScopeFactory { get; set; }

    private bool HasZ21() => !string.IsNullOrEmpty(Z21IpAddress);

    /// <summary>
    /// Hierarchical collection of Journey ViewModels.
    /// Manually synced with Model.Journeys via Refresh().
    /// </summary>
    public ObservableCollection<JourneyViewModel> Journeys { get; } = [];

    public ObservableCollection<StationViewModel> Stations { get; } = [];

    /// <summary>
    /// Hierarchical collection of Workflow ViewModels.
    /// Manually synced with Model.Workflows via Refresh().
    /// </summary>
    public ObservableCollection<WorkflowViewModel> Workflows { get; } = [];

    /// <summary>
    /// Hierarchical collection of Train ViewModels.
    /// Manually synced with Model.Trains via Refresh().
    /// </summary>
    public ObservableCollection<TrainViewModel> Trains { get; } = [];

    /// <summary>
    /// Hierarchical collection of Locomotive ViewModels.
    /// Manually synced with Model.Locomotives via Refresh().
    /// </summary>
    public ObservableCollection<LocomotiveViewModel> Locomotives { get; } = [];

    /// <summary>
    /// Hierarchical collection of Wagon ViewModels (combined PassengerWagons and GoodsWagons).
    /// Manually synced with Model via Refresh().
    /// </summary>
    public ObservableCollection<WagonViewModel> Wagons { get; } = [];

    /// <summary>
    /// Separate collection for PassengerWagon ViewModels (for Train Tab UI).
    /// </summary>
    public ObservableCollection<PassengerWagonViewModel> PassengerWagons { get; } = [];

    /// <summary>
    /// Separate collection for GoodsWagon ViewModels (for Train Tab UI).
    /// </summary>
    public ObservableCollection<GoodsWagonViewModel> GoodsWagons { get; } = [];

    /// <summary>
    /// Hierarchical collection of Automation Scenario ViewModels.
    /// Manually synced with Model.AutomationScenarios via Refresh().
    /// </summary>
    public ObservableCollection<AutomationScenarioViewModel> AutomationScenarios { get; } = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ProjectViewModel"/> class for the given project.
    /// </summary>
    /// <param name="model">The project domain model.</param>
    /// <param name="services">Services used by the nested workflow ViewModels.</param>
    public ProjectViewModel(Project model, SolutionViewModelServices services)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(services);
        Model = model;
        _services = services;
        _name = model.Name;  // Initialize from Model
        Refresh();

        Journeys.CollectionChanged += (_, _) => NotifyStatisticsChanged();
        Stations.CollectionChanged += (_, _) => NotifyStatisticsChanged();
        Workflows.CollectionChanged += (_, _) => NotifyStatisticsChanged();
        Trains.CollectionChanged += (_, _) => NotifyStatisticsChanged();
        Locomotives.CollectionChanged += (_, _) => NotifyStatisticsChanged();
        Wagons.CollectionChanged += (_, _) => NotifyStatisticsChanged();
        AutomationScenarios.CollectionChanged += (_, _) => NotifyStatisticsChanged();
    }

    private void NotifyStatisticsChanged()
    {
        OnPropertyChanged(nameof(JourneyCount));
        OnPropertyChanged(nameof(StationCount));
        OnPropertyChanged(nameof(WorkflowCount));
        OnPropertyChanged(nameof(TrainCount));
        OnPropertyChanged(nameof(LocomotiveCount));
        OnPropertyChanged(nameof(WagonCount));
        OnPropertyChanged(nameof(AutomationScenarioCount));
    }

    /// <summary>
    /// Refreshes all collections from the model. Call this after model changes.
    /// Simple rebuild approach - performance is not critical (called rarely on Load/Save).
    /// </summary>
    public void Refresh()
    {
        // Update scalar properties from Model
        Name = Model.Name;

        // Clear and rebuild all collections
        Journeys.Clear();
        foreach (var j in Model.Journeys)
            Journeys.Add(new JourneyViewModel(j, Model));

        Stations.Clear();
        foreach (var station in Model.Stations)
            Stations.Add(new StationViewModel(station, Model));

        RefreshWorkflows();
        RefreshAutomationScenarios();

        Trains.Clear();
        foreach (var train in Model.Trains)
            Trains.Add(new TrainViewModel(train, this));

        Locomotives.Clear();
        foreach (var l in Model.Locomotives)
            Locomotives.Add(new LocomotiveViewModel(l));

        // Wagons: Combine PassengerWagons and GoodsWagons
        Wagons.Clear();
        foreach (var pw in Model.PassengerWagons)
            Wagons.Add(new PassengerWagonViewModel(pw));
        foreach (var gw in Model.GoodsWagons)
            Wagons.Add(new GoodsWagonViewModel(gw));

        // Separate collections for Train Tab UI
        PassengerWagons.Clear();
        foreach (var pw in Model.PassengerWagons)
            PassengerWagons.Add(new PassengerWagonViewModel(pw));

        GoodsWagons.Clear();
        foreach (var gw in Model.GoodsWagons)
            GoodsWagons.Add(new GoodsWagonViewModel(gw));

        NotifyStatisticsChanged();
    }

    /// <summary>Adds a workflow model and its authoritative wrapper to this project.</summary>
    public WorkflowViewModel AddWorkflow(Workflow workflow)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        Model.Workflows.Add(workflow);
        var viewModel = CreateWorkflowViewModel(workflow);
        Workflows.Add(viewModel);
        return viewModel;
    }

    private void RefreshWorkflows()
    {
        var existing = Workflows.ToList();
        var ordered = new List<WorkflowViewModel>(Model.Workflows.Count);
        foreach (var workflow in Model.Workflows)
        {
            var viewModel = existing.FirstOrDefault(candidate => ReferenceEquals(candidate.Model, workflow));
            ordered.Add(viewModel != null
                ? viewModel
                : CreateWorkflowViewModel(workflow));
        }

        for (var index = 0; index < ordered.Count; index++)
        {
            if (index < Workflows.Count && ReferenceEquals(Workflows[index], ordered[index]))
            {
                continue;
            }

            var existingIndex = Workflows.IndexOf(ordered[index]);
            if (existingIndex >= 0)
            {
                Workflows.Move(existingIndex, index);
            }
            else
            {
                Workflows.Insert(index, ordered[index]);
            }
        }

        while (Workflows.Count > ordered.Count)
        {
            Workflows.RemoveAt(Workflows.Count - 1);
        }
    }

    /// <summary>
    /// Creates the authoritative wrapper of <paramref name="workflow"/> without adding it to this project, so a history
    /// step can insert model and wrapper together.
    /// </summary>
    public WorkflowViewModel CreateWorkflowViewModel(Workflow workflow) =>
        new(workflow, _services);

    /// <summary>
    /// Creates the authoritative wrapper of <paramref name="scenario"/> without adding it to this project, so a history
    /// step can insert model and wrapper together.
    /// </summary>
    public static AutomationScenarioViewModel CreateAutomationScenarioViewModel(AutomationScenario scenario) =>
        new(scenario);

    private void RefreshAutomationScenarios()
    {
        var existing = AutomationScenarios.ToList();
        var ordered = new List<AutomationScenarioViewModel>(Model.AutomationScenarios.Count);
        foreach (var scenario in Model.AutomationScenarios)
        {
            var viewModel = existing.FirstOrDefault(candidate => ReferenceEquals(candidate.Model, scenario));
            if (viewModel is not null)
            {
                viewModel.Refresh();
                ordered.Add(viewModel);
            }
            else
            {
                ordered.Add(CreateAutomationScenarioViewModel(scenario));
            }
        }

        for (var index = 0; index < ordered.Count; index++)
        {
            if (index < AutomationScenarios.Count && ReferenceEquals(AutomationScenarios[index], ordered[index]))
            {
                continue;
            }

            var existingIndex = AutomationScenarios.IndexOf(ordered[index]);
            if (existingIndex >= 0)
            {
                AutomationScenarios.Move(existingIndex, index);
            }
            else
            {
                AutomationScenarios.Insert(index, ordered[index]);
            }
        }

        while (AutomationScenarios.Count > ordered.Count)
        {
            AutomationScenarios.RemoveAt(AutomationScenarios.Count - 1);
        }
    }
}
