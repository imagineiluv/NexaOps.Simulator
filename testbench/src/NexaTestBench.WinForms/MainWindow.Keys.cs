using System.Runtime.InteropServices;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>단축키와 도움말.</summary>
internal sealed partial class MainWindow
{
    private static readonly IReadOnlyList<PropertyListItem> HelpItems =
    [
        new("1. 연결", "연결 화면에서 주소를 확인하고 모두 연결을 누릅니다.") { Detail = "주소는 이 PC에만 저장됩니다. 실패하면 사유와 확인할 것이 상태와 기록에 나옵니다." },
        new("2. 미리 보기", "시나리오를 골라 단계와 판정 기준을 봅니다.") { Detail = "재생은 화면만 넘기고 아무와도 통신하지 않습니다." },
        new("3. 시험", "시험 시작을 누르고, 오른쪽에 나오는 할 일과 질문에 답합니다.") { Detail = "이어서 시험은 OK가 아닌 시나리오를 차례로, 반복 시험은 한 시나리오를 여러 번 시험합니다." },
        new("4. 결과", "결과 화면에서 기록을 보고 보고서나 CSV로 저장합니다.") { Detail = "결과는 시험이 끝날 때마다 자동으로 저장됩니다." },
        new("F5", "시험 시작 (시나리오 화면에서)"),
        new("Shift+F5", "시험 중지"),
        new("1, 2, 3", "시험 중의 질문에 맞음, 다름, 확인 못 함으로 답하기"),
        new("Ctrl+1, 2, 3", "연결, 시나리오, 결과 화면"),
        new("Ctrl+O", "프로필 열기") { Detail = "프로필이나 시험 기록 파일을 창에 끌어다 놓아도 열립니다." },
        new("프로필 편집", "참여자, 연결, 신호, 메시지, 시나리오를 고칩니다.") { Detail = "저장하지 않고 닫으면 초안으로 남아 다음에 이어서 고칩니다." },
        new("로그 재생 (Ctrl+R)", "통신 로그로 시나리오를 만들어 같은 상황을 다시 시험") { Detail = "로그 옆에 상태 사본이 있으면 그 시점부터 시작. 실제 설비에 보내는 시험 방식에서는 쓸 수 없음." },
        new("Ctrl+S, Z, Y", "프로필 편집 창에서 저장, 되돌리기, 다시 하기"),
        new("← → Space", "단계 옮기기, 재생과 멈춤"),
        new("Delete", "결과 화면의 목록에서 고른 기록 삭제"),
    ];

    private readonly ToolTip _tips = new();

    private void ShowHelp()
    {
        using var card = new QuestionCard("NexaTestBench 사용 방법", $"버전 {TesterVersion.Current}", HelpItems, [], accept: null);
        Ask(card);
    }

    private void WireTips()
    {
        _tips.SetToolTip(_open, "프로필 파일을 엽니다. 창에 끌어다 놓아도 됩니다. (Ctrl+O)");
        _tips.SetToolTip(_edit, "지금 프로필을 고치거나 새 프로필을 만듭니다.");
        _tips.SetToolTip(_replay, "통신 로그를 시나리오로 바꿔 같은 상황을 다시 시험. 상태 사본이 있으면 시작할 시점 고르기. (Ctrl+R)");
        _tips.SetToolTip(_start, "지금 시나리오를 시험합니다. (F5)");
        _tips.SetToolTip(_stopRun, "시험을 중지합니다. (Shift+F5)");
        _tips.SetToolTip(_runSeries, "OK가 아닌 시나리오를 차례로 시험합니다. OK가 아니면 멈춥니다.");
        _tips.SetToolTip(_repeat, "지금 시나리오를 정한 횟수만큼 시험합니다. 시작할 때 횟수를 고릅니다.");
        _tips.SetToolTip(_compareLogs, "정상이던 때의 통신 로그와 시험한 로그를 한 건씩 비교합니다.");
        _tips.SetToolTip(_play, "화면에서 단계만 넘깁니다. 통신하지 않습니다. (Space)");
        _tips.SetToolTip(_previous, "앞 단계 (←)");
        _tips.SetToolTip(_next, "다음 단계 (→)");
    }

    // 키를 누르고 있으면 켜지는 비트.
    private const nint RepeatedKey = 1 << 30;

    /// <summary>질문에 답하는 키의 순서. 답하는 키가 아니면 null.</summary>
    private static int? AnswerOf(Keys key) => key switch
    {
        Keys.D1 or Keys.NumPad1 => 0,
        Keys.D2 or Keys.NumPad2 => 1,
        Keys.D3 or Keys.NumPad3 => 2,
        _ => null,
    };

    /// <summary>창을 볼 때까지 작업 표시줄의 단추를 깜빡인다.</summary>
    private void FlashTaskbar()
    {
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = Handle, Flags = FlashAll | FlashUntilSeen, Count = uint.MaxValue };
        _ = FlashWindowEx(ref info);
    }

    private const uint FlashAll = 3, FlashUntilSeen = 12;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags, Count, Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    /// <summary>어느 화면에서나 쓰는 단축키. 썼으면 true.</summary>
    private bool UseShortcut(Keys key)
    {
        switch (key)
        {
            case Keys.F1: ShowHelp(); return true;
            case Keys.Control | Keys.O:
                if (_open.Enabled) ChooseProfile();
                return true;
            case Keys.Control | Keys.R: ReplayLogs(); return true;
            case Keys.Control | Keys.D1 or Keys.Control | Keys.NumPad1: ShowTab(LinkTab); return true;
            case Keys.Control | Keys.D2 or Keys.Control | Keys.NumPad2: ShowTab(ScenarioTab); return true;
            case Keys.Control | Keys.D3 or Keys.Control | Keys.NumPad3: ShowTab(ResultTab); return true;
            // 무엇을 시험하는지 보이는 화면에서만 시작한다.
            case Keys.F5:
                if (_tabs.SelectedTabId == ScenarioTab) _ = StartRunAsync();
                return true;
            case Keys.Shift | Keys.F5: _run?.Stop(); return true;
            default: return false;
        }
    }
}
