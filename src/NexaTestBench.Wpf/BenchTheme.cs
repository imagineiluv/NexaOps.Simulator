using System.Windows;
using System.Windows.Media;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Wpf;

/// <summary>Exact shared Simulator/Emulator Nx palettes, linked into the modern WPF executable.
/// Old TestBench aliases remain mapped for the existing native charts and screens.</summary>
internal static class BenchTheme
{
    internal static void Apply(Window w,bool dark)
    {
        foreach(string key in w.Resources.Keys.OfType<string>().Where(key=>key.StartsWith("Nx.",StringComparison.Ordinal)).ToArray())w.Resources.Remove(key);
        var dictionaries=w.Resources.MergedDictionaries;
        var previous=dictionaries.FirstOrDefault(d=>d.Source?.OriginalString.EndsWith("/Light.xaml")==true||d.Source?.OriginalString.EndsWith("/Dark.xaml")==true);
        var next=new ResourceDictionary{Source=new Uri($"/NexaTestBench.Wpf;component/Themes/{(dark?"Dark":"Light")}.xaml",UriKind.Relative)};
        if(previous is null)dictionaries.Insert(0,next);else dictionaries[dictionaries.IndexOf(previous)]=next;
        if(!dictionaries.Any(d=>d.Source?.OriginalString.EndsWith("/Controls.xaml")==true))
        {
            var controls=new ResourceDictionary{Source=new Uri("/NexaTestBench.Wpf;component/Themes/Controls.xaml",UriKind.Relative)};
            dictionaries.Add(controls);
            // 위젯 라이브러리의 테마. 뒤의 사전이 이기므로 기본 컨트롤(입력 칸, 콤보상자, 탭, 표)도 에뮬레이터와 같은 모양을 쓴다.
            // Nx.* 이름의 모양과 색은 그대로 남는다.
            var theme=new NexaTheme{Density=WidgetDensity.Compact,Profile="nexa-default",Mode=dark?NexaThemeMode.Dark:NexaThemeMode.Light};
            dictionaries.Add(theme);
            Style Themed(Type control)=>new(control,(Style)w.FindResource(control));
            var buttons=Themed(typeof(System.Windows.Controls.Button));
            buttons.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(3)));
            w.Resources[typeof(System.Windows.Controls.Button)]=buttons;
            var combo=Themed(typeof(System.Windows.Controls.ComboBox));
            combo.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(6,0,6,0)));
            combo.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
            w.Resources[typeof(System.Windows.Controls.ComboBox)]=combo;
            var evidenceGrid=Themed(typeof(System.Windows.Controls.DataGrid));
            evidenceGrid.Setters.Add(new Setter(System.Windows.Controls.DataGrid.IsReadOnlyProperty,true));
            evidenceGrid.Setters.Add(new Setter(System.Windows.Controls.DataGrid.AutoGenerateColumnsProperty,false));
            w.Resources[typeof(System.Windows.Controls.DataGrid)]=evidenceGrid;
            var widget=new Style(typeof(ButtonWidget));
            widget.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(3)));
            w.Resources[typeof(ButtonWidget)]=widget;
        }
        dictionaries.OfType<NexaTheme>().Single().Mode=dark?NexaThemeMode.Dark:NexaThemeMode.Light;
        foreach(var (alias,nx) in new[]{("Surface","Nx.Window"),("Panel","Nx.Surface"),("Text","Nx.Text"),("Border","Nx.Border"),("Accent","Nx.Accent"),("Selection","Nx.Accent")})
            w.Resources[alias]=next[nx];
        if(SystemParameters.HighContrast)
        {
            foreach(string key in new[]{"Nx.Window","Nx.Surface","Nx.SurfaceAlt","Nx.Hover","Nx.Canvas","Nx.AccentSoft","Nx.AccentFaint","Nx.SuccessSoft","Nx.DangerSoft","Nx.WarningSoft","Nx.PurpleSoft","Surface","Panel"})
                w.Resources[key]=SystemColors.WindowBrush;
            foreach(string key in new[]{"Nx.Border","Nx.BorderStrong","Nx.Text","Nx.TextMuted","Nx.TextSubtle","Nx.Edge","Nx.AccentOnSoft","Nx.Success","Nx.Danger","Nx.Warning","Nx.Purple","Text","Border"})
                w.Resources[key]=SystemColors.WindowTextBrush;
            foreach(string key in new[]{"Nx.Accent","Nx.AccentHover","Accent","Selection"})w.Resources[key]=SystemColors.HighlightBrush;
            w.Resources["Nx.AccentText"]=SystemColors.HighlightTextBrush;
            w.Resources["Nx.CanvasDot"]=SystemColors.GrayTextBrush;w.Resources["Nx.ShadowColor"]=Colors.Transparent;
        }
    }
}
