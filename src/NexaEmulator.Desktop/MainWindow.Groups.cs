using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using NexaEmulator.Desktop.ViewModels;
using NexaEmulator.Workflows;
using NexaOps.Common;
using NexaOps.Common.Wpf;

namespace NexaEmulator.Desktop
{
    /// <summary>메인 창: 워크플로우 그룹.</summary>
    public partial class MainWindow
    {
        /// <summary>카드를 끌어 그룹을 옮기는 부품.</summary>
        internal GroupDrag? WorkflowDrag { get; private set; }

        private void InitGroups()
        {
            WorkflowGroupFilter.Changed += (s, e) => RefreshWorkflowList();
            WorkflowDrag = new GroupDrag(WorkflowList, WorkflowGroupFilter, row => ((WorkflowRow)row).Group, row => ((WorkflowRow)row).Entry.Model != null, AllGroups,
                (rows, group) => SetGroup(rows.Cast<WorkflowRow>().Select(r => r.Entry.FilePath).ToList(), group),
                rows => AskGroup(rows.Cast<WorkflowRow>().ToList()));
            WorkflowGroupPicker.Groups = AllGroups;
            WorkflowGroupPicker.Changed += (s, e) =>
            {
                if (_editing is null || _loading) return;
                _editing.Group = WorkflowGroupPicker.Group;
                MarkDirty();
            };
        }

        private IEnumerable<string?> AllGroups() => _workflowRows.Select(r => r.Group).Concat(new[] { _editing?.Group });

        /// <summary>그룹 목록과 숨은 오류 수를 지금 카드에 맞춘다. 카드를 다 채운 뒤에 부른다.</summary>
        private void ShowGroups() => WorkflowGroupFilter.Show(_workflowRows.Select(r => (r.Group, r.IsProblemError)));

        /// <summary>편집기에서 그룹을 바꿔 저장하면 목록도 새 그룹을 따라간다(저장한 카드가 갑자기 사라지지 않게).</summary>
        private void FollowGroup(WorkflowModel saved)
        {
            if (WorkflowGroupFilter.Accepts(saved.Group) || GroupChoice.SameName(EditingEntry?.Model?.Group, saved.Group)) return;
            WorkflowGroupFilter.Choose(GroupChoice.Of(saved.Group));
        }

        /// <summary>메뉴를 연 카드가 고른 카드들 안에 있으면 고른 카드 모두, 아니면 그 카드 하나.</summary>
        private IReadOnlyList<WorkflowRow> MenuRows(WorkflowRow row)
        {
            var selected = WorkflowList.SelectedItems.Cast<WorkflowRow>().ToList();
            return selected.Contains(row) ? selected : new List<WorkflowRow> { row };
        }

        private void OnWorkflowMenuOpened(object sender, RoutedEventArgs e)
        {
            if (!(sender is ContextMenu menu) || !(menu.DataContext is WorkflowRow row)) return;
            var count = MenuRows(row).Count;
            var item = menu.Items.OfType<MenuItem>().First(i => Equals(i.Tag, "group"));
            item.Header = count > 1 ? "그룹 정하기(" + count + "개)…" : "그룹 정하기…";
        }

        private void OnSetGroupMenu(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is WorkflowRow row) AskGroup(MenuRows(row));
        }

        private void AskGroup(IReadOnlyList<WorkflowRow> rows)
        {
            var window = new GroupWindow(rows.Select(r => r.Name).ToList(), rows.Select(r => r.Group).ToList(), AllGroups()) { Owner = this };
            if (window.ShowDialog() == true) SetGroup(rows.Select(r => r.Entry.FilePath).ToList(), window.Group);
        }

        /// <summary>파일에 바로 저장한다. 열어 둔 워크플로우에 저장 안 한 변경이 있으면 그것만 편집기에서 바꾸고 저장은 사람에게 맡긴다.</summary>
        private void SetGroup(IReadOnlyList<string> paths, string? group)
        {
            var engine = _device?.Engine;
            if (engine is null) return;
            var failed = WorkflowGroups.Set(paths.Where(p => !PathEquals(p, _editingPath)), group);

            var unsaved = false;
            var saved = false;
            if (_editing != null && paths.Any(p => PathEquals(p, _editingPath)))
            {
                CommitPendingEdits();
                unsaved = _dirty;
                _editing.Group = group;
                WorkflowGroupPicker.Group = group;
                MarkDirty();
                saved = _dirty && !unsaved && SaveEditing(followGroup: false);
            }

            if (!saved) engine.Reload();
            var target = GroupChoice.Clean(group) ?? "그룹 없음";
            if (failed.Count > 0) Notify(NoticeLevel.Warning, "그룹을 바꾸지 못한 워크플로우 " + failed.Count + "개", string.Join(Environment.NewLine, failed));
            else SetStatus("그룹 변경: 워크플로우 " + paths.Count + "개 → " + target + (unsaved ? ". 열어 둔 것은 저장 필요." : string.Empty));
        }
    }
}
