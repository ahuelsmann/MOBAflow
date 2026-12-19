// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Domain;

/// <summary>
/// Project - Pure Data Object.
/// Business logic (validation, persistence) belongs in Application Layer (Backend/Services).
/// </summary>
public class Project
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Project"/> class with empty collections.
    /// </summary>
    public Project()
    {
        Id = Guid.NewGuid();
        Locomotives = [];
        PassengerWagons = [];
        GoodsWagons = [];
        Trains = [];
        Matrices = [];
        Workflows = [];
        Journeys = [];
        Stations = [];
        TimetableServices = [];
        LocomotiveWhistleRules = [];
        AutomationScenarios = [];
        FeedbackSources = [];
        FeedbackVehicleBindings = [];
        Interlocking = new InterlockingDefinition();
    }

    /// <summary>Gets or sets the stable project identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Gets or sets the project name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Z21 command station this project controls.
    /// </summary>
    public Z21Endpoint Z21 { get; set; } = new();

    /// <summary>
    /// Gets or sets the locomotives belonging to this project.
    /// </summary>
    public List<Locomotive> Locomotives { get; set; }

    /// <summary>
    /// Gets or sets the passenger wagons belonging to this project.
    /// </summary>
    public List<PassengerWagon> PassengerWagons { get; set; }

    /// <summary>
    /// Gets or sets the goods wagons belonging to this project.
    /// </summary>
    public List<GoodsWagon> GoodsWagons { get; set; }

    /// <summary>
    /// Gets or sets the trains defined in this project.
    /// </summary>
    public List<Train> Trains { get; set; }

    /// <summary>
    /// Gets or sets the 5x5 matrix images defined in this project.
    /// </summary>
    public List<MatrixImage> Matrices { get; set; }

    /// <summary>
    /// Gets or sets the workflows available in this project.
    /// </summary>
    public List<Workflow> Workflows { get; set; }

    /// <summary>
    /// Gets or sets the journeys defined in this project.
    /// </summary>
    public List<Journey> Journeys { get; set; }

    /// <summary>
    /// Gets or sets the stations defined in this project.
    /// </summary>
    public List<Station> Stations { get; set; }

    /// <summary>
    /// Gets or sets the dated timetable service definitions for this project.
    /// </summary>
    public List<TimetableService> TimetableServices { get; set; }

    /// <summary>
    /// Gets or sets project-wide timetable validation policy.
    /// </summary>
    public TimetablePolicy TimetablePolicy { get; set; } = new();

    /// <summary>
    /// Optional feedback-triggered locomotive function rules.
    /// Empty by default so projects created before the feature remain compatible.
    /// </summary>
    public List<LocomotiveWhistleRule> LocomotiveWhistleRules { get; set; }

    /// <summary>
    /// Optional reusable automation testbench scenario definitions for this project.
    /// Empty by default so projects created before the feature remain compatible.
    /// </summary>
    public List<AutomationScenario> AutomationScenarios { get; set; }

    /// <summary>
    /// Optional modular feedback source definitions configured for this project.
    /// When empty, the runtime synthesizes the default 1:1 Z21 R-BUS occupancy source.
    /// </summary>
    public List<FeedbackSourceDefinition> FeedbackSources
    {
        get;
        set => field = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// Optional bindings from technical tag/camera identifiers to project locomotives.
    /// </summary>
    public List<FeedbackVehicleBinding> FeedbackVehicleBindings
    {
        get;
        set => field = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// Gets or sets the shared operational definitions for turnout and signal control and block observations.
    /// </summary>
    public InterlockingDefinition Interlocking { get; set; }

    /// <summary>
    /// Signal-box presentation containing symbols and their visual topology.
    /// </summary>
    public SignalBoxPlan? SignalBoxPlan { get; set; }

    /// <summary>
    /// Physical track plan for this project (Piko A-Gleis segments + port connections).
    /// </summary>
    public TrackPlanDocument? TrackPlan { get; set; }

    /// <summary>
    /// Finds the positions in <see cref="Workflows"/> whose identifier is empty or repeats an earlier
    /// workflow identifier.
    /// </summary>
    public IReadOnlySet<int> FindWorkflowsWithInvalidIds()
    {
        var invalid = new HashSet<int>();
        var ids = new HashSet<Guid>();
        for (var index = 0; index < Workflows.Count; index++)
        {
            var id = Workflows[index].Id;
            if (id == Guid.Empty || !ids.Add(id))
                invalid.Add(index);
        }

        return invalid;
    }
}
