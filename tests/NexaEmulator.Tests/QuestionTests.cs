using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NexaEmulator.Desktop;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaFramework.Design.ViewModels;
using NexaFramework.Design.Wpf;
using NexaOps.Common.Wpf;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>답을 들어야 하는 물음: Enter와 Esc가 무엇을 답하는지, 무엇을 알리는지, 제품의 색을 따르는지.</summary>
    [Collection(WpfCollection.Name)]
    public class QuestionTests
    {
        private readonly WpfThread _wpf;

        public QuestionTests(WpfThread wpf) => _wpf = wpf;

        private static DialogQuestion Make(string name) => name switch
        {
            "SaveWorkflow" => Questions.SaveWorkflow("LOT 시작"),
            "SaveAndRun" => Questions.SaveAndRun(),
            "DeleteWorkflow" => Questions.DeleteWorkflow("LOT 시작", @"C:\work\lot.workflow", true, true),
            "SaveWithErrors" => Questions.SaveWithErrors(new[] { "A: 포트 겹침" }),
            "SaveWithoutComments" => Questions.SaveWithoutComments(),
            "SaveSettings" => Questions.SaveSettings(),
            "Restart" => RestartQuestion(),
            _ => Questions.Crash(new InvalidOperationException("시험")),
        };

        /// <summary>
        /// 묻는 창이 처음 뜬 때의 Enter와 Esc. 지우기와 오류가 남은 저장은 Enter를 눌러도 아무 일이 없어야 한다.
        /// Windows 메시지 상자일 때의 처음 단추와 같다.
        /// </summary>
        [Theory]
        [InlineData("SaveWorkflow", DialogAnswer.Accept, DialogAnswer.Cancel)]
        [InlineData("SaveAndRun", DialogAnswer.Accept, DialogAnswer.Cancel)]
        [InlineData("DeleteWorkflow", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("SaveWithErrors", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("Restart", DialogAnswer.Cancel, DialogAnswer.Cancel)]
        [InlineData("SaveWithoutComments", DialogAnswer.Accept, DialogAnswer.Cancel)]
        [InlineData("SaveSettings", DialogAnswer.Accept, DialogAnswer.Cancel)]
        [InlineData("Crash", DialogAnswer.Accept, DialogAnswer.Accept)]
        public void Enter_and_escape_answer(string name, DialogAnswer enter, DialogAnswer escape) => _wpf.Run(() =>
        {
            Assert.Equal(enter, Answer(null, Make(name), window => AccessKeyManager.ProcessKey(PresentationSource.FromVisual(window), "\x000D", false)));
            Assert.Equal(escape, Answer(null, Make(name), window => AccessKeyManager.ProcessKey(PresentationSource.FromVisual(window), "\x001B", false)));
            Assert.Equal(escape, Answer(null, Make(name), window => window.Close()));
        });

        private static PlcDevice Device() => new PlcDevice("A", IPAddress.Loopback, 0, TagCatalog.Load(TestSupport.Sample("EQ01_PLC_MAP.xml"), null, null));

        private static DialogQuestion RestartQuestion()
        {
            var device = Device();
            device.WriteItem("EQ_STATUS", "MODE", "1");
            return Questions.Restart(new[] { device })!;
        }

        /// <summary>다시 시작은 잃는 것이 있을 때만, 몇 개인지 보이고 묻는다.</summary>
        [Fact]
        public async Task Restarting_tells_how_many_links_and_values_are_lost()
        {
            await using var device = Device();
            var devices = new[] { device };
            await device.StartAsync();
            Assert.Null(Questions.Restart(Array.Empty<PlcDevice>()));
            Assert.Null(Questions.Restart(devices)); // 붙은 클라이언트도 값도 없다.

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, device.LocalEndPoint!.Port);
            await TestSupport.EventuallyAsync(() => device.ConnectedClientCount == 1, "클라이언트가 붙지 않았다");
            Assert.Equal("클라이언트 연결 1개 끊김.", Questions.Restart(devices)!.Detail);

            device.WriteItem("EQ_STATUS", "MODE", "1");
            device.WriteItem("LOT_START_REQ", "QTY", "25");
            var detail = Questions.Restart(devices)!.Detail!;
            Assert.StartsWith("클라이언트 연결 1개 끊김." + Environment.NewLine + "메모리 값 2개 사라짐.", detail);
            Assert.Contains("'상태 저장'", detail);
        }

        [Fact]
        public void Deleting_tells_what_else_is_lost()
        {
            var plain = Questions.DeleteWorkflow("A", @"C:\work\a.workflow", false, false);
            Assert.Equal("파일은 휴지통으로 이동(휴지통에서 복원 가능)." + Environment.NewLine + @"C:\work\a.workflow", plain.Detail);
            Assert.Equal("삭제", plain.AcceptText);

            var running = Questions.DeleteWorkflow("A", @"C:\work\a.workflow", true, true);
            Assert.Contains("진행 중인 실행 정지.", running.Detail);
            Assert.Contains("저장 안 한 변경도 함께 삭제.", running.Detail);
        }

        [Theory]
        [InlineData(6, false)]
        [InlineData(7, true)]
        public void Only_the_first_errors_are_listed(int count, bool cut)
        {
            var question = Questions.SaveWithErrors(Enumerable.Range(1, count).Select(n => "오류" + n).ToList());
            Assert.Equal("설정 오류 " + count + "개", question.Title);
            Assert.Contains("• 오류6", question.Detail);
            Assert.DoesNotContain("오류7", question.Detail);
            Assert.Equal(cut, question.Detail!.Contains("…"));
        }

        /// <summary>긴 예외도 단추가 화면 안에 있고, 묻는 창은 아래 창의 밝게와 어둡게를 따른다.</summary>
        [Fact]
        public void A_long_error_keeps_its_button_on_the_screen_and_follows_the_theme() => _wpf.Run(() =>
        {
            var before = ThemeManager.IsDark;
            var owner = new CloseWindow("장치 1대") { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = -5000, ShowActivated = false };
            owner.Show();
            try
            {
                foreach (var dark in new[] { true, false })
                {
                    ThemeManager.Apply(dark, false);
                    WpfThread.Settle();
                    var error = new InvalidOperationException(string.Join("\n", Enumerable.Range(1, 200).Select(n => "   at NexaEmulator.Desktop.MainWindow.줄" + n)));
                    Answer(owner, Questions.Crash(error), window =>
                    {
                        Assert.Equal(dark, (bool)window.FindResource(ThemeKeys.IsDark));
                        Assert.True(window.ActualHeight <= SystemParameters.WorkArea.Height, "창 높이 " + window.ActualHeight);
                        var button = Below<Button>(window).Single(b => b.IsVisible && Equals(b.Content, "닫기"));
                        var bottom = button.TranslatePoint(new Point(0, button.ActualHeight), (UIElement)window.Content).Y;
                        Assert.InRange(bottom, 1, ((FrameworkElement)window.Content).ActualHeight);
                        window.Close();
                    });
                }
            }
            finally
            {
                owner.Close();
                ThemeManager.Apply(before, false);
            }
        });

        /// <summary>창을 띄워 <paramref name="act"/>을 하고 답을 받는다. 창이 닫히지 않으면 닫고 시험을 멈춘다.</summary>
        private static DialogAnswer Answer(Window? owner, DialogQuestion question, Action<Window> act)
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
            var answer = MessageDialog.Show(owner, question);
            if (error != null) throw new InvalidOperationException(question.Title + ": " + error.Message, error);
            return answer;
        }

        private static IEnumerable<T> Below<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var deeper in Below<T>(child)) yield return deeper;
            }
        }
    }
}
