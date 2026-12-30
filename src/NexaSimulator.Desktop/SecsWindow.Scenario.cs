using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using NexaFramework.Design.ViewModels;
using NexaGEM.Abstractions;
using NexaOps.Common;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Scenarios;
using NexaSimulator.Secs;

namespace NexaSimulator.Desktop
{
    /// <summary>시나리오 탭이 창에 부탁하는 일.</summary>
    internal interface IScenarioHost
    {
        Window DialogOwner { get; }

        void Notify(NoticeLevel level, string title, string? detail = null);

        DialogAnswer Ask(DialogQuestion question);
    }

    // 시나리오: 화면의 연결로 단계를 돌리고, 주고받은 메시지로 시나리오를 만든다.
    public partial class SecsWindow : IScenarioHost
    {
        private WindowLink _stepLink = null!;
        private ScenarioEngine _engine = null!;

        /// <summary>시나리오를 돌리는 것. 화면 스레드에서만 쓴다.</summary>
        public ScenarioEngine Scenarios => _engine;

        Window IScenarioHost.DialogOwner => DialogOwner;

        /// <summary>시나리오 폴더의 기본값.</summary>
        public static string DefaultScenarioFolder => Path.Combine(SimulatorProduct.DataFolder, "scenarios");

        void IScenarioHost.Notify(NoticeLevel level, string title, string? detail) => Notify(level, title, detail);

        DialogAnswer IScenarioHost.Ask(DialogQuestion question) => Ask(question);

        private void InitScenarios(string? folder)
        {
            _stepLink = new WindowLink(this);
            _engine = new ScenarioEngine(_stepLink);
            ScenarioPane.Init(this, _engine, _stepLink, folder ?? DefaultScenarioFolder, _layout, executionAllowed: !IsEditOnly);
            _engine.Started += _ => ShowScenarioState();
            _engine.Ended += _ => ShowScenarioState();
            _engine.AutomaticChanged += ShowScenarioState;
            ShowScenarioState();
        }

        /// <summary>상태 줄의 시나리오 칸. 도는 것이 있으면 그 수, 없으면 저절로 시작할지를 보인다.</summary>
        private void ShowScenarioState()
        {
            var running = _engine.Running.Count;
            var held = _engine.Held.Count(s => s.IsAutomatic);
            var waiting = _engine.AutomaticCount;
            ScenarioStateText.Text = running > 0 ? "실행 중 시나리오 " + Text(running) + "개"
                : held > 0 ? "자동 시작 꺼진 시나리오 " + Text(held) + "개"
                : waiting > 0 ? "자동 시작 시나리오 " + Text(waiting) + "개" : string.Empty;
            var sending = _engine.SelfSending();
            ScenarioStateText.ToolTip = sending.Count == 0 ? null : "저절로 보낼 메시지\n" + string.Join("\n", sending);
            ScenarioStateText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, running > 0 ? "Nx.Accent" : held > 0 ? "Nx.Warning" : "Nx.TextMuted");
            StopScenariosButton.IsEnabled = !IsEditOnly && (running > 0 || waiting > 0);
            ResumeScenariosButton.Visibility = !IsEditOnly && running == 0 && held > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnStopScenarios(object sender, RoutedEventArgs e) => StopScenarios();

        /// <summary>도는 시나리오를 모두 중지하고, 저절로 시작하지도 않게 한다.</summary>
        public void StopScenarios()
        {
            var running = _engine.Running.Count;
            if (running == 0 && _engine.AutomaticCount == 0) return;
            _engine.HoldAll("사람이 중지");
            Notify(NoticeLevel.Info, "STOP: 시나리오 " + Text(running) + "개 중지, 자동 시작 꺼짐");
        }

        private void OnResumeScenarios(object sender, RoutedEventArgs e) { if (!IsEditOnly) _engine.Release(_engine.Held.ToArray()); }

        /// <summary>받은 메시지를 시나리오에 알린다. 답을 고르기 전에 불러야 한다.</summary>
        private void TellScenarios(LogEntry entry)
        {
            if (entry.Direction == LogDirection.Received) _engine.OnReceived(_stepLink.Received.Add(entry));
        }

        /// <summary>시나리오가 보내도 된다고 사람이 허용한 상대(연결과 주소). 연결을 중지하면 다시 묻는다.</summary>
        private (SecsSession Session, string Address)? _scenarioPeer;

        /// <summary>시나리오가 보내도 되는지 묻는 중이면 그 답. 여러 시나리오가 같이 보내도 한 번만 묻는다.</summary>
        private TaskCompletionSource<bool>? _scenarioAsking;

        /// <summary>시나리오가 이 PC 밖의 상대에게 보내도 되는지. 취소하면 시나리오를 모두 중지한다.</summary>
        private async Task<bool> ConfirmScenarioAsync(SecsSession session, string first)
        {
            if (_scenarioAsking is { } asking && !await asking.Task) return false;
            if (!ReferenceEquals(_session, session) || !_connected) return false;
            var peer = FindPeer(session.Settings);
            if (peer.IsThisPc || _scenarioPeer is { } allowed && ReferenceEquals(allowed.Session, session) && allowed.Address == peer.Address) return true;

            var version = _connectionVersion;
            var done = _scenarioAsking = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var accepted = false;
            try
            {
                accepted = Ask(Questions.ScenarioOutside(peer, session.Settings, first)) == DialogAnswer.Accept;
                if (!accepted)
                {
                    _engine.StopAll("이 PC 밖으로 보내기 취소");
                    return false;
                }

                // 묻는 사이에 연결이 바뀌었으면 다른 상대일 수 있다.
                accepted = ReferenceEquals(_session, session) && _connected && version == _connectionVersion;
                if (accepted) _scenarioPeer = (session, peer.Address);
                return accepted;
            }
            finally
            {
                _scenarioAsking = null;
                done.SetResult(accepted);
            }
        }

        private void OnLiveToScenario(object sender, RoutedEventArgs e) => MakeScenarioFromLive();

        /// <summary>
        /// 주고받은 목록에서 고른 메시지로 시나리오를 만들고 시나리오 탭에 보인다. SMD에 없는 메시지는 SMD에도 넣는다. 만들었으면 참.
        /// </summary>
        public bool MakeScenarioFromLive()
        {
            var chosen = new HashSet<object>(LiveGrid.SelectedItems.Cast<object>());
            var rows = _live.Where(r => !r.IsEvent && chosen.Contains(r)).ToList();
            if (rows.Count == 0) return false;
            return ((ISendLogHost)this).MakeScenario(rows.Select(r => r.Entry).ToList(), LiveEntries());
        }

        bool ISendLogHost.MakeScenario(IReadOnlyList<LogEntry> requests, IReadOnlyList<LogEntry> all, bool verify)
        {
            var role = _session?.Settings.Role ?? SelectedRole();
            var added = new List<string>();
            var steps = ScenarioFromMessages.Build(
                requests, all,
                role,
                _smd,
                entry =>
                {
                    var made = SmdFromLog.Build(new[] { entry }, role, _smd).File.Messages.FirstOrDefault();
                    if (made is null) return null;
                    // S6F12 같은 이름은 단계에서 정의가 아니라 번호로 읽힌다. 뜻이 있는 이름을 붙인다.
                    var name = !SecsStep.TrySxFy(made.Name, out var stream, out var function) ? made.Name
                        : SecsKinds.Find(stream, function)?.Key ?? made.Name + "_Log";
                    var message = _smd.AddCopy(made, _smd.UniqueName(name));
                    added.Add(message.Name);
                    return message;
                }, verify);
            if (steps.Count == 0)
            {
                Notify(NoticeLevel.Warning, "시나리오로 만들 메시지 없음.", "홀수 Function 메시지(요청, 보고) 선택 필요. 답은 요청에 맞춰 저절로 포함.");
                return false;
            }

            if (added.Count > 0)
            {
                Changed();
                RefreshMessages(_message);
            }

            ScenarioPane.AddNew(steps);
            Tabs.SelectedItem = ScenarioTab;
            Notify(NoticeLevel.Success, "시나리오 추가: 단계 " + Text(steps.Count) + "개." + (added.Count == 0 ? string.Empty : " SMD에 메시지 " + Text(added.Count) + "개 추가."),
                added.Count == 0 ? null : string.Join(", ", added));
            return true;
        }

        /// <summary>화면의 연결. 연결을 멈췄다 다시 시작해도 시나리오에는 같은 연결로 보인다.</summary>
        private sealed class WindowLink : IStepLink, IStepWireEvidence
        {
            private readonly SecsWindow _window;

            public WindowLink(SecsWindow window) => _window = window;

            public bool HasSentReply(LogEntry request, byte function, Item? expectedBody) => _window._session?.HasSentReply(request, function, expectedBody) == true;
            public string Name => string.Empty;

            public bool IsConnected => _window.IsConnected;

            public bool IsReady => IsConnected;

            public string StateText => _window._stateText.Length > 0 ? _window._stateText : _window.StateText.Text;

            public EquipmentRole Role => _window._session?.Settings.Role ?? _window.SelectedRole();

            public SmdFile Smd => _window._smd;

            public ReceivedMessages Received { get; } = new ReceivedMessages();

            public async Task<SecsMessage?> SendAsync(byte stream, byte function, bool wait, Item? body, string? name = null)
            {
                var session = _window._session;
                if (session is null || !_window._connected) throw new InvalidOperationException("연결 안 됨.");
                if (!await _window.ConfirmScenarioAsync(session, name ?? "S" + stream + "F" + function)) throw new InvalidOperationException("이 PC 밖의 상대라 보내지 않음.");
                return await session.SendAsync(stream, function, wait, body, name);
            }
        }
    }
}
