using Xunit;

namespace NexaTestBench.Runs.Tests;

public class WatchOriginTests
{
    [Fact]
    public void ReuseIsNotAnOverwriteAndTextRemainsPrivate()
    {
        var values = new RunValues { Watch = [] };
        List<(string,decimal?,decimal?)> changes = [];
        values.Bound = (_,origin,before,after) => changes.Add((origin,before,after));
        values.Keep("Code","123","321",true,"receive");
        values.Keep("Code","123","777",true,"receive");
        Assert.Equal("321",values.Find("Code","123"));
        values.Keep("Code","456","654",true);
        values.Keep("Code","sample","private barcode",true);
        Assert.Equal(3,changes.Count);
        Assert.Equal(("receive",(decimal?)null,(decimal?)321),changes[0]);
        Assert.Equal(("rebind",(decimal?)321,(decimal?)654),changes[1]);
        Assert.Equal(("rebind",(decimal?)654,(decimal?)null),changes[2]);
        Assert.Null(values.WritableType("Code"));
    }

    [Theory]
    [InlineData("apiKey")]
    [InlineData("Token")]
    [InlineData("bad\nfield")]
    [InlineData("암호")]
    public void SensitiveNamesAreExcluded(string name) => Assert.False(ScenarioRun.SafeWatchName(name));
}
