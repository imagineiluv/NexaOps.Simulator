using System;
using System.Collections.Generic;
using Xunit;

namespace NexaTestBench.ConsoleHost.Tests {

public sealed class DebugConditionTests
{
    [Theory]
    [InlineData("tag.Ready == true AND (var.Count >= 2 OR step.index == 0)",true)]
    [InlineData("NOT tag.Ready == true OR var.Count < -1.5",false)]
    [InlineData("var.Count == 3 OR tag.Ready != false AND step.index != 0",true)]
    [InlineData("var.Count == 2 OR var.Unknown < 1",true)]
    public void Evaluates_only_referenced_values(string expression,bool expected)
    {
        var snapshot = new Dictionary<string,decimal> { ["tag.Ready"]=1, ["var.Count"]=2, ["step.index"]=1 };
        Assert.Equal(expected,new DebugCondition(expression).Matches(snapshot));
    }

    [Theory]
    [InlineData("var.Count = 1")]
    [InlineData("call()")]
    [InlineData("step.index == 1; print()")]
    [InlineData("tag.X == true AND")]
    [InlineData("(var.X > 2")]
    [InlineData("var.Count == 1 + 2")]
    public void Rejects_invalid_or_executable_syntax(string expression) =>
        Assert.Throws<ArgumentException>(() => new DebugCondition(expression));

    [Fact]
    public void Missing_data_is_not_false_or_zero() =>
        Assert.Throws<KeyNotFoundException>(() => new DebugCondition("tag.Ready == false").Matches(new Dictionary<string,decimal>()));
}
}
