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
            foreach(var option in setup.Options)
            {
                if(option.Name==LinkOptionNames.SecsRole)
                {
                    var roleChoice=new ComboBox{ItemsSource=new[]{"host","equipment"},SelectedItem=option.Value};
                    Add("SECS Host / Equipment",roleChoice);
                    _fields.Add((option.Name,()=>roleChoice.SelectedItem as string??""));
                }
                else Text(option.Name,option.Label,option.Value);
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
