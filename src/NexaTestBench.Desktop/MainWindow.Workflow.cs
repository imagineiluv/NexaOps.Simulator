using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    public partial class MainWindow
    {
        // Optional extension seam: native artifact importer can assign an offline draft callback.
        partial void ConfigureWorkflowEditor(WorkflowEditorWindow editor);

        private void OpenWorkflowEditor(object sender,RoutedEventArgs e)
        {
            if(!Model.CanEditProfile||Model.Profile is not { } source)return;
            StopPreview();
            try
            {
                var workspace=new WorkflowDraftWorkspace(source.Path,source.Profile.Written,Model.ProfileFolder,source.Profile);
                var editor=new WorkflowEditorWindow(workspace,Model.Scenario?.Id,Model.Mode?.Id){Owner=this};
                editor.MatchTheme(this);
                ConfigureWorkflowEditor(editor);
                if(editor.ShowDialog()==true&&editor.SavedPath is { } path)Model.Open(path);
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){Model.ShowNotice("워크플로우 편집기 열기 실패: "+FileTrouble.Of(error,"다시 열기",reading:true));}
        }

        private void OpenUnifiedEvidence(object sender,RoutedEventArgs e)
        {
            if(!Model.CanChangeSelection)return;
            if(Model.Record is not { } record){Model.ShowNotice("실행 기록을 표시한 후 PLC / SECS 근거를 열어 주세요.");return;}
            StopPreview();
            var window=new UnifiedEvidenceWindow(record,Model.CurrentRecordWirePath){Owner=this};
            window.ShowDialog();
        }}
}
