using System.ComponentModel;
using NexaFramework.Design;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>지금 프로필을 편집 창에서 고치고, 저장했으면 다시 연다.</summary>
internal sealed partial class MainWindow
{
    /// <summary>편집 창을 띄우고 닫힐 때까지 기다린다. 시험에서는 바꿔 쓴다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action<ProfileEditor> RunEditor { get; set; }

    internal void EditProfile()
    {
        if (_plan is null) return;
        Profile profile = _plan.Profile;
        // 저장하면 연결 설정이 바뀔 수 있다. 시험이나 연결이 쓰는 동안에는 고치지 않는다.
        if (_run is not null || LeftOn is not null || profile.Modes.SelectMany(mode => _desk.ItemsOf(profile, mode)).Any(item => item.Status.IsOpen))
        {
            ShowNotice(_run is not null ? "시험이 끝난 뒤에 고칠 수 있습니다." : LeftOn is not null ? "설비에 켜 둔 신호를 끈 뒤에 고칠 수 있습니다." : "연결을 모두 끊은 뒤에 고칠 수 있습니다.", VisualTone.Warning);
            return;
        }

        Stop();
        string data = Path.GetDirectoryName(Path.GetFullPath(_linkFile))!;
        using var editor = new ProfileEditor(profile, _memory.Opened.GetValueOrDefault(profile.Id), Path.Combine(data, "drafts"), _profileFolder, id => _profiles.Any(item => item.Id == id), _theme.Mode);
        RunEditor(editor);
        if (editor.SavedPath is string path && OpenProfile(path) && !editor.LeftDraft) return;
        if (editor.LeftDraft)
            ShowNotice(editor.IsNew ? "새 프로필을 초안으로 남겼습니다. 프로필 편집에서 새로 만들기를 누르면 이어서 고칩니다." : "저장하지 않은 내용을 초안으로 남겼습니다. 프로필 편집을 누르면 이어서 고칩니다.", VisualTone.Info);
    }
}
