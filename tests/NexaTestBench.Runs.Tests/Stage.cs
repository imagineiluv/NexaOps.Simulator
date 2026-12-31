using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;
using ConnectionState = NexaTestBench.Links.ConnectionState;

namespace NexaTestBench.Runs.Tests
{
    /// <summary>시간과 연결을 손으로 움직이는 시험장. 실제로 기다리지 않으므로 45초짜리 시험도 바로 끝난다.</summary>
    internal sealed class Stage : SynchronizationContext
    {
        private readonly ConcurrentQueue<Action> _queue = new();
        private readonly SynchronizationContext? _before = Current;

        public Stage(string profile, string mode, string scenario, Func<string, string>? edit = null)
        {
            SetSynchronizationContext(this);
            string text = File.ReadAllText(Path.Combine("profiles", profile));
            ProfileReadResult read = ProfileFile.Read(edit?.Invoke(text) ?? text);
            Assert.Empty(read.Problems);
            Profile = read.Profile!;
            Mode = Profile.Modes.Single(item => item.Id == mode);
            Desk = new(new LinkChanges(Path.Combine(Path.GetTempPath(), $"stage-{Guid.NewGuid():N}.json")), action => Post(_ => action(), null), setup =>
            {
                var link = new StageLink(setup);
                Made[setup.Link.Id] = link;
                return link;
            }, Clock);
            Plan = new(Profile, Mode, Profile.Scenarios.Single(item => item.Id == scenario));
            Items = Desk.ItemsOf(Profile, Mode);
        }

        public StageClock Clock { get; } = new();
        public Profile Profile { get; }
        public TestMode Mode { get; }
        public ScenarioPlan Plan { get; private set; }
        public LinkDesk Desk { get; }
        public IReadOnlyList<LinkItem> Items { get; }

        /// <summary>마지막으로 만든 연결.</summary>
        public Dictionary<string, StageLink> Made { get; } = new();

        public ScenarioRun Run { get; private set; } = null!;
        public Task<RunRecord> Running { get; private set; } = null!;

        public StageLink Eqp => Made["eqp"];
        public StageLink Plc => Made["plc"];
        public StageLink Tc => Made["tc"];

        /// <summary>시험에 쓰는 연결을 모두 열고 연결된 것으로 만든다.</summary>
        public Stage Connected(params (string Signal, bool On)[] signals)
        {
            foreach (LinkItem item in Items.Where(item => item.Setup.Role != LinkRole.None))
            {
                Desk.Connect(item);
                Made[item.Setup.Link.Id].Report(ConnectionState.Connected);
            }

            if (Made.TryGetValue("plc", out StageLink? plc)) plc.Turn(signals);
            Drain();
            return this;
        }

        /// <param name="alone">답할 사람 없이 시험할 때 기다릴 시간(초).</param>
        /// <param name="confirmed">실제 설비에 보내도 된다고 사람이 확인했는지.</param>
        public Stage Start(string? scenario = null, double? alone = null, bool confirmed = true)
        {
            if (scenario is not null) Plan = new(Profile, Mode, Profile.Scenarios.Single(item => item.Id == scenario));
            Run = new(Desk, Plan) { IsConfirmed = confirmed, Alone = alone is double seconds ? TimeSpan.FromSeconds(seconds) : null };
            Running = Run.RunAsync();
            Drain();
            return this;
        }

        /// <summary>시간을 보내면서 그사이에 할 일을 모두 한다.</summary>
        public void Pass(double seconds)
        {
            long end = Clock.Now + (long)Math.Round(seconds * TimeSpan.TicksPerSecond);
            Drain();
            while (Clock.Next(end)) Drain();
        }

        public void Drain()
        {
            while (_queue.TryDequeue(out Action? next)) next();
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue(() => d(state));

        public StepRecord? Of(int step) => Run.Record.Of(step - 1);

        /// <summary>시험이 끝났는지 보고 기록을 돌려준다.</summary>
        public RunRecord End()
        {
            Drain();
            // NG가 정해진 뒤에도 늦게 오는지 잠깐 더 듣는다.
            if (Run.IsListeningOn) Pass(ScenarioRun.Overtime.TotalSeconds);
            Assert.True(Running.IsCompleted, $"아직 {Run.Position + 1}단계입니다.");
            SetSynchronizationContext(_before);
            RunRecord record = Running.GetAwaiter().GetResult();
            // 표시마다 원인과 할 일이 도움말에 있다. 기다리다 넘긴 시간과 SKIP은 문제가 아니다.
            Assert.All(record.Steps.Where(step => step.Mark is not null and not "SKIP" && !step.Slow), step => Assert.True(TroubleHelp.Of(step.Mark) is not null, $"도움말에 없는 표시: {step.Mark}"));
            return record;
        }
    }
}
