using Xunit;

namespace Grimoira.Hooks.Tests;

/// <summary>Tests that measure the memory of the process run alone: another test in the same process would count too.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MemoryMeasurementCollection
{
    public const string Name = "MemoryMeasurement";
}
