using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using NexaOps.Common;

namespace NexaOps.Common.Wpf
{
    /// <summary>그룹을 고르거나 새 이름을 적는 칸. 적는 동안은 바꾸지 않고, 고르거나 Enter를 누르거나 칸을 떠날 때 한 번 알린다.</summary>
    public partial class GroupPicker : UserControl
    {
        private string? _group;

        public GroupPicker() => InitializeComponent();

        /// <summary>사람이 그룹을 바꿨다.</summary>
        public event EventHandler? Changed;

        /// <summary>고를 이름들. 펼칠 때마다 다시 묻는다.</summary>
        public Func<IEnumerable<string?>>? Groups { get; set; }

        /// <summary>그룹. 없으면 null. 넣을 때는 <see cref="Changed"/>를 알리지 않는다.</summary>
        public string? Group
        {
            get => _group;
            set
            {
                _group = GroupChoice.Clean(value);
                ShowText(_group);
            }
        }

        /// <summary>칸에 적힌 글을 그룹으로 정한다. 쓰고 있는 그룹과 대소문자만 다르면 그 이름을 쓴다.</summary>
        public void Commit()
        {
            var typed = GroupChoice.Clean(NameBox.Text);
            var group = typed is null ? null : Names().FirstOrDefault(n => GroupChoice.SameName(n, typed)) ?? typed;
            ShowText(group);
            if (group == _group) return;
            _group = group;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private IReadOnlyList<string> Names() => GroupChoice.Names(Groups?.Invoke() ?? new string?[0]);

        private void ShowText(string? group)
        {
            NameBox.SelectedItem = null;
            NameBox.Text = group ?? string.Empty;
        }

        private void OnOpened(object sender, EventArgs e)
        {
            // 목록을 바꾸면 적던 글이 지워질 수 있다.
            var text = NameBox.Text;
            NameBox.ItemsSource = Names();
            NameBox.Text = text;
        }

        private void OnClosed(object sender, EventArgs e) => Commit();

        private void OnLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (!NameBox.IsKeyboardFocusWithin && !NameBox.IsDropDownOpen) Commit();
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (NameBox.IsDropDownOpen) return;
            if (e.Key == Key.Enter && GroupChoice.Clean(NameBox.Text) != _group)
            {
                Commit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && NameBox.Text != (_group ?? string.Empty))
            {
                ShowText(_group);
                e.Handled = true;
            }
        }
    }
}
