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
