using System.Collections.ObjectModel;

namespace EHR.LightweightPeer;

/// <summary>
/// Explicit offline catalogue selection, not detected ShipStatus or a live map claim.
/// None retains raw map-task indices only. Unknown selections are rejected.
/// </summary>
public enum OfflineTaskCatalogueProfile { None, ImpostorPc19Skeld }

/// <summary>Only the types present in the pinned Skeld catalogue. Values are TaskTypes, not map indices.</summary>
public enum OfflineSkeldTaskType : byte
{
    SubmitScan = 0, PrimeShields = 1, FuelEngines = 2, ChartCourse = 3,
    StartReactor = 4, SwipeCard = 5, ClearAsteroids = 6, UploadData = 7,
    InspectSample = 8, EmptyChute = 9, EmptyGarbage = 10, AlignEngineOutput = 11,
    FixWiring = 12, CalibrateDistributor = 13, DivertPower = 14, UnlockManifolds = 15,
    CleanO2Filter = 18, StabilizeSteering = 21, VentCleaning = 60
}

/// <summary>
/// TaskId is the assignment's sequential instance ID; MapTaskIndex is the received byte.
/// CatalogueType is a conditional static lookup, never a puzzle state, answer, destination or permission.
/// </summary>
public readonly record struct OfflineOwnTaskAssignmentEntry(
    uint TaskId, byte MapTaskIndex, OfflineSkeldTaskType? CatalogueType);

/// <summary>
/// Immutable own receive assignment. A repeat is a replacement with a new local sequence.
/// Retained copies are historical and must be checked against the current own-actor getter.
/// </summary>
public sealed class OfflineOwnTaskAssignmentObservation
{
    internal OfflineOwnTaskAssignmentObservation(IEnumerable<OfflineOwnTaskAssignmentEntry> entries,
        long deliveryOrdinal, long assignmentSequence, OfflineTaskCatalogueProfile catalogue)
    {
        Entries = Array.AsReadOnly(entries.ToArray());
        DeliveryOrdinal = deliveryOrdinal;
        AssignmentSequence = assignmentSequence;
        CatalogueProfile = catalogue;
    }

    public ReadOnlyCollection<OfflineOwnTaskAssignmentEntry> Entries { get; }
    public long DeliveryOrdinal { get; }
    public long AssignmentSequence { get; }
    public string AssignmentSourceRevision => ProtocolProfile.ImpostorRevision;
    public OfflineTaskCatalogueProfile CatalogueProfile { get; }
    public string? CatalogueSourceRevision => CatalogueProfile == OfflineTaskCatalogueProfile.ImpostorPc19Skeld
        ? ProtocolProfile.ImpostorRevision : null;
    public bool ObservationOnly => true;

    internal bool Matches(OfflineOwnTasksObservation? progress) => progress is not null
        && progress.Entries.Count == Entries.Count
        && progress.Entries.Select((entry, index) => entry.TaskId == (uint)index).All(match => match);
}

internal static class OfflineTaskCatalogue
{
    // Protocol facts only: pinned Data/maps/Skeld/tasks.json joined with enums/TaskTypes.json.
    // There are multiple distinct UploadData and DivertPower map entries. Do not deduplicate them.
    internal static OfflineSkeldTaskType ReadSkeld(byte mapTaskIndex) => mapTaskIndex switch
    {
        0 => OfflineSkeldTaskType.SwipeCard,
        1 => OfflineSkeldTaskType.FixWiring,
        2 => OfflineSkeldTaskType.ClearAsteroids,
        3 => OfflineSkeldTaskType.AlignEngineOutput,
        4 => OfflineSkeldTaskType.SubmitScan,
        5 => OfflineSkeldTaskType.InspectSample,
        6 => OfflineSkeldTaskType.FuelEngines,
        7 => OfflineSkeldTaskType.StartReactor,
        8 => OfflineSkeldTaskType.EmptyChute,
        9 => OfflineSkeldTaskType.EmptyGarbage,
        10 or 15 or 17 or 19 or 20 => OfflineSkeldTaskType.UploadData,
        11 => OfflineSkeldTaskType.CalibrateDistributor,
        12 => OfflineSkeldTaskType.ChartCourse,
        13 => OfflineSkeldTaskType.CleanO2Filter,
        14 => OfflineSkeldTaskType.UnlockManifolds,
        16 => OfflineSkeldTaskType.StabilizeSteering,
        18 => OfflineSkeldTaskType.PrimeShields,
        >= 21 and <= 28 => OfflineSkeldTaskType.DivertPower,
        29 => OfflineSkeldTaskType.VentCleaning,
        _ => throw new PeerProtocolException("Task index is absent from the explicitly selected offline Skeld catalogue.")
    };
}
