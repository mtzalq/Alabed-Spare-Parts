namespace Alabed.Composition;

/// <summary>Startup result, not a claim that false from the trial seeder meant success.</summary>
public sealed class TrainingSeedState
{
    public bool BlockedByMissingMain { get; internal set; }
}
