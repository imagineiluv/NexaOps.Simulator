using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using NexaOps.Common.Wpf;

namespace NexaTestBench.Desktop
{
    /// <summary>연결 화면의 구역 하나.</summary>
    /// <param name="Id">창을 닫았다 열 때 기억하는 이름. 바꾸면 기억한 자리를 잃는다.</param>
    /// <param name="LinkKind">이 구역이 설정하는 통신 종류. 프로필의 연결 종류(kind)와 같다.</param>
    internal enum UnsavedSettingsChoice { Save, Discard, Cancel }
    internal sealed record ConnectionSection(string Id,string Name,string? LinkKind,FrameworkElement View);

    /// <summary>
    /// 연결 상태와 통신 종류별 시뮬레이터 설정을 한곳에서 다룬다. 통신 종류가 늘면 <see cref="Sections"/>에 한 줄을 더한다.
    /// 시뮬레이터 설정은 파일만 다루고 연결이나 시험을 시작하지 않는다.
    /// </summary>
    public partial class ConnectionPage : UserControl
    {
        internal const string LinkState="status";
        private readonly string _preferencesPath;
        private readonly SimulatorWorkspacePreferences _preferences;
        private readonly SimulatorWorkspace _plc,_secs;
        private readonly NativeCompatibilityPanel _compatibility;
        private string _lastSettings;

        internal ConnectionPage(string dataFolder,ISimulatorProcessRunner? runner=null)
        {
            InitializeComponent();
            runner??=new SimulatorProcessRunner();
            _preferencesPath=Path.Combine(dataFolder,"simulator-workspaces.json");
            _preferences=SimulatorWorkspacePreferences.Load(_preferencesPath);
            _plc=new(SimulatorKind.Plc,runner);_secs=new(SimulatorKind.Secs,runner);
            _plc.Configure(_preferences.Plc);_secs.Configure(_preferences.Secs);
            _compatibility=new(_plc,_secs);
            Sections=
            new ConnectionSection[] {
                new(LinkState,"연결 상태",null,Links),
                new("plc","PLC 에뮬레이터","mc3e",new SimulatorSettingsView(_plc,Persist,Changed)),
                new("secs","SECS 시뮬레이터","hsms",new SimulatorSettingsView(_secs,Persist,Changed)),
                new("check","호환성 점검",null,_compatibility),
            };
            foreach(var section in Sections)
            {
                // 탭 이름의 굵은 글씨가 안쪽 화면까지 내려가지 않게 한다.
                TextElement.SetFontWeight(section.View,FontWeights.Normal);
                SectionTabs.Items.Add(new TabItem{Header=section.Name,Content=section.View});
            }
            _lastSettings=Sections.First(section=>section.LinkKind is not null).Id;
            Links.SimulatorOf=kind=>SettingsOf(kind)?.Name;
            Links.SimulatorRequested+=kind=>{if(SettingsOf(kind) is { } section)Show(section.Id);};
            Show(LinkState);RefreshSnippet();
        }

        internal IEnumerable<GridLayout> Remember(LayoutStore store)=>Links.Remember(store).Concat(_compatibility.Remember(store));
        internal Action<SimulatorWorkspace,SimulatorWorkspace>? NativeImportRequested {get;set;}
        private void ImportNativeSettings(object sender,RoutedEventArgs e)=>NativeImportRequested?.Invoke(_plc,_secs);
        internal LinkPage Links {get;}=new();
        internal IReadOnlyList<ConnectionSection> Sections {get;}
        /// <summary>통신 종류의 시뮬레이터 설정. TCP처럼 아직 설정 화면이 없는 종류면 null.</summary>
        internal ConnectionSection? SettingsOf(string? kind)=>kind is null?null:Sections.FirstOrDefault(section=>section.LinkKind==kind);
        internal string Current=>Sections[Math.Max(0,SectionTabs.SelectedIndex)].Id;
        internal T View<T>(string id) where T:FrameworkElement=>(T)Sections.Single(section=>section.Id==id).View;

        /// <summary>고치고 저장하지 않은 설정의 이름. 없으면 빈 목록.</summary>
        internal IReadOnlyList<string> Unsaved=>Sections.Where(section=>section.View is SimulatorSettingsView{HasUnsavedChanges:true}).Select(section=>section.Name).ToArray();

        // Discard is a close decision, not a mutation: retain drafts until the next project is ready.
        internal bool ResolveUnsaved(UnsavedSettingsChoice choice)
        {
            if(choice==UnsavedSettingsChoice.Cancel)return false;
            if(choice==UnsavedSettingsChoice.Discard)return true;
            if(choice!=UnsavedSettingsChoice.Save)return false;
            foreach(var view in Sections.Select(s=>s.View).OfType<SimulatorSettingsView>().Where(v=>v.HasUnsavedChanges))
                if(!view.SaveForSwitch())return false;
            return true;
        }

        /// <summary>모르는 이름이면 연결 상태를 보인다. 예전 판이나 새 판에서 기억한 이름일 수 있다.</summary>
        internal void Show(string? id)
        {
            int index=Sections.ToList().FindIndex(section=>section.Id==id);
            SectionTabs.SelectedIndex=Math.Max(0,index);
        }
        /// <summary>마지막에 본 시뮬레이터 설정을 다시 보인다.</summary>
        internal void ShowSettings()=>Show(_lastSettings);

        private void SectionChanged(object sender,SelectionChangedEventArgs e)
        {
            // 안쪽 표에서 줄을 고를 때도 같은 이벤트가 올라온다.
            if(!ReferenceEquals(e.OriginalSource,SectionTabs)||Sections is null)return;
            bool settings=Current!=LinkState;
            if(settings)_lastSettings=Current;
            CoderPanel.Visibility=settings?Visibility.Visible:Visibility.Collapsed;
        }
        /// <summary>설정 파일의 내용이나 경로가 바뀌면 지난 점검 결과를 지우고, 저장하지 않은 구역을 탭 이름에 표시한다.</summary>
        private void Changed()
        {
            _compatibility.Invalidate();
            for(int index=0;index<SectionTabs.Items.Count;index++)
            {
                bool dirty=Sections[index].View is SimulatorSettingsView{HasUnsavedChanges:true};
                var tab=(TabItem)SectionTabs.Items[index];
                tab.Header=Sections[index].Name+(dirty?" *":"");
                AutomationProperties.SetName(tab,Sections[index].Name+(dirty?", 저장하지 않은 변경 있음":""));
            }
        }
        private void RefreshSnippet()
        {
            _preferences.Plc=_plc.Paths;_preferences.Secs=_secs.Paths;
            CoderText.Text=_preferences.CoderYaml();
        }
        private string? Persist()
        {
            RefreshSnippet();
            return _preferences.Save(_preferencesPath);
        }
        private void CopyCoder(object sender,RoutedEventArgs e)
        {
            try {Clipboard.SetText(CoderText.Text);}
            catch(System.Runtime.InteropServices.ExternalException){BenchDialogs.ClipboardBusy(Window.GetWindow(this));}
        }
    }
}
