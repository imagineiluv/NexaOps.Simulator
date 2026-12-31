using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal static class BoundedFlowSave
    {
        internal static string CurrentSource(string sourcePath) =>
            ProfileFile.Open(sourcePath).Profile?.Written ?? string.Empty;

        internal static string? Save(ScenarioFlowDraftResult accepted, string sourcePath, string destination, string bundledFolder)
        {
            if (!accepted.IsSuccess || !accepted.RequiresReview || accepted.DraftJson is not string draft)
                return "검증하고 확인한 분기 / 반복 초안이 필요합니다.";
            string current = CurrentSource(sourcePath);
            if (current.Length == 0 || !StringComparer.Ordinal.Equals(
                Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(current))).ToLowerInvariant(), accepted.SourceRevision))
                return "원본이 변경되었거나 읽을 수 없습니다. 다시 미리보기 하세요.";
            if (ProfileFile.Read(draft).Profile is not { FlowLocalOnly:true } generated ||
                generated.FlowSourceRevision != accepted.SourceRevision)
                return "만든 프로필의 형식이 잘못되었거나 원본과 맞지 않습니다.";
            // Never replace an existing file (including the original). Workspace checks path and
            // atomically creates a new file, checking again before commit.
            return new WorkflowDraftWorkspace(null, draft, bundledFolder).Save(destination, replaceExisting:false);
        }
    }

    public partial class MainWindow
    {
        private void OpenBoundedFlow(object sender, RoutedEventArgs e)
        {
            if (!Model.CanEditProfile || Model.Profile is not { } source ||
                Model.Mode is not { } mode || Model.Scenario is not { } scenario) return;
            if(source.Profile.NativeMapBindings is not null)
            {Model.ShowProfileDiagnostic("MAP 단일 참조 프로필의 분기 / 반복 자동 확장은 아직 지원하지 않습니다. 원본 MAP 참조를 유지한 워크플로우 편집을 사용하세요.");return;}
            StopPreview();
            string Current() => Model.Profile == source && Model.Mode == mode && Model.Scenario == scenario
                ? BoundedFlowSave.CurrentSource(source.Path) : string.Empty;
            try
            {
                var dialog = new BoundedFlowDraftWindow(source.Profile.Written, mode.Id, scenario.Id, Current) { Owner = this };
                if (dialog.ShowDialog() != true || dialog.AcceptedPreview is not { } accepted) return;
                if (!StringComparer.Ordinal.Equals(Current(), source.Profile.Written))
                { Model.ShowNotice("원본이 변경되었습니다. 다시 미리보기 하세요."); return; }
                var save = new SaveFileDialog { Filter = "TestBench JSON (*.json)|*.json", DefaultExt = ".json",
                    AddExtension = true, OverwritePrompt = false, FileName = "flow-" + source.Profile.Id + ".json" };
                if (save.ShowDialog(this) != true) return;
                if (BoundedFlowSave.Save(accepted, source.Path, save.FileName, Model.ProfileFolder) is string error)
                { Model.ShowNotice(error); return; }
                if (Model.Open(save.FileName))
                    Model.ShowNotice("검증한 분기 / 반복 초안을 따로 저장했습니다. 단계와 연결을 확인한 뒤 새 시험을 시작하세요.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { Model.ShowNotice("분기 / 반복 초안 저장 실패: " + FileTrouble.Of(error, "다시 저장", elsewhere: true)); }
        }
    }
}
