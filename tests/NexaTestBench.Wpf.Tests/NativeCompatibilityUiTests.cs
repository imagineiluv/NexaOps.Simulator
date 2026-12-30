using System.IO;
using System.Windows;
using System.Windows.Controls;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Wpf.Tests;

public sealed class NativeCompatibilityUiTests
{
    private const string Plc="""
devices:
  - name: PLC1
    listenAddress: 127.0.0.1
    port: 57930
    mapFile: missing.map.xml
    ioConfigFile: missing.config.json
    workflowFolder: workflows
    writeInitValues: true
    snapshotFile: memory.json
remote:
  enabled: true
  token: SECRET-DO-NOT-DISPLAY
""";
    private const string Secs="""
secs:
  - name: SECS1
    role: host
    mode: active
    address: 127.0.0.1
    port: 57931
    deviceId: 23
    smdFile: missing.smd
    scenarioFolder: scenarios
    autoReply: marked
    linkTest: 15
    sendS1F13: true
""";

    [Fact]
    public void Actual_sta_preflight_button_requires_loaded_yaml_and_only_displays_read_only_candidate()=>PreviewTests.OnSta(()=>
    {
        using var fixture=new Fixture();
        var page=new SimulatorSettingsPage(fixture.Folder,fixture.Runner);
        var panel=(NativeCompatibilityPanel)((ContentControl)page.FindName("CompatibilityHost")).Content;
        panel.DeviceName.Text="PLC1";panel.LinkName.Text="SECS1";
        Click(panel.InspectButton);
        Assert.Null(panel.Result);
        Assert.Contains("YAML",panel.Status);
        ReadYaml(page,"PlcHost");ReadYaml(page,"SecsHost");
        var originalPlc=File.ReadAllBytes(fixture.PlcPath);var originalSecs=File.ReadAllBytes(fixture.SecsPath);var prefs=File.ReadAllBytes(fixture.PrefsPath);
        Click(panel.InspectButton);
        Assert.True(panel.Result!.CanMapTransport);
        Assert.True(panel.Result.HasUnrepresentedBehavior);
        Assert.Contains("127.0.0.1:57930",panel.Result.Summary);
        Assert.Contains("127.0.0.1:57931",panel.Result.Summary);
        Assert.Contains("not",panel.Result.Summary,StringComparison.OrdinalIgnoreCase);
        Assert.Contains(panel.Result.Settings,row=>row.Path.EndsWith("mapFile")&&row.Status==NativeSettingStatus.ReferenceOnly);
        Assert.Contains(panel.Result.Settings,row=>row.Path.EndsWith("autoReply")&&row.Status==NativeSettingStatus.Unsupported);
        Assert.DoesNotContain("SECRET-DO-NOT-DISPLAY",panel.Result.ToString()+string.Join(" ",panel.Result.Settings));
        Assert.Equal(originalPlc,File.ReadAllBytes(fixture.PlcPath));Assert.Equal(originalSecs,File.ReadAllBytes(fixture.SecsPath));
        Assert.Equal(prefs,File.ReadAllBytes(fixture.PrefsPath));Assert.Equal(0,fixture.Runner.Calls);
    });

    [Fact]
    public void Dirty_or_external_changed_yaml_invalidates_previous_preflight_without_writing()=>PreviewTests.OnSta(()=>
    {
        using var fixture=new Fixture();
        var page=new SimulatorSettingsPage(fixture.Folder,fixture.Runner);
        ReadYaml(page,"PlcHost");ReadYaml(page,"SecsHost");
        var panel=(NativeCompatibilityPanel)((ContentControl)page.FindName("CompatibilityHost")).Content;
        panel.DeviceName.Text="PLC1";panel.LinkName.Text="SECS1";Click(panel.InspectButton);Assert.NotNull(panel.Result);
        var plc=(DependencyObject)((ContentControl)page.FindName("PlcHost")).Content;
        var yaml=Descendants(plc).OfType<TextBox>().Single(box=>box.AcceptsReturn&&!box.IsReadOnly);
        string original=yaml.Text;yaml.Text+="\n# unsaved";
        Assert.Null(panel.Result);Click(panel.InspectButton);Assert.Null(panel.Result);
        yaml.Text=original;
        File.AppendAllText(fixture.SecsPath,"\n# changed externally");
        Click(panel.InspectButton);Assert.Null(panel.Result);
        Assert.Equal(0,fixture.Runner.Calls);
        Assert.Equal(original,File.ReadAllText(fixture.PlcPath));
        Assert.EndsWith("# changed externally",File.ReadAllText(fixture.SecsPath));
    });

    [Fact]
    public void Compatibility_projection_never_echoes_unrecognized_keys_or_raw_invalid_values()
    {
        var inspection=NativeSimulatorConfigInspector.Inspect(Plc.Replace("mapFile: missing.map.xml","mapFile: missing.map.xml\n    SECRET-DO-NOT-DISPLAY: SECRET-DO-NOT-DISPLAY"),Secs,"PLC1","SECS1");
        var report=NativeCompatibilityReport.From(inspection);
        Assert.False(report.CanMapTransport);
        string display=report.Summary+string.Join(" ",report.Settings)+string.Join(" ",report.Diagnostics);
        Assert.DoesNotContain("SECRET-DO-NOT-DISPLAY",display);
        Assert.Contains(report.Diagnostics,row=>row.Code=="unknown-native-key");
    }
    private static void ReadYaml(SimulatorSettingsPage page,string host)
    {
        var pane=(DependencyObject)((ContentControl)page.FindName(host)).Content;
        Click(Descendants(pane).OfType<Button>().Single(b=>Equals(b.Content,"YAML 다시 읽기")));
    }
    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach(var item in LogicalTreeHelper.GetChildren(root))
            if(item is DependencyObject child)
                foreach(var descendant in Descendants(child))yield return descendant;
    }
    private sealed class FakeRunner:ISimulatorProcessRunner
    {
        public int Calls {get;private set;}
        public Task<SimulatorProcessResult> CheckAsync(SimulatorProcessSpec spec,TimeSpan timeout,CancellationToken token){Calls++;throw new InvalidOperationException("preflight must not launch");}
        public int Launch(SimulatorProcessSpec spec){Calls++;throw new InvalidOperationException("preflight must not launch");}
    }
    private sealed class Fixture:IDisposable
    {
        public string Folder {get;}=Directory.CreateTempSubdirectory("compatibility-ui-").FullName;
        public string PlcPath=>Path.Combine(Folder,"emulator.yaml");
        public string SecsPath=>Path.Combine(Folder,"simulator.yaml");
        public string PrefsPath=>Path.Combine(Folder,"simulator-workspaces.json");
        public FakeRunner Runner {get;}=new();
        public Fixture()
        {
            File.WriteAllText(PlcPath,Plc);File.WriteAllText(SecsPath,Secs);
            Assert.Null(new SimulatorWorkspacePreferences{Plc=new WorkspacePaths(Folder,PlcPath),Secs=new WorkspacePaths(Folder,SecsPath,LinkName:"SECS1")}.Save(PrefsPath));
        }
        public void Dispose()=>Directory.Delete(Folder,true);
    }
}
