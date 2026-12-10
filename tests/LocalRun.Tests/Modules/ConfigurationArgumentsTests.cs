namespace LocalRun.Tests.Modules;

using LocalRun.Core.Modules;

public class ConfigurationArgumentsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoConfiguration_LeavesDotnetsDefault(string? configuration)
    {
        var arguments = ConfigurationArguments.Of(configuration);

        Assert.Equal(string.Empty, arguments.Build);
        Assert.Equal(string.Empty, arguments.Restore);
    }

    [Fact]
    public void AConfiguration_IsCForBuildSteps_AndAPropertyForRestore()
    {
        var arguments = ConfigurationArguments.Of("Debug");

        Assert.Equal(" -c \"Debug\"", arguments.Build);
        Assert.Equal(" -p:Configuration=\"Debug\"", arguments.Restore);
    }
}
