using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using NexaEmulator.Logs;
using NexaEmulator.Tags;
using NexaEmulator.Workflows;
using NexaOps.Common;

namespace NexaEmulator.Desktop
{
    /// <summary>메인 창: 로그로 워크플로우 만들기.</summary>
    public partial class MainWindow
    {
        private void OnFromLog(object sender, RoutedEventArgs e)
        {
            var runtime = _device;
            var engine = runtime?.Engine;
            if (runtime is null || engine is null || !(EditingCatalog is TagCatalog catalog))
            {
                Notify(NoticeLevel.Warning, "실행 중인 장치가 없어 워크플로우 만들기 불가. 장치 시작 확인.");
                return;
            }

            if (!SettleEditing()) return;
            var problems = new List<string>();
            var formats = PlcLogFormat.LoadAll(PlcLogFormat.DefaultFolders(), problems);
            if (problems.Count > 0) Notify(NoticeLevel.Warning, "읽지 못한 로그 형식 파일 " + problems.Count + "개", string.Join(Environment.NewLine, problems));

            var models = engine.Workflows.Select(w => w.Model).ToList();
            var (id, name, path) = WorkflowFromLog.NextName(engine.Folder, models.Where(m => m != null).Select(m => m!.Id));
            var window = new FromLogWindow(runtime.Name, catalog, models, id, name, formats, _layout) { Owner = this };
            if (window.ShowDialog() != true || !(window.Made is WorkflowFromLog made)) return;
            try
            {
                Directory.CreateDirectory(engine.Folder);
                made.Model.Group = WorkflowGroupFilter.NewGroup;
                made.Model.Save(path);
                engine.Reload();
                WorkflowSearchBox.Clear(); // 새 카드가 걸러져 안 보이지 않게 한다.
                ShowEditor(WorkflowModel.Load(path), path);
                ShowWorkflows();
                Tabs.SelectedIndex = 0;
                Notify(NoticeLevel.Success, "'" + name + "' 만듦. 순서와 값을 확인한 뒤 실행.", path);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                Notify(NoticeLevel.Error, "로그로 워크플로우 만들기 실패", ErrorText.Of(ex));
            }
        }
    }
}
