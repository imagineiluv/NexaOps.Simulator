using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    /// <summary>Explicit local catalog import, preview and new profile copy. Never starts links.</summary>
    internal sealed class NativeSettingsImportWindow:Window
    {
        private readonly BenchViewModel _model;
        private readonly ProfileSource _source;
        private readonly TestMode _mode;
        private readonly SimulatorWorkspace _plcWorkspace,_secsWorkspace;
        private readonly ComboBox _protocol=new(){ItemsSource=new[]{"PLC MAP","SECS SMD"},SelectedIndex=0,MinWidth=110};
        private readonly ComboBox _device=new(){MinWidth=120},_link=new(){MinWidth=140,DisplayMemberPath="Name"};
        private readonly ComboBox _relationship=new(){ItemsSource=new[]{"원본 장치 대체 (같은 역할)","원본 장치에 연결 (반대 역할)"},SelectedIndex=0};
        private readonly CheckBox _applyTransport=new(){Content="YAML 연결 설정 포함",IsChecked=true,VerticalAlignment=VerticalAlignment.Center};
        private readonly TextBox _yamlPath=new(){IsReadOnly=true},_definitionPath=new(){IsReadOnly=true},_ioPath=new(){IsReadOnly=true};
        private readonly TextBox _host=new(){MinWidth=150},_port=new(){Width=75},_filter=new(){MinWidth=140};
        private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,5,3,3)};
        private readonly TextBox _preview=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,Height=91,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        private readonly DataGrid _rows=new(){IsReadOnly=true,AutoGenerateColumns=false,SelectionMode=DataGridSelectionMode.Extended,SelectionUnit=DataGridSelectionUnit.FullRow,
            CanUserAddRows=false,CanUserDeleteRows=false,EnableRowVirtualization=true,EnableColumnVirtualization=true,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        private readonly ButtonWidget _save,_canonicalSave;
        private readonly TextBox _canonicalDevice=new(){MinWidth=120};
        private CanonicalMapDraft? _canonical; private readonly FrameworkElement _ioRow;
        private NativeSourceSnapshot? _yaml,_definition,_io;
        private NativeConfigInspection? _settings;
        private NativeCatalog? _catalog;
        private ProfileDraft? _draft;
        private bool _filling;
        private bool Plc=>_protocol.SelectedIndex==0;
        internal string? SavedPath{get;private set;}
        internal string ModeId=>_mode.Id;
        internal DataGrid CatalogGrid=>_rows;
        internal TextBox Search=>_filter;
        internal ButtonWidget PreviewButton{get;}
        internal ButtonWidget CopyCatalogButton{get;}
        internal ButtonWidget AliasButton{get;}
        internal Action<string> WriteClipboard{get;set;}=Clipboard.SetText;
        internal string PreviewText=>_preview.Text;
        internal ButtonWidget SaveButton=>_save;
        internal ButtonWidget CanonicalPreviewButton{get;}
        internal ButtonWidget CanonicalSaveButton=>_canonicalSave;
        internal ProfileDraft? PreviewDraft=>_draft;
        internal string ImportStatus=>_status.Text;
        internal NativeSettingsImportWindow(BenchViewModel model,ProfileSource source,TestMode mode,SimulatorWorkspace plc,SimulatorWorkspace secs)
        {
            (_model,_source,_mode,_plcWorkspace,_secsWorkspace)=(model,source,mode,plc,secs);
            Title="PLC MAP / SECS SMD 가져오기";Width=1050;Height=770;MinWidth=710;MinHeight=610;BenchDialogs.Dress(this);
            var root=new DockPanel{Margin=new Thickness(12)};
            var top=new StackPanel();
            top.Children.Add(BenchDialogs.Muted("현재 프로필과 시험 방식에 원본 정의를 적용한 새 복사본을 만듭니다. 원본 파일, 기존 연결 및 실행 결과는 변경하지 않습니다."));
            var line=new WrapPanel();
            line.Children.Add(Field("종류",_protocol));line.Children.Add(Field("프로필 연결",_link));line.Children.Add(Field("원본 기준 역할",_relationship));line.Children.Add(_applyTransport);
            top.Children.Add(line);
            top.Children.Add(PathRow("원본 YAML",_yamlPath,()=>BrowseYaml(),()=>ReadYaml()));
            var deviceLine=new DockPanel();
            var choose=BenchDialogs.Button("설정 불러오기",Icons.Refresh,LoadNative);DockPanel.SetDock(choose,Dock.Right);deviceLine.Children.Add(choose);deviceLine.Children.Add(_device);
            top.Children.Add(Field("장치 / 링크",deviceLine));
            top.Children.Add(PathRow("MAP / SMD",_definitionPath,()=>BrowseDefinition(),null));
            _ioRow=PathRow("IOConfig (PLC 선택)",_ioPath,()=>BrowseIo(),null);top.Children.Add(_ioRow);
            var transport=new WrapPanel();transport.Children.Add(Field("적용 주소",_host));transport.Children.Add(Field("포트",_port));
            transport.Children.Add(Field("MAP 장치 식별자",_canonicalDevice));
            transport.Children.Add(BenchDialogs.Button("정의 읽기 / 다시 읽기",Icons.Refresh,ReadCatalog));top.Children.Add(transport);
            var filterBar=new DockPanel{Margin=new Thickness(0,4,0,4)};
            var all=BenchDialogs.Button("실행 가능 항목만 선택",null,()=>{_rows.SelectedItems.Clear();foreach(var row in _rows.Items.OfType<NativeCatalogRow>().Where(r=>r.CanImport).Take(5000))_rows.SelectedItems.Add(row);});
            AliasButton=BenchDialogs.Button("선택 항목 읽기 전용 별칭 설정/해제",null,ToggleAliases);
            DockPanel.SetDock(AliasButton,Dock.Right);filterBar.Children.Add(AliasButton);
            CopyCatalogButton=BenchDialogs.Button("전체 카탈로그 복사",Icons.Copy,CopyCatalog);
            DockPanel.SetDock(CopyCatalogButton,Dock.Right);filterBar.Children.Add(CopyCatalogButton);
            DockPanel.SetDock(all,Dock.Right);filterBar.Children.Add(all);filterBar.Children.Add(Field("태그 / 메시지 검색",_filter));top.Children.Add(filterBar);
            DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            var bottom=new StackPanel();bottom.Children.Add(_status);bottom.Children.Add(_preview);
            _save=BenchDialogs.Button("복사 저장 후 사용",Icons.Save,Save,ButtonVariant.Primary);_save.IsEnabled=false;
            var cancel=BenchDialogs.Button("취소");cancel.IsCancel=true;
            PreviewButton=BenchDialogs.Button("적용 미리보기",BenchIcons.Checklist,Preview);
            CanonicalPreviewButton=BenchDialogs.Button("MAP 단일 참조 미리보기",BenchIcons.Checklist,CanonicalPreview);
            _canonicalSave=BenchDialogs.Button("MAP 참조 사본 저장",Icons.Save,CanonicalSave,ButtonVariant.Primary);_canonicalSave.IsEnabled=false;
            var nativeActions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
            nativeActions.Children.Add(CanonicalPreviewButton);nativeActions.Children.Add(_canonicalSave);bottom.Children.Add(nativeActions);
            bottom.Children.Add(BenchDialogs.Footer(cancel,PreviewButton,_save));
            DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            foreach(var (header,property,width) in new[]{("이름",nameof(NativeCatalogRow.Name),240),("주소 / SxFy",nameof(NativeCatalogRow.Address),110),("타입 / 방향",nameof(NativeCatalogRow.Type),130),("구조 / 설명",nameof(NativeCatalogRow.Detail),250),("지원",nameof(NativeCatalogRow.Support),185)})
                _rows.Columns.Add(new DataGridTextColumn{Header=header,Binding=new Binding(property),Width=width});
            TableMemory.Follow(this,_rows,"ImportCatalog");
            AutomationProperties.SetName(_rows,"원본 정의 목록");
            root.Children.Add(_rows);Content=root;
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Find,(_,_)=>{_filter.Focus();_filter.SelectAll();},(_,e)=>e.CanExecute=_filter.IsEnabled));
            InputBindings.Add(new KeyBinding(ApplicationCommands.Find,Key.F,ModifierKeys.Control));
            _protocol.SelectedIndex=model.SelectedLink?.Item.Setup.Link.Kind=="hsms"?1:0; _protocol.SelectionChanged+=(_,_)=>SwitchProtocol();
            _device.SelectionChanged+=(_,_)=>{if(!_filling)LoadNative();};
            _link.SelectionChanged+=(_,_)=>{if(!_filling){SuggestRelationship();Invalidate();}};
            _relationship.SelectionChanged+=(_,_)=>Invalidate();
            _applyTransport.Checked+=(_,_)=>Invalidate();_applyTransport.Unchecked+=(_,_)=>Invalidate();
            _host.TextChanged+=(_,_)=>Invalidate();_port.TextChanged+=(_,_)=>Invalidate();
            _canonicalDevice.TextChanged+=(_,_)=>Invalidate();
            _filter.TextChanged+=(_,_)=>Filter();_rows.SelectionChanged+=(_,_)=>Invalidate();
            SwitchProtocol();
        }
        private static FrameworkElement Field(string label,FrameworkElement input)
        {
            AutomationProperties.SetName(input,label);
            return new FormFieldWidget{Label=label,LabelWidth=110,Content=input,Margin=new Thickness(3,0,7,4)};
        }
        private FrameworkElement PathRow(string label,TextBox box,Action browse,Action? read)
        {
            var row=new DockPanel();
            var pick=BenchDialogs.Button("파일 선택",Icons.FolderOpen,browse);DockPanel.SetDock(pick,Dock.Right);row.Children.Add(pick);
            if(read is not null){var again=BenchDialogs.Button("읽기",Icons.Refresh,read);DockPanel.SetDock(again,Dock.Right);row.Children.Add(again);}
            row.Children.Add(box);return Field(label,row);
        }
        private void Invalidate(){_draft=null;_canonical=null;_save.IsEnabled=false;_canonicalSave.IsEnabled=false;_preview.Clear();}
        private void ClearCatalog(){_catalog=null;_definition=null;_io=null;_rows.ItemsSource=null;Invalidate();}
        private void SwitchProtocol()
        {
            _filling=true;
            try
            {
                _yaml=null;_settings=null;_device.ItemsSource=null;_definitionPath.Clear();_ioPath.Clear();_host.Clear();_port.Clear();
                _ioRow.Visibility=Plc?Visibility.Visible:Visibility.Collapsed;
                CanonicalPreviewButton.Visibility=_canonicalSave.Visibility=Plc?Visibility.Visible:Visibility.Collapsed;
                AliasButton.Visibility=Plc?Visibility.Visible:Visibility.Collapsed;
                _link.ItemsSource=_model.Links.Where(r=>r.Item.Setup.Link.Kind==(Plc?"mc3e":"hsms")&&r.Item.Setup.Role!=LinkRole.None).ToArray();
                if(_model.SelectedLink is { } selected&&_link.Items.Contains(selected))_link.SelectedItem=selected;else _link.SelectedIndex=_link.Items.Count==1?0:-1;
                _yamlPath.Text=(Plc?_plcWorkspace:_secsWorkspace).Paths.YamlPath;
                _applyTransport.IsChecked=!string.IsNullOrWhiteSpace(_yamlPath.Text);
                ClearCatalog();
            }
            finally{_filling=false;}
            if(_yamlPath.Text.Length>0)ReadYaml();else LoadDefaultCatalog();
        }
        private string? Pick(string title,string filter,string prior)
        {
            var dialog=new OpenFileDialog{Title=title,Filter=filter,CheckFileExists=true};
            if(!string.IsNullOrWhiteSpace(prior)&&System.IO.Path.IsPathRooted(prior))dialog.InitialDirectory=System.IO.Path.GetDirectoryName(prior);
            return dialog.ShowDialog(this)==true?dialog.FileName:null;
        }
        private void BrowseYaml()
        {if(Pick("원본 YAML 선택","YAML (*.yaml;*.yml)|*.yaml;*.yml",_yamlPath.Text) is string path){_yamlPath.Text=path;ReadYaml();}}
        private void BrowseDefinition()
        {
            if(Pick("원본 정의 선택",Plc?"MAP (*.xml)|*.xml":"SMD (*.smd;*.xml)|*.smd;*.xml",_definitionPath.Text) is string path)
            {ReadDefinitionFile(path);}
        }
        internal bool ReadDefinitionFile(string path)
        {
            _definitionPath.Text=path;ClearCatalog();ReadCatalog();
            return _catalog is not null;
        }
        private void CopyCatalog()
        {
            if(_catalog is not { } catalog)return;
            if(_definition is not { } source||!source.Current()){_status.Text="MAP/SMD 원본이 변경되었습니다. 다시 읽으세요.";return;}
            var text=CsvText.Build(new[]{"이름","주소 / SxFy","타입 / 방향","세부 / 원본","실행 지원"},
                catalog.Rows.Select(row=>new[]{row.Name,row.Address,row.Type,row.Detail,row.Support}));
            try{WriteClipboard(text);_status.Text=$"원본 카탈로그 {catalog.Rows.Count}개 복사 완료 (참고 전용 항목 포함).";}
            catch(System.Runtime.InteropServices.ExternalException){_status.Text="클립보드가 사용 중입니다. 다시 시도하세요.";}
        }
        private void BrowseIo()
        {if(Plc&&Pick("IOConfig 선택","IOConfig (*.json)|*.json",_ioPath.Text) is string path){_ioPath.Text=path;ClearCatalog();ReadCatalog();}}
        private void ReadYaml()
        {
            _yaml=null;_settings=null;_applyTransport.IsChecked=true;ClearCatalog();_definitionPath.Clear();_ioPath.Clear();_host.Clear();_port.Clear();
            _filling=true;_device.ItemsSource=null;
            try
            {
                var workspace=Plc?_plcWorkspace:_secsWorkspace;
                if(workspace.IsDirty&&StringComparer.OrdinalIgnoreCase.Equals(workspace.Paths.YamlPath,_yamlPath.Text))
                    throw new InvalidDataException("설정 탭에서 변경한 YAML을 먼저 저장하거나 다시 읽으세요.");
                var snapshot=NativeSourceSnapshot.Read(_yamlPath.Text,".yaml",".yml");
                var names=NativeSimulatorConfigInspector.SourceNames(snapshot.Content,Plc);
                if(names.Count==0)throw new InvalidDataException("장치/링크 이름을 읽을 수 없습니다. YAML 형식 또는 중복을 확인하세요.");
                _yaml=snapshot;_device.ItemsSource=names;_device.SelectedIndex=names.Count==1?0:-1;
                if(!Plc&&names.Contains(_secsWorkspace.Paths.LinkName))_device.SelectedItem=_secsWorkspace.Paths.LinkName;
                _status.Text="목록에서 원본 장치/링크를 선택하세요.";
            }
            catch(Exception ex) when(Expected(ex)){_status.Text="YAML을 읽지 못했습니다. "+Safe(ex);}
            finally{_filling=false;}
            if(_device.SelectedItem is string)LoadNative();
        }
        private void LoadNative()
        {
            _settings=null;ClearCatalog();_definitionPath.Clear();_ioPath.Clear();_host.Clear();_port.Clear();
            try
            {
                if(_yaml is null||!_yaml.Current()||_device.SelectedItem is not string name)throw new InvalidDataException("YAML을 다시 읽고 원본 장치를 선택하세요.");
                var inspection=NativeSimulatorConfigInspector.InspectSingle(_yaml.Content,Plc,name);
                if(inspection.Diagnostics.Any(d=>d.Severity!=NativeConfigSeverity.Warning))
                    throw new InvalidDataException("선택한 연결 설정을 사용할 수 없습니다: "+string.Join(", ",inspection.Diagnostics.Where(d=>d.Severity!=NativeConfigSeverity.Warning).Select(d=>d.Code)));
                _settings=inspection;
                if(Plc&&inspection.Plc is { } plc)
                {
                    _definitionPath.Text=NativeSourceSnapshot.Resolve(_yaml.Path,plc.MapFile);
                    _ioPath.Text=NativeSourceSnapshot.Resolve(_yaml.Path,plc.IoConfigFile);
                    _host.Text=plc.Address;_port.Text=plc.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                else if(!Plc&&inspection.Hsms is { } secs)
                {
                    _definitionPath.Text=NativeSourceSnapshot.Resolve(_yaml.Path,secs.SmdFile);_host.Text=secs.Address;_port.Text=secs.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                else throw new InvalidDataException("해당 연결을 읽을 수 없습니다.");
                SuggestRelationship();
                _status.Text="정의 파일 위치를 확인한 후 정의 읽기를 누르세요. 자동 응답과 설비 실행 설정은 가져오지 않습니다.";
                if(_definitionPath.Text.Length>0)ReadCatalog();else LoadDefaultCatalog();
            }
            catch(Exception ex) when(Expected(ex)){_status.Text=Safe(ex);}
        }
        private void SuggestRelationship()
        {
            if(_settings is null||_link.SelectedItem is not LinkRow link)return;
            LinkRole native=Plc?_settings.Plc?.Role??LinkRole.None:_settings.Hsms?.Role??LinkRole.None;
            _relationship.SelectedIndex=link.Item.Setup.Role==native?0:1;
            if(_relationship.SelectedIndex==1&&link.Item.Setup.Role==LinkRole.Dial&&_host.Text=="0.0.0.0")_host.Text=LinkSetup.ThisComputer;
        }
        private void LoadDefaultCatalog()
        {
            try
            {
                if(_link.SelectedItem is not LinkRow row)return;
                var definition=_model.NativeDefinitions(row).Ensure();
                _definitionPath.Text=definition.Path;ReadCatalog();
                if(definition.Generated&&_catalog is not null)_status.Text="기본 합성 예제입니다. 실제 설비 주소로 자동 적용되지 않습니다. "+_status.Text;
            }
            catch(Exception error) when(Expected(error)){_catalog=null;_status.Text="MAP/SMD 오류: "+Safe(error);}
        }
        private void ReadCatalog()
        {
            ClearCatalog();
            try
            {
                if(_yaml is not null&&!_yaml.Current())throw new InvalidDataException("YAML이 변경되었습니다. 먼저 다시 읽으세요.");
                _definition=Plc?NativeSourceSnapshot.Read(_definitionPath.Text,".xml"):NativeSourceSnapshot.Read(_definitionPath.Text,".smd",".xml");
                if(Plc&&!string.IsNullOrWhiteSpace(_ioPath.Text))_io=NativeSourceSnapshot.Read(_ioPath.Text,".json");
                _catalog=Plc?NativeSettingsCatalog.Plc(_definition.Content,_io?.Content,_settings?.Plc?.IoDriverName):NativeSettingsCatalog.Secs(_definition.Content);
                Filter();_status.Text=$"전체 {_catalog.Rows.Count}개 / 실행 가능 {_catalog.Rows.Count(r=>r.CanImport)}개 / 참고 전용 {_catalog.Rows.Count(r=>!r.CanImport)}개. "+(_catalog.Warnings.Count>0?$"원본 경고 {_catalog.Warnings.Count}개 (일부 손상/중복은 제외). ":"")+"필요한 항목을 선택하세요.";
                if(_catalog.Warnings.Count>0)_status.ToolTip=string.Join("\n",_catalog.Warnings.Take(20));else _status.ToolTip=null;
            }
            catch(Exception ex) when(Expected(ex)){_catalog=null;_status.Text="정의 파일 읽기 실패: "+Safe(ex);}
        }
        private void Filter()
        {
            Invalidate();
            string q=_filter.Text.Trim();
            _rows.ItemsSource=_catalog?.Rows.Where(r=>q.Length==0||r.Name.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0||r.Address.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0||r.Type.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0||r.Detail.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
        }
        private void ToggleAliases()
        {
            if(!Plc||_catalog is not { } catalog)return;
            if(!Fresh()){Invalidate();_status.Text="Source revision changed. Reload before marking aliases.";return;}
            var chosen=_rows.SelectedItems.OfType<NativeCatalogRow>().ToArray();
            if(chosen.Length==0||chosen.Any(row=>(!row.CanImport&&!row.DuplicateAddress)||row.PlcItemJson is null))
            { _status.Text="읽기 전용 별칭은 선택한 PLC 데이터 항목에만 설정할 수 있습니다."; return; }
            bool readOnly=!chosen.All(row=>row.ReadOnlyAlias);
            var replacements=new Dictionary<NativeCatalogRow,NativeCatalogRow>();
            foreach(var row in chosen)
            {
                var definition=System.Text.Json.Nodes.JsonNode.Parse(row.PlcItemJson!)!.AsObject();
                if(readOnly)definition["readOnly"]=true;else definition.Remove("readOnly");
                replacements[row]=row with{ReadOnlyAlias=readOnly,PlcItemJson=definition.ToJsonString()};
            }
            var rows=catalog.Rows.Select(row=>replacements.TryGetValue(row,out var next)?next:row).ToArray();
            // Keep ambiguous writable duplicates reference-only until the user
            // explicitly assigns every other entry as a read-only alias.
            var owners=rows.Where(row=>row.DuplicateAddress&&!row.ReadOnlyAlias).GroupBy(row=>row.Address)
                .ToDictionary(group=>group.Key,group=>group.Count());
            for(int i=0;i<rows.Length;i++)
            {
                var row=rows[i];if(!row.DuplicateAddress)continue;
                bool allowed=row.ReadOnlyAlias||owners.TryGetValue(row.Address,out int count)&&count==1;
                rows[i]=row with{CanImport=allowed,ReferenceReason=allowed?null:"중복 주소: 읽기 전용 별칭 설정 필요"};
            }
            var selectedKeys=chosen.Select(row=>(row.Name,row.Address)).ToHashSet();
            _catalog=catalog with{Rows=rows};
            Filter();
            foreach(var row in _rows.Items.OfType<NativeCatalogRow>().Where(row=>selectedKeys.Contains((row.Name,row.Address))))_rows.SelectedItems.Add(row);
            _status.Text=readOnly?"읽기 전용 별칭을 명시적으로 설정했습니다. 값 쓰기는 실행 전에 차단됩니다.":"선택한 별칭의 읽기 전용 설정을 해제했습니다. 주소 중복은 미리보기에서 검사합니다.";
        }
        private bool Fresh()
        {
            if(!_model.CanEditProfile||_model.Profile!=_source||_model.Mode!=_mode)return false;
            try
            {
                if(File.ReadAllText(_source.Path)!=_source.Profile.Written)return false;
                var workspace=Plc?_plcWorkspace:_secsWorkspace;
                if(workspace.IsDirty&&StringComparer.OrdinalIgnoreCase.Equals(workspace.Paths.YamlPath,_yamlPath.Text))return false;
                return (_yaml?.Current()??true)&&(_definition?.Current()??true)&&(_io?.Current()??true);
            }
            catch(Exception ex) when(Expected(ex)){return false;}
        }
        private void Preview()
        {
            Invalidate();
            try
            {
                if(!Fresh())throw new InvalidDataException("프로필/파일이 변경되었거나 연결 중입니다. 종료 후 다시 읽으세요.");
                if(_link.SelectedItem is not LinkRow link)throw new InvalidDataException("대상 프로필 연결을 선택하세요.");
                if(_applyTransport.IsChecked==true&&_settings is null)throw new InvalidDataException("유효한 원본 YAML 장치 설정을 선택하거나 연결 설정 포함을 해제하세요.");
                var chosen=_rows.SelectedItems.OfType<NativeCatalogRow>().ToArray();
                var references=Plc?chosen.Where(row=>!row.CanImport).ToArray():Array.Empty<NativeCatalogRow>();
                var selected=Plc?chosen.Where(row=>row.CanImport).ToArray():chosen;
                if(_catalog is null&&_definitionPath.Text.Length>0)throw new InvalidDataException("정의 파일을 정상적으로 읽어야 합니다.");
                if(Plc&&selected.Length==0&&_applyTransport.IsChecked!=true)
                {
                    if(_catalog is null)throw new InvalidDataException("MAP 파일을 먼저 정상적으로 읽으세요.");
                    _status.Text=$"참고 전용 MAP 조회: 가져오기 가능 항목 0개 / 선택된 참고 전용 {references.Length}개. 원본은 열렸습니다. 현재 프로필 실행 신호에는 추가할 수 없습니다. 전체 카탈로그 복사를 사용하세요.";
                    return;
                }

                _draft=NativeSettingsDraft.Build(_source.Profile,_mode,new(link.Item.Setup.Link.Id,Plc,_relationship.SelectedIndex==0,_host.Text.Trim(),_port.Text.Trim(),_applyTransport.IsChecked==true?_settings:null,selected));
                // Local provenance only, no absolute paths or confidential values in metadata.
                _draft.Change(()=>
                {
                    var changedLink=_draft.Root["links"]!.AsArray().Single(n=>(string?)n!["id"]==link.Item.Setup.Link.Id)!;
                    string before=(string?)changedLink["note"]??"";
                    string provenance=string.Join("; ",new[]{_yaml,_definition,_io}.Where(s=>s is not null).Select(s=>Path.GetFileName(s!.Path)+" SHA256 "+s.Hash));
                    if(provenance.Length>0)changedLink["note"]=(before.Length>0?before+"\n":"")+"MAP/SMD import: "+provenance;
                });
                var validated=ProfileFile.Read(_draft.Written).Profile??throw new InvalidDataException("프로필 검증 실패");
                var effective=LinkSetup.For(validated,validated.Modes.Single(m=>m.Id==_mode.Id)).Single(s=>s.Link.Id==link.Item.Setup.Link.Id);
                string applied="실제 연결: "+effective.Address+" / "+(effective.Role==LinkRole.Listen?"Passive / Listen":"Active / Dial")+
                    (Plc?"": " / "+effective.ValueOf(LinkOptionNames.SecsRole)+" / "+string.Join(", ",effective.Options.Where(o=>o.Name!=LinkOptionNames.SecsRole).Select(o=>o.Name+" "+o.Value)));
                _preview.Text=applied+"\n"+$"새 프로필: {_source.Profile.Name} (MAP/SMD)\n시험 방식: {_mode.Name} / 연결: {link.Name}\n"+(_applyTransport.IsChecked==true?$"주소: {_host.Text}:{_port.Text} / {_relationship.Text}\n":"기존 기본 주소 유지\n")+$"선택 정의 {selected.Length}개. 기존 시나리오·원본 보존. 기존 로컬 주소 재정의는 복사하지 않습니다. 실제 연결/실행은 별도로 수행하세요.";
                if(Plc)
                {
                    int bitCount=selected.Count(row=>row.PlcItemJson is null),typedCount=selected.Length-bitCount;
                    string typed=string.Join("\n",selected.Where(row=>row.PlcItemJson is not null).Take(50).Select(row=>$"{row.Name} / {row.Address} / {row.Type}"+(row.ReadOnlyAlias?" / 읽기 전용 별칭":"")));
                    string excluded=string.Join("\n",references.Take(50).Select(row=>$"{row.Name} / {row.Address} / {row.Type} / {row.Support}"));
                    _preview.Text+=$"\n비트 신호 {bitCount}개 / PLC 데이터 {typedCount}개 / 참고 전용 {references.Length}개.";
                    if(typed.Length>0)_preview.Text+="\n"+typed+(typedCount>50?"\n(추가 항목은 전체 카탈로그 참조)":"")+
                        "\n워크플로우 편집기에서 PLC 데이터 단계를 추가하고 정확한 값을 지정하세요. 워드 비트 쓰기는 수신/서버 모드에서만 가능합니다.";
                    if(excluded.Length>0)_preview.Text+="\n참고 전용 항목 (실행되지 않음):\n"+excluded+(references.Length>50?"\n(추가 참고 항목은 전체 카탈로그 참조)":"");
                    _status.Text=$"미리보기 완료: 비트 신호 {bitCount}개, PLC 데이터 {typedCount}개, 참고 전용 {references.Length}개. 원본은 유지됩니다.";
                }
                else _status.Text="미리보기 검증 완료. 저장 위치를 선택하세요.";
                _save.IsEnabled=true;
            }
            catch(Exception ex) when(Expected(ex)){_status.Text=Safe(ex);}
        }
        private NativeMapBindingSource CanonicalSource(string linkId,string device)
        {
            if(_definition is not { } definition)throw new InvalidDataException("원본 MAP XML을 선택하고 읽으세요.");
            var row=_link.SelectedItem as LinkRow??throw new InvalidDataException("PLC 링크를 선택하세요.");
            if(StringComparer.OrdinalIgnoreCase.Equals(definition.Path,_model.NativeDefinitions(row).DefaultPath))
                throw new InvalidDataException("생성된 기본 MAP은 사용할 수 없습니다. 원본 MAP을 직접 선택하세요.");
            return new NativeMapBindingSource(linkId,device,Path.GetFileName(definition.Path),NativeImportFileReader.ReadRaw(definition.Path,".xml"));
        }
        private void CanonicalPreview()
        {
            Invalidate();
            try
            {
                if(!Plc||!Fresh()||_catalog is not { } catalog||_link.SelectedItem is not LinkRow link)
                    throw new InvalidDataException("PLC 원본 MAP과 현재 프로필을 다시 읽으세요.");
                string device=_canonicalDevice.Text.Trim();
                if(device.Length==0)
                {
                    device=_device.SelectedItem as string??link.Item.Setup.Link.Id;
                    _canonicalDevice.Text=device;
                }
                var source=CanonicalSource(link.Item.Setup.Link.Id,device);
                var chosen=_rows.SelectedItems.OfType<NativeCatalogRow>().ToArray();
                var draft=CanonicalMapMigration.Build(_source.Profile,link.Item.Setup.Link.Id,source,catalog,chosen);
                _canonical=draft;_canonicalSave.IsEnabled=true;
                var fields=draft.Profile.NativeMapBindings!.Fields;
                string rows=string.Join("\n",fields.Take(80).Select(f=>$"{f.Alias} → {f.Block}.{f.Item} / {f.Address} / {f.Representation} × {f.Points}"+(f.ReadOnly?" / 읽기 전용":"")));
                var aliases=fields.Select(f=>f.Alias).ToHashSet(StringComparer.Ordinal);
                var affected=draft.Profile.Scenarios.Where(s=>s.Steps.Any(step=>step.Signal is string sig&&aliases.Contains(sig)||step.PlcItem is string item&&aliases.Contains(item)||step.See?.Signals.Any(aliases.Contains)==true)||s.Wave?.Any(aliases.Contains)==true).Select(s=>s.Id).ToArray();
                _preview.Text=$"원본 MAP: {source.MapIdentity} / 장치: {source.DeviceId}\n주소·타입·크기는 MAP에서만 관리합니다. 기존 연결 주소는 그대로 유지합니다. 같은 폴더에 새 JSON을 저장하세요.\n{rows}"+(fields.Count>80?"\n추가 항목 있음":"")+$"\n영향 시나리오: {string.Join(", ",affected)} / 미실행 · 재검토 필요";
                _status.Text=$"단일 MAP 참조 {fields.Count}개 검증 완료. 원본과 기존 프로필은 변경하지 않습니다.";
            }
            catch(Exception ex) when(Expected(ex)){_canonical=null;_canonicalSave.IsEnabled=false;_status.Text=Safe(ex);}
        }
        private bool CanonicalFresh(CanonicalMapDraft draft)
        {
            if(!Fresh()||_link.SelectedItem is not LinkRow row)return false;
            try{return draft.Profile.NativeMapBindings!.IsCurrent(new[]{CanonicalSource(row.Item.Setup.Link.Id,_canonicalDevice.Text.Trim())});}
            catch(Exception ex) when(Expected(ex)){return false;}
        }
        private void CanonicalSave()
        {
            if(_canonical is null||!CanonicalFresh(_canonical)){Invalidate();_status.Text="MAP이 변경되었습니다. 다시 미리보기 하세요.";return;}
            var picker=new SaveFileDialog{Title="MAP 참조 전용 프로필 사본 저장",Filter="JSON (*.json)|*.json",FileName="native-map-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".json",
                InitialDirectory=Path.GetDirectoryName(_definition!.Path),AddExtension=true,OverwritePrompt=false};
            if(picker.ShowDialog(this)==true&&SaveCanonicalTo(picker.FileName))DialogResult=true;
        }
        internal bool SaveCanonicalTo(string path)
        {
            if(_canonical is not { } draft||!CanonicalFresh(draft)){Invalidate();_status.Text="Canonical MAP preview is stale.";return false;}
            try
            {
                path=Path.GetFullPath(path);
                if(!string.Equals(Path.GetDirectoryName(path),Path.GetDirectoryName(Path.GetFullPath(_definition!.Path)),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("원본 MAP과 같은 폴더에 저장해야 합니다. MAP 사본을 만들지 않습니다.");
                var workspace=new ProfileEditWorkspace(null,draft.Draft.Written,_model.ProfileFolder,Path.Combine(_model.DataFolder,"native-import-drafts"));
                if(workspace.IsBundled(path)||File.Exists(path)||SimulatorWorkspace.LocalFolder(Path.GetDirectoryName(path)!) is not null)
                    throw new InvalidDataException("새로운 로컬 JSON 이름을 선택하세요.");
                PreserveNativeReferences(draft.Profile,path);
                if(workspace.SaveNewBound(path,draft.Profile,()=>CanonicalFresh(draft)) is string error)throw new InvalidDataException(error);
                SavedPath=workspace.SavedPath;return true;
            }
            catch(Exception ex) when(Expected(ex)){_status.Text=Safe(ex);return false;}
        }        private void Save()
        {
            if(_draft is null||!Fresh()){Invalidate();_status.Text="원본이 변경되었습니다. 다시 읽고 미리보기 하세요.";return;}
            var dialog=new SaveFileDialog{Title="새 TestBench 프로필 저장",Filter="프로필 (*.json)|*.json",FileName="native-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".json",AddExtension=true,OverwritePrompt=true};
            if(dialog.ShowDialog(this)!=true)return;
            if(SaveTo(dialog.FileName))DialogResult=true;
        }
        internal bool SaveTo(string path)
        {
            if(_draft is null||!Fresh()){Invalidate();_status.Text="원본 변경. 다시 미리보기 하세요.";return false;}
            if(File.Exists(path)){_status.Text="원본이나 기존 파일을 덮어쓰지 않습니다. 새 파일 이름을 선택하세요.";return false;}
            try
            {
                var workspace=new ProfileEditWorkspace(null,_draft.Written,_model.ProfileFolder,Path.Combine(_model.DataFolder,"native-import-drafts"));
                path=Path.GetFullPath(path);
                if(workspace.IsBundled(path)||SimulatorWorkspace.LocalFolder(Path.GetDirectoryName(path)!) is not null)
                { _status.Text="새 프로필은 설치 폴더, 네트워크 경로, 연결 경로에 저장할 수 없습니다.";return false; }
                var validated=ProfileFile.Read(_draft.Written).Profile??throw new InvalidDataException("새 프로필 검증 실패");
                PreserveNativeReferences(validated,path);
                if(!Fresh())throw new InvalidDataException("원본이 변경되었습니다. 다시 읽고 미리보기 하세요.");
                if(workspace.SaveNew(path) is string error){_status.Text=error;return false;}
                SavedPath=workspace.SavedPath;
                return true;
            }
            catch(Exception ex) when(Expected(ex)){_status.Text=Safe(ex);return false;}
        }
        // The source profile and native files stay untouched. Associate their local paths with
        // the copy's new profile ID, so Save As to another folder is not broken by relative paths.
        private void PreserveNativeReferences(Profile profile,string destination)
        {
            foreach(var mode in profile.Modes)
            {
                var originalMode=_source.Profile.Modes.Single(m=>m.Id==mode.Id);
                var originalSetups=LinkSetup.For(_source.Profile,originalMode);
                foreach(var setup in LinkSetup.For(profile,mode).Where(s=>s.Role!=LinkRole.None&&(s.Link.Kind is "mc3e" or "hsms")))
                {
                    if(setup.Link.Kind=="mc3e"&&profile.NativeMapBindings is not null)continue;
                    var target=new NativeDefinitionWorkspace(_model.DataFolder,setup,destination);
                    if(mode.Id==_mode.Id&&_link.SelectedItem is LinkRow selected&&setup.Link.Id==selected.Item.Setup.Link.Id&&_definition is { } chosen)
                    {
                        target.Select(chosen.Path);
                        continue;
                    }
                    var original=originalSetups.Single(s=>s.Link.Id==setup.Link.Id);
                    var prior=new NativeDefinitionWorkspace(_model.DataFolder,original,_source.Path);
                    string effective=prior.EffectivePath;
                    if(!StringComparer.OrdinalIgnoreCase.Equals(effective,prior.DefaultPath))target.Select(effective);
                }
            }
        }
        private static bool Expected(Exception ex)=>ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Xml.XmlException or NexaSimulator.Secs.SmdException or System.Text.Json.JsonException or OverflowException;
        private static string Safe(Exception ex)=>ex is InvalidDataException?ex.Message:"파일 형식, 경로 또는 설정을 확인하세요 ("+ex.GetType().Name+").";
    }
}
