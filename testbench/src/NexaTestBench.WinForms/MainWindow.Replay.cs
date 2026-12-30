using System.ComponentModel;
using NexaFramework.Design;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>통신 로그로 재생 시나리오를 만들고, 만든 프로필을 연다.</summary>
internal sealed partial class MainWindow
{
    private string? _statePath;

    /// <summary>로그를 재생하는 창을 띄우고 닫힐 때까지 기다린다. 시험에서는 바꿔 쓴다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action<ReplayWindow> RunReplay { get; set; }

    /// <summary>지금 프로그램과 시험 방식으로 재생할 시나리오를 만들어 연다. 실제 설비에 보내는 시험 방식에서는 만들지 않는다.</summary>
    internal void ReplayLogs()
    {
        if (_plan is null || !_open.Enabled) return;
        Stop();
        if (_plan.Mode.Caution is not null)
        {
            string others = string.Join(", ", _plan.Profile.Modes.Where(mode => mode.Caution is null).Select(mode => mode.Name));
            ShowNotice($"{Korean.Josa(_plan.Mode.Name, "은", "는")} 실제 설비에 보내는 시험 방식이라 로그 재생 불가.{(others.Length > 0 ? $"\n시험 방식을 바꾼 뒤 다시 로그 재생. 쓸 수 있는 시험 방식: {others}." : string.Empty)}", VisualTone.Warning);
            return;
        }

        using var replay = new ReplayWindow(_plan.Profile, _plan.Mode, _theme.Mode);
        RunReplay(replay);
        if (replay.SavedPath is not string path || !OpenProfile(path)) return;
        // 연결 설정이 달라졌으면 여는 동안 적은 말이 있다. 지우지 않고 뒤에 붙인다.
        string changed = _notice.Visible ? $"\n{_notice.Text}" : string.Empty;
        ShowTab(ScenarioTab);
        Scenario made = _plan.Profile.Scenarios.First(scenario => scenario.Id == replay.ScenarioId);
        ShowScenario(made);
        bool partial = replay.Draft?.IsPartial == true;
        ShowNotice($"{made.Id} {made.Name} 시나리오를 더한 새 프로필 열림. 원래 프로필 파일은 그대로임.\n"
            + (replay.StatePath is string state
                ? $"시험 순서: 연결 화면에서 모두 연결, 아래 상태 파일로 시험 대상 시작, 시험 시작.\n한 번 시험하면 상태 파일이 바뀌므로 다시 시험할 때는 로그 재생으로 새로 만듦.\n상태 파일: {state}"
                : "시험 순서: 연결 화면에서 모두 연결, 시험 대상을 로그가 시작할 때와 같게 맞추고 시작, 시험 시작.")
            + changed, partial ? VisualTone.Warning : VisualTone.Info);
        _statePath = replay.StatePath;
        _copyState.Visible = _statePath is not null;
        PlaceShowProblems();
    }

    /// <summary>시험 대상을 시작하는 명령에 붙여 넣을 수 있게 상태 파일의 경로를 복사한다.</summary>
    private void CopyStatePath()
    {
        if (_statePath is null) return;
        try
        {
            Copy(_statePath);
            _copyState.Text = "복사됨";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // 다른 프로그램이 클립보드를 쓰고 있으면 복사할 수 없다.
            _copyState.Text = "다시 복사";
        }
    }
}
