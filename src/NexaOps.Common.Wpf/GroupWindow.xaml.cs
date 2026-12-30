using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using NexaOps.Common;

namespace NexaOps.Common.Wpf
{
    /// <summary>고른 워크플로우·시나리오의 그룹을 묻는다. 적용을 누르면 <c>DialogResult</c>가 참이다.</summary>
    public partial class GroupWindow : Window
    {
        /// <param name="names">바꿀 것들의 이름.</param>
        /// <param name="now">지금 그룹들. 모두 같으면 칸에 미리 적는다.</param>
        /// <param name="groups">고를 그룹들.</param>
        public GroupWindow(IReadOnlyList<string> names, IReadOnlyList<string?> now, IEnumerable<string?> groups)
        {
            if (names is null) throw new ArgumentNullException(nameof(names));
            if (now is null) throw new ArgumentNullException(nameof(now));
            InitializeComponent();
            var known = groups.ToList();
            Picker.Groups = () => known;
            Picker.Group = now.Count > 0 && now.All(g => GroupChoice.SameName(g, now[0])) ? now[0] : null;
            TargetText.Text = names.Count == 1 ? names[0] : names[0] + " 외 " + (names.Count - 1) + "개";
            TargetText.ToolTip = string.Join("\n", names);
            DesignTheme.Follow(this);
            Loaded += (s, e) => Picker.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        /// <summary>정한 그룹. 비웠으면 null.</summary>
        public string? Group => Picker.Group;

        private void OnApply(object sender, RoutedEventArgs e)
        {
            Picker.Commit();
            DialogResult = true;
        }
    }
}
