using AiMedical.Domain;
using Xunit;

namespace AiMedical.UnitTests;

public sealed class ScaffoldSmokeTests
{
    [Fact]
    public void SolutionScaffold_LoadsCoreAssemblies()
    {
        Assert.NotNull(typeof(DomainAssemblyMarker).Assembly.FullName);
    }
}
