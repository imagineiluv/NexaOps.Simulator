using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NexaFramework.Design.ViewModels;
using NexaFramework.Design.Wpf;
using NexaSimulator.Desktop;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>묻는 창(Questions): 무엇을 잃는지 적었는지, Enter와 Esc가 어느 단추인지.</summary>
    [Collection(WpfCollection.Name)]
    public sealed class QuestionTests
    {
        private readonly WpfThread _wpf;

        public QuestionTests(WpfThread wpf) => _wpf = wpf;

        private static DialogQuestion Make(string name) => name switch
        {
            "SaveSmd" => Questions.SaveSmd("example.smd"),
            "SaveScenarios" => Questions.SaveScenarios(new[] { "LOT 진행" }),
            "DeleteMessages" => Questions.DeleteMessages(new[] { Message("S6F11_LotStarted") }),
            "DeleteScenario" => Questions.DeleteScenario("LOT 진행", @"C:\work\lot.scenario.yaml", true),
            "OverwriteScenario" => Questions.OverwriteScenario(@"C:\work\lot.scenario.yaml"),
            "SaveWithoutComments" => Questions.SaveWithoutComments(@"C:\work\lot.scenario.yaml"),
            "MakeSimulation" => Questions.MakeSimulation("장비 역할"),
            "ReplayAfterUnknown" => Questions.ReplayAfterUnknown(Pending),
            "OpenDraft" => Questions.OpenDraft(),
            "OpenOtherLog" => Questions.OpenOtherLog(),
            "ResetAll" => Questions.ResetAll(),
            "ApplyToOthers" => Questions.ApplyToOthers("S6F11 W", "LOTID", "LOT007", 2, 1),
            "MakeScenario" => Questions.MakeScenario(1, 1, 0, string.Empty, 0),
            _ => Questions.Crash(new InvalidOperationException("시험")),
        };

        private static ReplayReceipt Pending => new ReplayReceipt
        {
            Id = new Guid("11111111-2222-3333-4444-555555555555"), Endpoint = "호스트 · 127.0.0.1:5000", Stream = 2, Function = 41, SystemBytes = 12,
            State = "OutcomeUnknown", CreatedUtc = new DateTime(2026, 12, 29, 3, 0, 0, DateTimeKind.Utc),
        };

        private static SmdMessage Message(string name) => SmdFile.Create().Add(name, 6, 11, true, "H<-E");

        /// <summary>
        /// 잃는 것이 있거나 설비가 두 번 움직일 수 있는 물음은 Enter를 눌러도 아무 일이 없어야 한다. Windows 메시지 상자일 때의 처음 단추와 같다.
        /// </summary>
        [Theory]
        [InlineData("SaveSmd", DialogAnswer.Accept, DialogAnswer.Cancel)]
        [InlineData("SaveScenarios", DialogAnswer.Accept, DialogAnswer.Cancel)]
        [InlineData("DeleteMessages", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("DeleteScenario", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("OverwriteScenario", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("SaveWithoutComments", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("MakeSimulation", DialogAnswer.Accept, DialogAnswer.Cancel)]
        [InlineData("ReplayAfterUnknown", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("OpenDraft", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("OpenOtherLog", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("ResetAll", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("ApplyToOthers", DialogAnswer.Accept, DialogAnswer.Cancel)]
        [InlineData("MakeScenario", DialogAnswer.Accept, DialogAnswer.Cancel)]
        [InlineData("Crash", DialogAnswer.Accept, DialogAnswer.Accept)]
        public void Enter_and_escape_answer(string name, DialogAnswer enter, DialogAnswer escape) => _wpf.Run(() =>
        {
            Assert.Equal(enter, Answer(Make(name), window => AccessKeyManager.ProcessKey(PresentationSource.FromVisual(window), "\x000D", false)));
            Assert.Equal(escape, Answer(Make(name), window => AccessKeyManager.ProcessKey(PresentationSource.FromVisual(window), "\x001B", false)));
            Assert.Equal(escape, Answer(Make(name), window => window.Close()));
        });

        /// <summary>결과를 모르는 전송을 다시 보내기 전에, 무엇을 확인해야 하는지와 어느 전송인지가 모두 보인다.</summary>
        [Fact]
        public void An_unknown_send_names_what_to_check_first()
        {
            var question = Questions.ReplayAfterUnknown(Pending);
            Assert.Equal("결과를 모르는 전송 있음", question.Title);
            foreach (var part in new[] { "S2F41", "호스트 · 127.0.0.1:5000", "OutcomeUnknown", "SB=0x0000000C", "2026-12-29 03:00:00.000", "11111111-2222-3333-4444-555555555555", "처리 여부 확인 필요", "두 번 실행" })
                Assert.Contains(part, question.Detail);
            Assert.Equal("확인함, 다시 전송", question.AcceptText);
        }

        [Fact]
        public void Deleting_tells_what_else_is_lost()
        {
            Assert.Null(Questions.DeleteScenario("A", null, false).Detail);
            var running = Questions.DeleteScenario("A", @"C:\work\a.scenario.yaml", true);
            Assert.Contains("진행 중인 실행 정지.", running.Detail);
            Assert.Contains("a.scenario.yaml", running.Detail);

            var many = Questions.DeleteMessages(Enumerable.Range(1, 7).Select(n => Message("M" + n)).ToList());
            Assert.Equal("메시지 7개 삭제", many.Title);
            Assert.Equal("M1, M2, M3, M4, M5 외 2개", many.Detail);
        }

        [Theory]
        [InlineData(10, false)]
        [InlineData(12, true)]
        public void Only_the_first_scenarios_are_named(int count, bool cut)
        {
            var question = Questions.SaveScenarios(Enumerable.Range(1, count).Select(n => "S" + n + ".").ToList());
            Assert.Equal("저장 안 한 시나리오 " + count + "개", question.Title);
            Assert.Contains("S10.", question.Detail);
            Assert.DoesNotContain("S11.", question.Detail);
            Assert.Equal(cut, question.Detail!.Contains("외 2개"));
        }

        /// <summary>창을 띄워 <paramref name="act"/>을 하고 답을 받는다. 창이 닫히지 않으면 닫고 시험을 멈춘다.</summary>
        private static DialogAnswer Answer(DialogQuestion question, Action<Window> act)
        {
            var old = Application.Current.Windows.Cast<Window>().ToList();
            Exception? error = null;
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var window = Application.Current.Windows.Cast<Window>().Except(old).Single();
                try
                {
                    act(window);
                    Assert.False(window.IsVisible, "누른 뒤에도 창이 남아 있다.");
                }
                catch (Exception ex)
                {
                    error = ex;
                    window.Close();
                }
            }));
            var answer = MessageDialog.Show(null, question);
            if (error != null) throw new InvalidOperationException(question.Title + ": " + error.Message, error);
            return answer;
        }
    }
}
