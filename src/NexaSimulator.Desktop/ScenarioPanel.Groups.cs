using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using NexaOps.Common;
using NexaOps.Common.Wpf;
using NexaSimulator.Desktop.ViewModels;

namespace NexaSimulator.Desktop
{
    /// <summary>시나리오 탭: 시나리오 그룹과 목록 거르기.</summary>
    public partial class ScenarioPanel
    {
        /// <summary>시나리오를 끌어 그룹을 옮기는 부품.</summary>
        internal GroupDrag? ScenarioDrag { get; private set; }

        private void InitGroups(LayoutStore layout)
        {
            ScenarioGroupFilter.Saved = layout["filter.group"];
            ScenarioGroupFilter.Changed += (s, e) => FilterList();
            FilterList();
            ScenarioDrag = new GroupDrag(ScenarioList, ScenarioGroupFilter, row => ((ScenarioRow)row).Group, row => ((ScenarioRow)row).Scenario != null, AllGroups,
                (rows, group) => SetGroup(rows.Cast<ScenarioRow>().ToList(), group), rows => AskGroup(rows.Cast<ScenarioRow>().ToList()));
            ScenarioGroupPicker.Groups = AllGroups;
            ScenarioGroupPicker.Changed += (s, e) =>
            {
                if (_loading || !(Row is { } row) || row.Scenario is null) return;
                row.Scenario.Group = ScenarioGroupPicker.Group;
                Edited(steps: false);
                // 고친 시나리오가 목록에서 사라져 편집 칸이 비지 않게 새 그룹을 따라간다.
                if (!ScenarioGroupFilter.Accepts(row.Group)) ScenarioGroupFilter.Choose(GroupChoice.Of(row.Group));
                FilterList();
            };
        }

        private IEnumerable<string?> AllGroups() => _rows.Select(r => r.Group);

        /// <summary>그룹 목록과 숨은 오류 수를 지금 목록에 맞춘다.</summary>
        private void ShowGroups() => ScenarioGroupFilter.Show(_rows.Select(r => (r.Group, r.HasError)));

        /// <summary>그룹과 찾는 글에 맞는 것만 보인다. 고른 것이 숨으면 보이는 첫 줄을 고른다.</summary>
        private void FilterList()
        {
            if (ScenarioList is null || ScenarioGroupFilter is null) return;
            var row = Row;
            var text = FlowSearch.Text.Trim();
            ScenarioList.Items.Filter = item => item is ScenarioRow r && ScenarioGroupFilter.Accepts(r.Group) &&
                (r.Title.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || (r.Group ?? string.Empty).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
            if (!_loading && row != null && Row is null && text.Length == 0) ScenarioList.SelectedIndex = 0;
        }

        private IReadOnlyList<ScenarioRow> SelectedScenarios() => ScenarioList.SelectedItems.Cast<ScenarioRow>().Where(r => r.Scenario != null).ToList();

        private void OnSetGroup(object sender, RoutedEventArgs e)
        {
            var rows = SelectedScenarios();
            if (rows.Count > 0) AskGroup(rows);
        }

        private void AskGroup(IReadOnlyList<ScenarioRow> rows)
        {
            var window = new GroupWindow(rows.Select(r => r.Name).ToList(), rows.Select(r => r.Group).ToList(), AllGroups()) { Owner = Window.GetWindow(this) };
            if (window.ShowDialog() == true) SetGroup(rows, window.Group);
        }

        /// <summary>시나리오들의 그룹을 바꾼다. 다른 수정처럼 저장할 때 파일에 쓴다.</summary>
        public void SetGroup(IReadOnlyList<ScenarioRow> rows, string? group)
        {
            foreach (var row in rows.Where(r => !GroupChoice.SameName(r.Group, group)))
            {
                row.Scenario!.Group = GroupChoice.Clean(group);
                row.MarkChanged(steps: false);
            }

            _loading = true;
            ScenarioGroupPicker.Group = Row?.Group;
            _loading = false;
            ShowGroups();
            FilterList();
            _host!.Notify(NoticeLevel.Info, "그룹 변경: 시나리오 " + rows.Count + "개 → " + (GroupChoice.Clean(group) ?? "그룹 없음") + ". 저장하면 파일에 기록.");
        }
    }
}
