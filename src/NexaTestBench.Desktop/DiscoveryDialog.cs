using System;
using System.Collections.Generic;
using System.Linq;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using System.Windows;
using System.Windows.Controls;

namespace NexaTestBench.Desktop {

internal sealed class DiscoveryDialog : Window
{
    private readonly List<CheckBox> options = new();
    internal IReadOnlyList<Discovery> Selection => options.Where(c => c.IsEnabled && c.IsChecked == true)
        .Select(c => (Discovery)c.Tag).ToArray();

    internal DiscoveryDialog(IReadOnlyList<Discovery> rows)
    {
        Title = "프로젝트 검색 결과";
        Width = 760;
        Height = 520;
        MinWidth = 500;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        BenchTheme.Apply(this, false);
        SetResourceReference(BackgroundProperty, "Nx.Window");
        SetResourceReference(ForegroundProperty, "Nx.Text");
        var content = new DockPanel { Margin = new Thickness(20) };
        var title = new TextBlock { Text = $"발견한 항목 {rows.Count}개  ·  등록할 프로젝트를 선택하세요.",
            FontSize = 17, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(title, Dock.Top);
        content.Children.Add(title);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var accept = new ButtonWidget { Content = "선택 등록", IsDefault = true, IsEnabled = false };
        accept.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(new ButtonWidget { Content = "취소", IsCancel = true });
        buttons.Children.Add(accept);
        content.Children.Add(buttons);
        var panel = new StackPanel();
        foreach (var row in rows)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = row.Project?.Name ?? "확인 필요", FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = row.Path, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = row.Detail, TextWrapping = TextWrapping.Wrap });
            var box = new CheckBox { Content = text, IsEnabled = row.Selectable, Tag = row,
                VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(8) };
            box.Click += (_, _) => accept.IsEnabled = Selection.Count > 0;
            options.Add(box);
            panel.Children.Add(box);
        }
        content.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = content;
    }
}
}
