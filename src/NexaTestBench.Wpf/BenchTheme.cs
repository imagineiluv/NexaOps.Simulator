using System.Windows;
using System.Windows.Media;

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
            var buttons=new Style(typeof(System.Windows.Controls.Button),(Style)controls[typeof(System.Windows.Controls.Button)]);
            buttons.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(3)));
            w.Resources[typeof(System.Windows.Controls.Button)]=buttons;
            var combo=new Style(typeof(System.Windows.Controls.ComboBox),(Style)controls[typeof(System.Windows.Controls.ComboBox)]);
            combo.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(6,0,6,0)));
            w.Resources[typeof(System.Windows.Controls.ComboBox)]=combo;
            var evidenceGrid=new Style(typeof(System.Windows.Controls.DataGrid),(Style)controls[typeof(System.Windows.Controls.DataGrid)]);
            evidenceGrid.Setters.Add(new Setter(System.Windows.Controls.DataGrid.IsReadOnlyProperty,true));
            evidenceGrid.Setters.Add(new Setter(System.Windows.Controls.DataGrid.AutoGenerateColumnsProperty,false));
            w.Resources[typeof(System.Windows.Controls.DataGrid)]=evidenceGrid;
        }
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
