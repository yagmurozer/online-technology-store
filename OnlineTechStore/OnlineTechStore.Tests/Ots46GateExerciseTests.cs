using Xunit;

namespace OnlineTechStore.Tests;

public sealed class Ots46GateExerciseTests
{
    [Fact]
    public void ControlledFailure_BlocksDependentJob()
    {
        throw new System.InvalidOperationException(
            "OTS-46 controlled CI exercise only");
    }
}
