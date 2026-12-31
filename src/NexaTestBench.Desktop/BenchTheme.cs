using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Desktop
{
    /// <summary>Exact shared Simulator/Emulator Nx palettes, linked into the modern WPF executable.
    /// Old TestBench aliases remain mapped for the existing native charts and screens.</summary>
    internal static class BenchTheme
    {
        /// <summary>창이 어두운 화면을 쓰는지. 이 테마를 입히지 않은 창은 밝은 화면으로 본다.</summary>
        internal static bool IsDark(Window w)=>w.Resources.MergedDictionaries.OfType<NexaTheme>().FirstOrDefault()?.Mode==NexaThemeMode.Dark;

        internal static void SetDensity(Window window,BenchDensity density)
        {
            var (font,row,header)=density switch
            {
                BenchDensity.Compact=>(12d,27d,29d),
                BenchDensity.Comfortable=>(15d,36d,38d),
                _=>(13d,30d,32d)
            };
            window.Resources["Bench.Density"]=density;
            window.Resources["Bench.BodySize"]=font;
            window.Resources["Bench.RowHeight"]=row;
            window.Resources["Bench.HeaderHeight"]=header;
            window.FontSize=font;
        }

        internal static void Apply(Window w,bool dark)
        {
            if(!w.Resources.Contains("Bench.Density"))SetDensity(w,BenchDensity.Standard);
            if(!WindowTheme.GetIsEnabled(w))
            {
                // 제목 표시줄도 테마를 따른다. 함께 바뀌는 글꼴과 바탕은 이 앱의 것으로 되돌린다.
                var (font,size)=(w.FontFamily,w.FontSize);
                WindowTheme.SetIsEnabled(w,true);
                w.FontFamily=font;w.FontSize=size;w.ClearValue(TextOptions.TextFormattingModeProperty);
                w.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty,"Surface");
                w.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,"Text");
            }
            foreach(string key in w.Resources.Keys.OfType<string>().Where(key=>key.StartsWith("Nx.",StringComparison.Ordinal)).ToArray())w.Resources.Remove(key);
            var dictionaries=w.Resources.MergedDictionaries;
            var previous=dictionaries.FirstOrDefault(d=>d.Source?.OriginalString.EndsWith("/Light.xaml")==true||d.Source?.OriginalString.EndsWith("/Dark.xaml")==true);
            var next=new ResourceDictionary{Source=new Uri($"/NexaOps.Common.Wpf;component/Themes/{(dark?"Dark":"Light")}.xaml",UriKind.Relative)};
            if(previous is null)dictionaries.Insert(0,next);else dictionaries[dictionaries.IndexOf(previous)]=next;
            if(!dictionaries.Any(d=>d.Source?.OriginalString.EndsWith("/Controls.xaml")==true))
            {
                var controls=new ResourceDictionary{Source=new Uri("/NexaOps.Common.Wpf;component/Themes/Controls.xaml",UriKind.Relative)};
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
                // Readable evidence rows at the app's body font; auto height allows wrapped content.
                evidenceGrid.Setters.Add(new Setter(System.Windows.Controls.Control.FontSizeProperty,new DynamicResourceExtension("Bench.BodySize")));
                evidenceGrid.Setters.Add(new Setter(System.Windows.Controls.DataGrid.MinRowHeightProperty,new DynamicResourceExtension("Bench.RowHeight")));
                evidenceGrid.Setters.Add(new Setter(System.Windows.Controls.DataGrid.RowHeightProperty,double.NaN));
                evidenceGrid.Setters.Add(new Setter(System.Windows.Controls.DataGrid.ColumnHeaderHeightProperty,new DynamicResourceExtension("Bench.HeaderHeight")));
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
}
