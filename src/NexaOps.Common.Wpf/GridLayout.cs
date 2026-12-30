using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace NexaOps.Common.Wpf
{
    /// <summary>
    /// 표의 열 너비·순서·숨김·정렬을 기억하고, 머리글을 오른쪽 단추로 누르면 열을 고르는 메뉴를 연다.
    /// 처음과 다른 것만 <c>grid.표.열=너비</c>, <c>grid.표.@order=열,…</c>, <c>grid.표.@hidden=열,…</c>, <c>grid.표.@sort=열,asc|desc</c>로 적는다.
    /// </summary>
    public sealed class GridLayout
    {
        private const double MaxWidth = 4000;

        private readonly DataGrid _grid;
        private readonly string _prefix;
        private readonly Dictionary<DataGridColumn, DataGridLength> _defaults;
        private readonly HashSet<DataGridColumn> _hidden = new HashSet<DataGridColumn>();
        private readonly HashSet<DataGridColumn> _unavailable = new HashSet<DataGridColumn>();

        private readonly bool _keepsSort;
        private (DataGridColumn Column, ListSortDirection Direction)? _sort;

        /// <param name="name">파일에 적을 표 이름.</param>
        /// <param name="store">기억한 배치. 바로 되살린다.</param>
        /// <param name="keepsSort">정렬도 파일에 적는지. 새 줄이 계속 들어오는 표는 끈다(다음에 열 때 새 줄이 가운데에 끼어 보이지 않게).</param>
        public GridLayout(DataGrid grid, string name, LayoutStore store, bool keepsSort = true)
        {
            _keepsSort = keepsSort;
            _grid = grid ?? throw new ArgumentNullException(nameof(grid));
            _prefix = "grid." + name + ".";
            _defaults = grid.Columns.ToDictionary(c => c, c => c.Width);
            // 표에 다른 메뉴가 있어도(태그 표의 줄 메뉴) 머리글에서는 이 메뉴를 연다.
            grid.AddHandler(FrameworkElement.ContextMenuOpeningEvent, new ContextMenuEventHandler(OnMenuOpening), true);
            // 정렬 방향은 이 알림 뒤에 표가 바꾼다. 표와 같은 셈으로 미리 적어 둔다.
            grid.Sorting += (s, e) => _sort = (e.Column, e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending);
            Restore(store);
        }

        public DataGrid Grid => _grid;

        /// <summary>
        /// 고른 정렬을 다시 건다. 표는 줄 목록(ItemsSource)을 바꾸면 정렬을 버리므로, 목록을 넣은 뒤에 부른다.
        /// </summary>
        public void ApplySort()
        {
            if (!(_sort is (DataGridColumn, ListSortDirection) sort) || !_grid.CanUserSortColumns || string.IsNullOrEmpty(sort.Column.SortMemberPath)) return;
            ShowSort(sort.Column, sort.Direction);
        }

        /// <summary>정렬을 풀어 원래 순서로 둔다.</summary>
        public void ClearSort()
        {
            _sort = null;
            ShowSort(null, default);
        }

        private void ShowSort(DataGridColumn? column, ListSortDirection direction)
        {
            var sorts = _grid.Items.SortDescriptions;
            sorts.Clear();
            if (column != null) sorts.Add(new SortDescription(column.SortMemberPath, direction));
            foreach (var each in _grid.Columns) each.SortDirection = each == column ? direction : (ListSortDirection?)null;
        }

        /// <summary>지금 보여 줄 것이 없어 프로그램이 숨기는 열(IOConfig가 없을 때의 IOName). 메뉴에도 나오지 않는다.</summary>
        public void SetAvailable(DataGridColumn column, bool available)
        {
            if (available) _unavailable.Remove(column);
            else _unavailable.Add(column);
            ShowColumns();
        }

        public void SetHidden(DataGridColumn column, bool hidden)
        {
            if (hidden) _hidden.Add(column);
            else _hidden.Remove(column);
            ShowColumns();
        }

        /// <summary>열 너비와 순서를 처음대로. 숨긴 열은 그대로 둔다.</summary>
        public void Reset()
        {
            for (var i = 0; i < _grid.Columns.Count; i++)
            {
                _grid.Columns[i].Width = _defaults[_grid.Columns[i]];
                _grid.Columns[i].DisplayIndex = i;
            }
        }

        public void Save(LayoutStore store)
        {
            foreach (var column in _grid.Columns) store[_prefix + NameOf(column)] = SameWidth(column.Width, _defaults[column]) ? null : ToText(column.Width);
            // 한 번도 보이지 않은 표는 순서가 정해지지 않았을 수 있다. 그때는 적혀 있던 순서를 둔다.
            if (_grid.Columns.All(c => c.DisplayIndex >= 0))
            {
                var order = _grid.Columns.OrderBy(c => c.DisplayIndex).ToList();
                store[_prefix + "@order"] = order.SequenceEqual(_grid.Columns) ? null : Join(order);
            }

            store[_prefix + "@hidden"] = _hidden.Count == 0 ? null : Join(_grid.Columns.Where(_hidden.Contains));
            store[_prefix + "@sort"] = _keepsSort && _sort is (DataGridColumn, ListSortDirection) sort
                ? NameOf(sort.Column) + (sort.Direction == ListSortDirection.Ascending ? ",asc" : ",desc") : null;
        }

        /// <summary>머리글 메뉴: 열마다 보이기·숨기기와 처음대로.</summary>
        public ContextMenu CreateMenu()
        {
            var menu = new ContextMenu { Style = (Style)_grid.FindResource("Nx.ContextMenu") };
            var checks = new List<(MenuItem Item, DataGridColumn Column)>();
            void Update()
            {
                // 모두 숨기면 머리글이 없어져 되돌릴 수 없다.
                foreach (var (item, _) in checks) item.IsEnabled = !item.IsChecked || checks.Count(c => c.Item.IsChecked) > 1;
            }

            foreach (var column in _grid.Columns.Where(c => !_unavailable.Contains(c)).OrderBy(c => c.DisplayIndex))
            {
                var item = new MenuItem { Header = NameOf(column), IsCheckable = true, IsChecked = !_hidden.Contains(column), StaysOpenOnClick = true };
                // 누르지 않고 켜고 끄는 화면 읽기 프로그램도 같게 되도록 Click이 아니라 켜짐이 바뀔 때 한다.
                RoutedEventHandler changed = (s, e) =>
                {
                    SetHidden(column, !item.IsChecked);
                    Update();
                };
                item.Checked += changed;
                item.Unchecked += changed;
                checks.Add((item, column));
                menu.Items.Add(item);
            }

            Update();
            menu.Items.Add(new Separator());
            if (_grid.CanUserSortColumns)
            {
                var unsort = new MenuItem { Header = "정렬 해제", IsEnabled = _sort != null };
                unsort.Click += (s, e) => ClearSort();
                menu.Items.Add(unsort);
            }

            var reset = new MenuItem { Header = "열 너비·순서 처음대로" };
            reset.Click += (s, e) => Reset();
            menu.Items.Add(reset);
            return menu;
        }

        private void OnMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var at = e.OriginalSource as DependencyObject;
            while (at != null && !(at is DataGridColumnHeader) && at != _grid) at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);
            if (!(at is DataGridColumnHeader)) return;
            e.Handled = true;
            var menu = CreateMenu();
            menu.PlacementTarget = _grid;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        private void Restore(LayoutStore store)
        {
            foreach (var column in _grid.Columns)
                if (ParseWidth(store[_prefix + NameOf(column)]) is DataGridLength width) column.Width = width;

            _hidden.UnionWith(Split(store[_prefix + "@hidden"]));
            if (_hidden.Count == _grid.Columns.Count) _hidden.Clear();

            // 판이 바뀌어 새로 생긴 열은 뒤에 둔다.
            var order = Split(store[_prefix + "@order"]).Distinct().ToList();
            if (order.Count > 0)
            {
                order.AddRange(_grid.Columns.Except(order).ToList());
                for (var i = 0; i < order.Count; i++) order[i].DisplayIndex = i;
            }

            ShowColumns();

            var words = (store[_prefix + "@sort"] ?? string.Empty).Split(',');
            if (_keepsSort && words.Length == 2 && (words[1] == "asc" || words[1] == "desc") && Split(words[0]).FirstOrDefault() is DataGridColumn sorted)
            {
                _sort = (sorted, words[1] == "asc" ? ListSortDirection.Ascending : ListSortDirection.Descending);
                if (_grid.ItemsSource != null) ApplySort();
            }
        }

        private void ShowColumns()
        {
            foreach (var column in _grid.Columns)
                column.Visibility = _hidden.Contains(column) || _unavailable.Contains(column) ? Visibility.Collapsed : Visibility.Visible;
        }

        private IEnumerable<DataGridColumn> Split(string? names) =>
            (names ?? string.Empty).Split(',').Select(n => _grid.Columns.FirstOrDefault(c => NameOf(c) == n.Trim())).Where(c => c != null).Select(c => c!);

        private static string Join(IEnumerable<DataGridColumn> columns) => string.Join(",", columns.Select(NameOf));

        /// <summary>열 이름: 머리글에서 괄호 안의 설명을 뺀 것. 예: 값 (눌러서 고친다) → 값.</summary>
        private static string NameOf(DataGridColumn column) => (column.Header as string ?? string.Empty).Split('(')[0].Trim();

        private static bool SameWidth(DataGridLength a, DataGridLength b) =>
            a.UnitType == b.UnitType && (!(a.IsAbsolute || a.IsStar) || Math.Abs(a.Value - b.Value) < 0.005);

        /// <summary>픽셀이면 180, 남은 자리를 나누는 비율이면 1.3*. 내용에 맞추는 열은 끌면 픽셀이 된다.</summary>
        private static string? ToText(DataGridLength width) =>
            width.IsStar ? width.Value.ToString("0.###", CultureInfo.InvariantCulture) + "*" :
            width.IsAbsolute ? Math.Round(width.Value).ToString(CultureInfo.InvariantCulture) : null;

        private static DataGridLength? ParseWidth(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var star = text!.EndsWith("*", StringComparison.Ordinal);
            if (!double.TryParse(star ? text.Substring(0, text.Length - 1) : text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
            if (!(value > 0) || value > MaxWidth) return null;
            return new DataGridLength(value, star ? DataGridLengthUnitType.Star : DataGridLengthUnitType.Pixel);
        }
    }
}
