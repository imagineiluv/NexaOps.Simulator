using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using NexaOps.Common;

namespace NexaOps.Common.Wpf
{
    /// <summary>
    /// 워크플로우·시나리오 목록의 그룹 거르기. 보이는 것만 바꾼다(숨은 것도 돈다).
    /// 숨은 것에 오류가 있으면 수를 보여 놓치지 않게 한다.
    /// </summary>
    public partial class GroupFilter : UserControl
    {
        private GroupChoice _chosen = GroupChoice.All;
        private bool _loading;
        private bool _moving;
        private bool _hasGroups;
        private GroupTarget? _dropped;

        public GroupFilter() => InitializeComponent();

        /// <summary>고른 그룹이 바뀌었다.</summary>
        public event EventHandler? Changed;

        public GroupChoice Chosen => _chosen;

        /// <summary>새로 만드는 것에 넣을 그룹. 전체나 그룹 없음을 보고 있으면 null.</summary>
        public string? NewGroup => _chosen.Name;

        /// <summary>기억할 글(<see cref="GroupChoice.Saved"/>). 되살린 그룹이 목록에 없으면 <see cref="Show"/>가 전체로 바꾼다.</summary>
        public string? Saved
        {
            get => _chosen.Saved;
            set => _chosen = GroupChoice.Parse(value);
        }

        public bool Accepts(string? group) => _chosen.Accepts(group);

        /// <summary>고를 목록과 숨은 오류 수를 지금 목록에 맞춘다. 고른 그룹이 없어졌으면 전체로 돌아간다. 목록이 비었으면(읽는 중, 장치 정지) 고른 것을 둔다.</summary>
        public void Show(IEnumerable<(string? Group, bool HasError)> rows)
        {
            var all = rows.ToList();
            var choices = GroupChoice.List(all.Select(r => r.Group));
            var gone = all.Count > 0 && !_chosen.IsAll && !choices.Any(c => c.Matches(_chosen));
            if (gone) _chosen = GroupChoice.All;

            _hasGroups = choices.Count > 0;
            ShowParts();
            _loading = true;
            try
            {
                if (!(GroupBox.ItemsSource is IReadOnlyList<GroupChoice> shown) || !shown.Select(c => c.Text).SequenceEqual(choices.Select(c => c.Text))) GroupBox.ItemsSource = choices;
                SelectChosen();
            }
            finally
            {
                _loading = false;
            }

            var hidden = all.Count(r => r.HasError && !Accepts(r.Group));
            HiddenErrorButton.Content = "숨은 오류 " + hidden.ToString(CultureInfo.InvariantCulture) + "개";
            HiddenErrorButton.Visibility = hidden == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (gone) Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Choose(GroupChoice choice)
        {
            if (choice is null) throw new ArgumentNullException(nameof(choice));
            if (_chosen.Matches(choice)) return;
            _chosen = choice;
            _loading = true;
            SelectChosen();
            _loading = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>끄는 동안 놓을 그룹들을 보인다. 그룹이 하나도 없어도 새 그룹에 놓을 수 있다.</summary>
        /// <param name="moving">끄는 것들의 지금 그룹.</param>
        internal void BeginMove(IReadOnlyList<string?> moving, IEnumerable<string?> groups)
        {
            _moving = true;
            _dropped = null;
            var names = GroupChoice.Names(groups);
            GroupTarget Target(string? name) => new GroupTarget(name, false, moving.All(g => GroupChoice.SameName(g, name)));
            var targets = names.Select(n => Target(n)).ToList();
            if (names.Count > 0) targets.Add(Target(null));
            targets.Add(new GroupTarget(null, true, false));
            MoveText.Text = moving.Count + "개 이동: 놓을 그룹 선택";
            MoveTargets.ItemsSource = targets;
            ShowParts();
        }

        /// <summary>놓을 그룹들을 감추고, 놓은 곳을 돌려준다. 놓지 않았으면 null.</summary>
        internal GroupTarget? EndMove()
        {
            _moving = false;
            MoveTargets.ItemsSource = null;
            ShowParts();
            var dropped = _dropped;
            _dropped = null;
            return dropped;
        }

        private void ShowParts()
        {
            Visibility = _hasGroups || _moving ? Visibility.Visible : Visibility.Collapsed;
            GroupBox.Visibility = _hasGroups ? Visibility.Visible : Visibility.Collapsed;
            MovePanel.Visibility = _moving ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnTargetOver(object sender, DragEventArgs e)
        {
            var ours = _moving && e.Data.GetDataPresent(typeof(GroupDrag));
            e.Effects = ours ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
            if (ours) ((FrameworkElement)sender).Tag = "over";
        }

        private void OnTargetLeave(object sender, DragEventArgs e) => ((FrameworkElement)sender).Tag = null;

        private void OnTargetDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (_moving && e.Data.GetDataPresent(typeof(GroupDrag))) _dropped = ((FrameworkElement)sender).DataContext as GroupTarget;
        }

        private void SelectChosen() => GroupBox.SelectedItem = GroupBox.Items.Cast<GroupChoice>().FirstOrDefault(c => c.Matches(_chosen));

        private void OnSelected(object sender, SelectionChangedEventArgs e)
        {
            if (!_loading && GroupBox.SelectedItem is GroupChoice choice) Choose(choice);
        }

        private void OnShowHidden(object sender, RoutedEventArgs e) => Choose(GroupChoice.All);
    }
}
