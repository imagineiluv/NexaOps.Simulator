using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NexaOps.Common.Wpf
{
    /// <summary>
    /// 목록의 카드를 끌어 그룹을 옮긴다. 끄는 동안 <see cref="GroupFilter"/>에 놓을 그룹이 나오고, 놓은 뒤에 옮기는 일을 부른다.
    /// 여러 개를 고르고 그 가운데 하나를 끌면 모두 옮긴다. 두 제품이 같이 쓴다.
    /// </summary>
    public sealed class GroupDrag
    {
        private readonly ListBox _list;
        private readonly GroupFilter _filter;
        private readonly Func<object, string?> _groupOf;
        private readonly Func<object, bool> _canMove;
        private readonly Func<IEnumerable<string?>> _groups;
        private readonly Action<IReadOnlyList<object>, string?> _move;
        private readonly Action<IReadOnlyList<object>> _moveToNew;
        private IReadOnlyList<object> _rows = new object[0];
        private Point _start;
        private object? _pressedInSelection;

        /// <param name="canMove">옮길 수 있는 줄인지(읽지 못한 파일은 안 된다).</param>
        /// <param name="groups">놓을 수 있는 그룹들.</param>
        /// <param name="move">줄들을 그룹으로 옮긴다(null이면 그룹 없음).</param>
        /// <param name="moveToNew">새 이름을 물어 줄들을 옮긴다.</param>
        public GroupDrag(ListBox list, GroupFilter filter, Func<object, string?> groupOf, Func<object, bool> canMove, Func<IEnumerable<string?>> groups,
            Action<IReadOnlyList<object>, string?> move, Action<IReadOnlyList<object>> moveToNew)
        {
            _list = list ?? throw new ArgumentNullException(nameof(list));
            _filter = filter ?? throw new ArgumentNullException(nameof(filter));
            _groupOf = groupOf;
            _canMove = canMove;
            _groups = groups;
            _move = move;
            _moveToNew = moveToNew;
            list.PreviewMouseLeftButtonDown += OnDown;
            list.PreviewMouseMove += OnMove;
            list.PreviewMouseLeftButtonUp += OnUp;
        }

        /// <summary>끌 줄들: 누른 줄이 고른 것들 안에 있으면 고른 것 모두, 아니면 누른 줄 하나.</summary>
        public IReadOnlyList<object> RowsFor(object pressed)
        {
            var rows = _list.SelectedItems.Contains(pressed) ? _list.Items.Cast<object>().Where(_list.SelectedItems.Contains) : new[] { pressed };
            return rows.Where(_canMove).ToList();
        }

        /// <summary>놓을 그룹을 보이고 <paramref name="drag"/>(놓거나 그만둘 때까지 돌아오지 않는다)가 끝나면 고른 그룹으로 옮긴다.</summary>
        public void Run(IReadOnlyList<object> rows, Action drag)
        {
            if (rows.Count == 0) return;
            _filter.BeginMove(rows.Select(_groupOf).ToList(), _groups());
            GroupTarget? target;
            try
            {
                drag();
            }
            finally
            {
                target = _filter.EndMove();
            }

            if (target is null) return;
            if (target.IsNew) _moveToNew(rows);
            else _move(rows, target.Group);
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            _rows = new object[0];
            _pressedInSelection = null;
            if (Keyboard.Modifiers != ModifierKeys.None || !(ItemAt(e.OriginalSource) is ListBoxItem item)) return;
            var row = _list.ItemContainerGenerator.ItemFromContainer(item);
            _start = e.GetPosition(_list);
            _rows = RowsFor(row);
            if (_list.SelectedItems.Count < 2 || !item.IsSelected) return;
            // 여러 개를 고른 채 그 하나를 누르면 목록은 바로 하나만 남긴다. 끌 수 있게 손을 뗄 때로 미룬다.
            _pressedInSelection = row;
            item.Focus();
            e.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_rows.Count == 0) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _rows = new object[0];
                return;
            }

            var moved = e.GetPosition(_list) - _start;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var rows = _rows;
            _rows = new object[0];
            _pressedInSelection = null;
            Mouse.Capture(null); // 목록이 끄는 동안 다른 줄을 고르지 않게 한다.
            e.Handled = true;
            Run(rows, () => DragDrop.DoDragDrop(_list, new DataObject(typeof(GroupDrag), this), DragDropEffects.Move));
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            _rows = new object[0];
            if (!(_pressedInSelection is object row)) return;
            _pressedInSelection = null;
            _list.SelectedItem = row;
            foreach (var other in _list.SelectedItems.Cast<object>().Where(o => !Equals(o, row)).ToList()) _list.SelectedItems.Remove(other);
        }

        private ListBoxItem? ItemAt(object source)
        {
            for (var at = source as DependencyObject; at != null && !ReferenceEquals(at, _list); at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
                if (at is ListBoxItem item) return item;
            return null;
        }
    }

    /// <summary>끌어다 놓을 곳 하나.</summary>
    public sealed class GroupTarget
    {
        internal GroupTarget(string? group, bool isNew, bool isHere)
        {
            Group = group;
            IsNew = isNew;
            IsHere = isHere;
        }

        /// <summary>그룹 이름. 그룹 없음과 새 그룹이면 null.</summary>
        public string? Group { get; }

        public bool IsNew { get; }

        /// <summary>끄는 것이 모두 이미 이 그룹인지. 놓을 수 없다.</summary>
        public bool IsHere { get; }

        public bool CanDrop => !IsHere;

        public string Text => IsNew ? "+ 새 그룹…" : Group ?? "그룹 없음";
    }
}
