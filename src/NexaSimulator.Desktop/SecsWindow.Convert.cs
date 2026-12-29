using System.Collections.Generic;
using System.Linq;
using System.Windows;
using NexaOps.Common;
using NexaSimulator.Secs;
using NexaSimulator.Scenarios;
using NexaGEM.Abstractions;

namespace NexaSimulator.Desktop
{
    /// <summary>SECS 창: 메시지 변환 창을 띄우고, 고른 메시지를 SMD에 넣는다.</summary>
    public partial class SecsWindow
    {
        private ConvertWindow? _convert;

        /// <summary>물음 상자를 띄울 창. 변환 창이 떠 있으면 그 위에 띄운다.</summary>
        private Window DialogOwner => _convert is not null && _convert.IsVisible ? (Window)_convert : this;

        private void OnConvert(object sender, RoutedEventArgs e)
        {
            CommitFocusedEdit();
            CreateConvert(fromViewer: false).ShowDialog();
        }

        private void OnMakeSmd(object sender, RoutedEventArgs e) => CreateConvert(fromViewer: true).ShowDialog();

        /// <summary>변환 창을 만든다. <paramref name="fromViewer"/>면 로그 뷰어가 읽은 메시지를 채운다. 띄우는 것은 부르는 쪽이 한다.</summary>
        public ConvertWindow CreateConvert(bool fromViewer)
        {
            var window = new ConvertWindow(_formats, _smd, ViewerWriter()) { Accept = TakeConverted, AcceptSimulation = TakeSimulation };
            window.SimulationRole.SelectedIndex = SelectedRole() == EquipmentRole.Host ? 1 : 0;
            if (IsVisible) window.Owner = this;
            if (fromViewer && _viewerTitle is not null) window.Input.LoadEntries(_viewerEntries, _viewerTitle, _viewerText, FormatBox.SelectedItem as LogFormat);
            window.Closed += (s, e) => _convert = null;
            return _convert = window;
        }

        private bool TakeSimulation(LogSimulation plan)
        {
            if (IsStarted)
            {
                _convert!.SimulationHint.Text = "연결을 끊은 뒤 다시 시도하세요. 현재 SMD와 역할은 유지됩니다.";
                return false;
            }

            var host = plan.Role == EquipmentRole.Host;
            var preview = (host ? "호스트" : "장비") + " 역할 · 새 SMD " + plan.File.Messages.Count + "개 정의 · 수동 시나리오 " +
                plan.Scenarios.Count + "개\n송신 " + plan.SendCount + "건 · 수신 대기 " + plan.ReceiveCount +
                "건 · 기록된 답변 " + plan.AnswerCount + "건\n" +
                (plan.UnansweredCount == 0 ? string.Empty : "응답 기록이 없는 요청 " + plan.UnansweredCount + "건 포함\n") +
                (plan.GuessedCount == 0 ? string.Empty : "방향 없는 메시지 " + plan.GuessedCount + "건은 보낸 쪽 추정\n") +
                "제외한 로그 " + plan.Excluded.Count + "건";
            if (plan.Excluded.Count > 0) preview += "\n" + string.Join("\n", plan.Excluded.Take(5));
            preview += "\n\n현재 SMD를 교체하고 세션별로 요청을 순서대로 구성합니다.\n자동 저장, 연결, 실행은 하지 않습니다. 계속할까요?";
            if (!AskYesNo(preview, "전체 로그로 시뮬레이터 만들기") || !ConfirmDiscardSmd()) return false;

            RoleBox.SelectedIndex = host ? 1 : 0;
            ShowSmd(plan.File, null, dirty: true);
            foreach (var scenario in plan.Scenarios) ScenarioPane.AddNew(scenario.Steps, scenario.Name!);
            Tabs.SelectedItem = ScenarioTab;
            Notify(NoticeLevel.Success, "로그 재현 준비 완료 · SMD와 시나리오를 각각 저장하세요.", preview.Split('\n')[1]);
            return true;
        }

        private bool TakeConverted(IReadOnlyList<SmdMessage> messages, bool asNewFile)
        {
            if (asNewFile)
            {
                if (!ConfirmDiscardSmd()) return false;
                var file = SmdFile.Create();
                foreach (var message in messages) file.AddCopy(message, file.UniqueName(message.Name));
                ShowSmd(file, null, dirty: true);
                Notify(NoticeLevel.Success, "메시지 " + messages.Count + "개로 새 SMD 생성됨. 이름과 값 확인 후 저장 필요.");
            }
            else
            {
                var added = messages.Select(m => _smd.AddCopy(m, _smd.UniqueName(m.Name))).ToList();
                AfterMessageAdded(added[0], "메시지 " + added.Count + "개 추가됨. 이름과 값 확인 후 저장 필요.");
                // 무엇이 들어갔는지 보이게 모두 고른다. 편집 칸은 첫 메시지를 보인다.
                foreach (var message in added.Skip(1).Where(m => MessageGrid.Items.Contains(m))) MessageGrid.SelectedItems.Add(message);
            }

            Tabs.SelectedItem = SimulatorTab;
            return true;
        }
    }
}
