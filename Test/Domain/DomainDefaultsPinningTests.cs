// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Domain;

using Moba.Domain;
using Moba.Domain.Enum;

/// <summary>
/// Pins domain default values, guard messages and boundary behaviour so the Domain mutation lane (#583)
/// notices blanked defaults, flipped booleans and weakened guards.
/// </summary>
[TestFixture]
internal static class DomainDefaultsPinningTests
{
    [Test]
    public static void Constructors_UseDocumentedDefaultNames()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(new City().Name, Is.EqualTo("New City"));
            Assert.That(new Locomotive().Name, Is.EqualTo("New Locomotive"));
            Assert.That(new Wagon().Name, Is.EqualTo("New Wagon"));
            Assert.That(new GoodsWagon().Name, Is.EqualTo("New Wagon"));
            Assert.That(new PassengerWagon().Name, Is.EqualTo("New Wagon"));
            Assert.That(new Station().Name, Is.EqualTo("New Station"));
        }
    }

    [Test]
    public static void StringProperties_DefaultToEmpty()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(new Station().PlatformTag, Is.EqualTo(string.Empty));
            Assert.That(new Details().Description, Is.EqualTo(string.Empty));
            Assert.That(new LocomotiveCategory().Category, Is.EqualTo(string.Empty));
            Assert.That(new TimetableService().ServiceNumber, Is.EqualTo(string.Empty));
            Assert.That(new TimetableService().Name, Is.EqualTo(string.Empty));
            Assert.That(new TrackPlanSegment().Code, Is.EqualTo(string.Empty));
            Assert.That(new TrackPlanConnection().SourcePort, Is.EqualTo(string.Empty));
            Assert.That(new TrackPlanConnection().TargetPort, Is.EqualTo(string.Empty));
            Assert.That(new WorkflowAction().Name, Is.EqualTo(string.Empty));
        }
    }

    [Test]
    public static void TrackPlanDocument_DefaultLibrary_IsPikoA()
    {
        Assert.That(new TrackPlanDocument().LibraryId, Is.EqualTo("piko-a"));
    }

    [Test]
    public static void JourneyEvent_IsEnabledByDefault()
    {
        Assert.That(new JourneyEvent().Enabled, Is.True);
    }

    [Test]
    public static void Wagons_UseNoneAsDefaultClassification()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(new GoodsWagon().Cargo, Is.EqualTo(CargoType.None));
            Assert.That(new PassengerWagon().WagonClass, Is.EqualTo(PassengerClass.None));
        }
    }

    [Test]
    public static void ResolveStopTransition_NextAtLastStop_ReturnsNullInsteadOfThrowing()
    {
        var journey = new Journey();
        journey.Stations.Add(new Station());
        journey.Stations.Add(new Station());
        var next = new JourneyStopTransition { Mode = JourneyStopTransitionMode.Next };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(journey.ResolveStopTransition(0, next), Is.EqualTo(1));
            Assert.That(journey.ResolveStopTransition(1, next), Is.Null);
        }
    }

    [Test]
    public static void ResolveStopTransition_UnknownTarget_ThrowsWithDescriptiveMessage()
    {
        var journey = new Journey();
        journey.Stations.Add(new Station());
        var specific = new JourneyStopTransition { Mode = JourneyStopTransitionMode.SpecificStation, StationId = Guid.NewGuid() };

        var exception = Assert.Throws<InvalidOperationException>(() => journey.ResolveStopTransition(0, specific));
        Assert.That(exception!.Message, Is.EqualTo("The configured target stop does not exist in the current journey"));
    }

    [Test]
    public static void ResolveStopTransition_SpecificStationMatchingLastStop_ReturnsItsIndex()
    {
        var journey = new Journey();
        var last = new Station();
        journey.Stations.Add(new Station());
        journey.Stations.Add(last);
        var specific = new JourneyStopTransition { Mode = JourneyStopTransitionMode.SpecificStation, StationId = last.Id };

        Assert.That(journey.ResolveStopTransition(0, specific), Is.EqualTo(1));
    }

    [Test]
    public static void SetFunctionSymbol_PadsGapsWithEmptyEntries()
    {
        var locomotive = new Locomotive();

        var changed = locomotive.SetFunctionSymbol(2, "light.png");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(changed, Is.True);
            Assert.That(locomotive.FunctionSymbols, Is.EqualTo(new[] { string.Empty, string.Empty, "light.png" }));
        }
    }

    [Test]
    public static async Task LoadAsync_InvalidPath_ThrowsDescriptiveExceptions()
    {
        var solution = new Solution();

        var blank = await Assert.ThrowsAsync<ArgumentException>(() => solution.LoadAsync("  ")).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(blank!.Message, Does.StartWith("filePath is required"));
            Assert.That(blank.ParamName, Is.EqualTo("filePath"));
        }

        var missingPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.json");
        var missing = await Assert.ThrowsAsync<FileNotFoundException>(() => solution.LoadAsync(missingPath)).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(missing!.Message, Does.StartWith("Solution file not found"));
            Assert.That(missing.FileName, Is.EqualTo(missingPath));
        }

        var nullFile = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(nullFile, "null").ConfigureAwait(false);
        try
        {
            var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => solution.LoadAsync(nullFile)).ConfigureAwait(false);
            Assert.That(failed!.Message, Is.EqualTo("Failed to deserialize solution file"));
        }
        finally
        {
            File.Delete(nullFile);
        }
    }

    [Test]
    public static void WorkflowAction_HasPayload_ReflectsDeclaredTypePayload()
    {
        var withoutPayload = new WorkflowAction { Type = ActionType.Command };
        var withPayload = new WorkflowAction { Type = ActionType.Command, Command = new CommandActionPayload() };
        var undeclared = new WorkflowAction { Type = (ActionType)(-1), Command = new CommandActionPayload() };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(withoutPayload.HasPayload, Is.False);
            Assert.That(withPayload.HasPayload, Is.True);
            Assert.That(undeclared.HasPayload, Is.False);
        }
    }
}
