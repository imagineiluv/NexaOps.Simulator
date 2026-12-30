using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.WinForms.Tests;

public sealed class StepDetailsTests
{
    private static readonly Profile Indexer = ProfileFile.Open(Path.Combine(AppContext.BaseDirectory, "profiles", "indexer.json")).Profile!;

    [Fact]
    public void A_reply_shows_its_limit_direction_and_message()
    {
        ScenarioPlan plan = Plan("all", "S02-1");
        int position = IndexOf(plan, step => step.Message == "RGET" && step.Reply);

        Dictionary<string, string> items = StepDetails.Items(plan, position).ToDictionary(item => item.Name, item => item.Value);
        MessageContent content = MessageContent.Of(plan.Scenario.Steps[plan.Visible[position]], Indexer)!;

        Assert.Equal("3초 중 0.4초", items["제한 시간"]);
        Assert.Equal("설비 EQP → CIM", items["방향"]);
        Assert.Equal("테스터가 보냄 · 판정하지 않음", items["판정 방법"]);
        Assert.Contains(StepDetails.Contents(content), item => item is { Name: "메시지", Value: "RGET", Monospace: true });
        Assert.Equal(["머리 20바이트", "본문 12바이트"], StepDetails.Raw(content).Select(item => item.Name));
    }

    [Fact]
    public void Who_judges_changes_with_the_test_mode()
    {
        static string Judge(ScenarioPlan plan) =>
            StepDetails.Items(plan, IndexOf(plan, step => step.Message == "RGET" && step.Reply)).Single(item => item.Name == "판정 방법").Value;

        Assert.Equal("테스터가 보냄 · 판정하지 않음", Judge(Plan("all", "S02-1")));
        Assert.Equal("테스터가 자동으로 판정", Judge(Plan("vendor", "S02-1")));
    }

    [Fact]
    public void Turning_every_signal_off_lowers_all_charted_signals()
    {
        ScenarioPlan plan = Plan("all", "S05-3");
        int position = IndexOf(plan, step => step.Off);

        PioTimingStep step = ScenarioChart.SignalSteps(plan).ElementAt(position);

        Assert.Equal(plan.Scenario.Wave, step.Levels.Keys);
        Assert.All(step.Levels.Values, level => Assert.False(level));
    }

    private static ScenarioPlan Plan(string mode, string scenario) =>
        new(Indexer, Indexer.Modes.First(item => item.Id == mode), Indexer.Scenarios.First(item => item.Id == scenario));

    private static int IndexOf(ScenarioPlan plan, Func<Step, bool> match) =>
        plan.Visible.Select(index => plan.Scenario.Steps[index]).ToList().FindIndex(step => match(step));
}
