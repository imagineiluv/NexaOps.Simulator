using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    /// <summary>연결 하나의 주소와 옵션을 고치는 창. 칸이 많은 연결에서도 아래 단추는 늘 보인다.</summary>
    internal sealed class LinkSettingsDialog:Window
    {
        private readonly BenchViewModel _model;
        private readonly LinkRow _row;
        private readonly List<(string Field,Func<string> Value)> _fields=new();
        private readonly TextBlock _error=new(){TextWrapping=TextWrapping.Wrap,Visibility=Visibility.Collapsed,Margin=new Thickness(0,6,0,5)};
        internal ButtonWidget SaveButton{get;}
        internal TextBox? CanonicalDetails{get;}
        internal ButtonWidget? CanonicalReloadButton{get;}

        internal LinkSettingsDialog(BenchViewModel model,LinkRow row)
        {
            (_model,_row)=(model,row);
            var setup=row.Item.Setup;
            Title=$"{row.Name} 연결 설정";Width=420;SizeToContent=SizeToContent.Height;MaxHeight=680;ResizeMode=ResizeMode.NoResize;
            BenchDialogs.Dress(this);
            var form=new StackPanel{Margin=new Thickness(0,0,6,0)};
            void Add(string label,Control input)
            {
                AutomationProperties.SetName(input,label);
                var field=new FormFieldWidget{Label=label,Content=input,Margin=new Thickness(0,0,0,8)};
                FormFieldWidget.SetLabelPlacement(field,LabelPlacement.Top);form.Children.Add(field);
            }
            void Text(string key,string label,string value)
            {
                var input=new TextBox{Text=value};Add(label,input);_fields.Add((key,()=>input.Text));
            }
            Text(LinkSetup.HostField,"주소",setup.Host);
            Text(LinkSetup.PortField,"포트",setup.Port);
            bool native=setup.Link.Kind is "mc3e" or "hsms";
            var advanced=new StackPanel();
            foreach(var option in setup.Options)
            {
                if(option.Name==LinkOptionNames.SecsRole)
                {
                    var roleChoice=new ComboBox{ItemsSource=new[]{"host","equipment"},SelectedItem=option.Value};
                    Add("SECS Host / Equipment",roleChoice);
                    _fields.Add((option.Name,()=>roleChoice.SelectedItem as string??""));
                }
                else if(native)
                {
                    var input=new TextBox{Text=option.Value};
                    AutomationProperties.SetName(input,option.Label);
                    var field=new FormFieldWidget{Label=option.Label,Content=input,Margin=new Thickness(0,0,0,8)};
                    FormFieldWidget.SetLabelPlacement(field,LabelPlacement.Top);advanced.Children.Add(field);
                    _fields.Add((option.Name,()=>input.Text));
                }
                else Text(option.Name,option.Label,option.Value);
            }
            if(native)
            {
                var definition=model.NativeDefinitions(row);
                if(definition.IsCanonical)
                {
                    form.Children.Add(BenchDialogs.Heading("PLC MAP 단일 원본 (필수)"));
                    form.Children.Add(BenchDialogs.Muted("원본은 이 프로필과 같은 폴더에 있는 지정 XML입니다. 기본 예제로 대체하거나 다른 MAP으로 덮어쓸 수 없습니다. 파일 경로·리비전은 이 창에서만 확인/선택 복사할 수 있습니다."));
                    CanonicalDetails=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,MinHeight=150,MaxHeight=220,
                        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Text=definition.CanonicalDetailsText()};
                    AutomationProperties.SetName(CanonicalDetails,"PLC MAP 원본 경로 및 현재/승인 리비전");form.Children.Add(CanonicalDetails);
                    var boundActions=new WrapPanel{Margin=new Thickness(0,6,0,6)};
                    boundActions.Children.Add(BenchDialogs.Button("원본 MAP 확인",Icons.FolderOpen,()=>
                    {
                        var pick=new Microsoft.Win32.OpenFileDialog{CheckFileExists=true,Filter="PLC MAP (*.xml)|*.xml",InitialDirectory=System.IO.Path.GetDirectoryName(definition.EffectivePath),FileName=System.IO.Path.GetFileName(definition.EffectivePath)};
                        if(pick.ShowDialog(this)!=true)return;
                        if(!definition.IsCanonicalCompanion(pick.FileName))
                        {
                            _error.Text="다른 MAP은 이 프로필의 원본으로 바꿀 수 없습니다. 지정 원본을 선택하세요.";_error.Visibility=Visibility.Visible;return;
                        }
                        CanonicalDetails.Text=definition.CanonicalDetailsText();_error.Visibility=Visibility.Collapsed;
                    }));
                    boundActions.Children.Add(BenchDialogs.Button("원본 차이 확인",Icons.Refresh,()=>CanonicalDetails.Text=definition.CanonicalDetailsText()));
                    CanonicalReloadButton=BenchDialogs.Button("확인 후 다시 읽기",Icons.Refresh,()=>
                    {
                        // Explicit review only; do not save any edited host/port or auto-connect.
                        if(model.ReloadProfile()){DialogResult=true;return;}
                        CanonicalDetails.Text=definition.CanonicalDetailsText();_error.Text=model.Notice;_error.Visibility=Visibility.Visible;
                    });
                    CanonicalReloadButton.IsEnabled=model.CanReloadProfile;
                    boundActions.Children.Add(CanonicalReloadButton);form.Children.Add(boundActions);
                    form.Children.Add(BenchDialogs.Muted("복구: 연결 끊기 → 지정 원본 MAP 파일 확인/복원 → 원본 차이 확인 → 다시 읽기에서 변경 승인 → 연결. 다른 MAP 원본을 쓰려면 새 참조 프로필을 별도로 구성하고 검증하세요. 지금은 연결·저장하지 않습니다."));
                    form.Children.Add(new Expander{Header="고급 설정 / PLC 옵션",Content=advanced,IsExpanded=false});
                }
                else
                {
                var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
                var summary=BenchDialogs.Muted("MAP/SMD 선택 사항");form.Children.Add(summary);
                void Refresh(bool validate)
                {
                    try
                    {
                        string path=definition.EffectivePath;
                        summary.Text=StringComparer.OrdinalIgnoreCase.Equals(path,definition.DefaultPath)?"MAP/SMD: 기본 예제 자동 생성 / 연결 가능":"MAP/SMD: "+System.IO.Path.GetFileName(path);
                        if(validate)
                        {
                            var result=definition.Ensure();
                            status.Text=(result.Generated?"기본 예제":"선택 / 프로필 파일")+": "+result.Path+" ("+result.Catalog.Rows.Count+"개)";
                        }
                        else status.Text=(StringComparer.OrdinalIgnoreCase.Equals(path,definition.DefaultPath)?"기본 예제 (연결 시 자동 생성)":"선택 / 프로필 파일")+": "+path;
                    }
                    catch(Exception error) when(ExpectedNative(error)){summary.Text="MAP/SMD: 확인 필요";status.Text="MAP/SMD 오류: "+error.Message;}
                }
                void Change(Action action)
                {
                    try{action();Refresh(true);}
                    catch(Exception error) when(ExpectedNative(error)){summary.Text="MAP/SMD: 확인 필요";status.Text="MAP/SMD 오류: "+error.Message;}
                }
                var nativeActions=new WrapPanel();
                nativeActions.Children.Add(BenchDialogs.Button("파일 선택",Icons.FolderOpen,()=>
                {
                    var pick=new Microsoft.Win32.OpenFileDialog{CheckFileExists=true,Filter=setup.Link.Kind=="mc3e"?"PLC MAP (*.xml)|*.xml":"SECS SMD (*.smd;*.xml)|*.smd;*.xml"};
                    if(pick.ShowDialog(this)==true)Change(()=>definition.Select(pick.FileName));
                }));
                nativeActions.Children.Add(BenchDialogs.Button("기본 파일 사용",BenchIcons.Undo,()=>Change(definition.UseDefault)));
                nativeActions.Children.Add(BenchDialogs.Button("다시 읽기",Icons.Refresh,()=>Refresh(true)));
                advanced.Children.Add(BenchDialogs.Muted("MAP/SMD는 워크플로우 편집용입니다. 연결에 파일 선택은 필요 없습니다. 기본 파일은 합성 예제이며 실제 설비 주소를 변경하지 않습니다. 파일 선택은 즉시 저장됩니다."));
                advanced.Children.Add(status);advanced.Children.Add(nativeActions);Refresh(false);
                form.Children.Add(new Expander{Header="고급 설정 / "+(setup.Link.Kind=="mc3e"?"PLC MAP":"SECS SMD")+" (선택)",Content=advanced,IsExpanded=false});
                }
            }
            if(setup.CanLogIn)
            {
                Text(LinkSetup.UserField,"사용자",setup.User);
                var password=new PasswordBox{Password=setup.Password};Add("비밀번호",password);
                _fields.Add((LinkSetup.PasswordField,()=>password.Password));
                var tls=new CheckBox{Content="TLS",IsChecked=setup.UsesTls,Margin=new Thickness(0,2,0,4)};form.Children.Add(tls);
                _fields.Add((LinkSetup.TlsField,()=>tls.IsChecked==true?LinkSetup.On:""));
            }
            var reset=BenchDialogs.Button("기본값",BenchIcons.Undo,Reset);reset.FillMode=WidgetFillMode.Flat;reset.ToolTip="프로필에 적힌 주소와 옵션으로 되돌리기";
            var cancel=BenchDialogs.Button("취소");cancel.IsCancel=true;
            SaveButton=BenchDialogs.Button("저장",Icons.Save,()=>{if(Apply())DialogResult=true;},ButtonVariant.Primary);SaveButton.IsDefault=true;
            var actions=new DockPanel();DockPanel.SetDock(reset,Dock.Left);reset.Margin=new Thickness(0,10,0,0);actions.Children.Add(reset);actions.Children.Add(BenchDialogs.Footer(cancel,SaveButton));
            var root=new DockPanel{Margin=new Thickness(18)};
            DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
            var role=BenchDialogs.Muted(row.Role);DockPanel.SetDock(role,Dock.Top);root.Children.Add(role);
            DockPanel.SetDock(_error,Dock.Bottom);root.Children.Add(_error);
            _error.SetResourceReference(TextBlock.ForegroundProperty,"Nx.Danger");
            AutomationProperties.SetName(_error,"연결 설정 오류");
            root.Children.Add(new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            Content=root;
        }

        private static bool ExpectedNative(Exception error)=>error is System.IO.IOException or UnauthorizedAccessException or ArgumentException or System.IO.InvalidDataException or System.Xml.XmlException or NexaSimulator.Secs.SmdException or OverflowException;
        internal bool Apply()
        {
            bool saved=_model.ApplySettings(_row,_fields.ToDictionary(item=>item.Field,item=>item.Value()));
            _error.Text=saved?"":_model.Notice;_error.Visibility=saved?Visibility.Collapsed:Visibility.Visible;
            return saved;
        }

        private void Reset()
        {
            string detail="프로필에 적힌 주소와 옵션으로 되돌립니다."+(_row.Item.Setup.CanLogIn?" 사용자와 비밀번호도 비웁니다.":"");
            if(BenchDialogs.Ask(this,"기본값으로 되돌리기",detail,"되돌리기",destructive:true)&&_model.ResetSettings(_row))DialogResult=true;
        }
    }
}
