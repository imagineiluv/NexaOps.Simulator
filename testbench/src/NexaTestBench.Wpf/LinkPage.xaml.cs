using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

public partial class LinkPage : UserControl
{
    public LinkPage() => InitializeComponent();
    private BenchViewModel Model => (BenchViewModel)DataContext;
    private void Connect(object sender,RoutedEventArgs e) { if(Model.SelectedLink is { } row) Model.Connect(row); }
    private void Disconnect(object sender,RoutedEventArgs e) { if(Model.SelectedLink is { } row) Model.Disconnect(row); }
    private void ConnectAll(object sender,RoutedEventArgs e)=>Model.ConnectAll();
    private void DisconnectAll(object sender,RoutedEventArgs e)=>Model.DisconnectAll();
    private void SaveLog(object sender,RoutedEventArgs e)
    {
        var dialog=new SaveFileDialog { Filter="CSV (*.csv)|*.csv",FileName="connection-log.csv" };
        if(dialog.ShowDialog(Window.GetWindow(this))!=true) return;
        try { File.WriteAllText(dialog.FileName,"\uFEFF"+CsvText.Build(["시각","연결","내용"],Model.Log.Select(entry=>new[]{entry.At.ToString("O"),entry.Who,entry.Text}))); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { MessageBox.Show(ex.Message,"저장 실패"); }
    }
    private void Edit(object sender,RoutedEventArgs e)
    {
        if(Model.SelectedLink is not { CanEdit:true } row) return;
        var setup=row.Item.Setup;
        var panel=new StackPanel { Margin=new Thickness(16) };
        var window=new Window { Title=$"{row.Name} 연결 설정",Width=420,Height=560,Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var fields=new List<(string Field,Func<string> Value)>();
        void Text(string key,string label,string value)
        {
            panel.Children.Add(new TextBlock { Text=label,Margin=new Thickness(0,6,0,4) });
            var input=new TextBox { Text=value,MinHeight=28 };
            panel.Children.Add(input); fields.Add((key,()=>input.Text));
        }
        Text(LinkSetup.HostField,"주소",setup.Host);
        Text(LinkSetup.PortField,"포트",setup.Port);
        foreach(var option in setup.Options) Text(option.Name,option.Label,option.Value);
        if(setup.CanLogIn)
        {
            Text(LinkSetup.UserField,"사용자",setup.User);
            panel.Children.Add(new TextBlock {Text="비밀번호"});
            var password=new PasswordBox {Password=setup.Password,MinHeight=28}; panel.Children.Add(password);
            fields.Add((LinkSetup.PasswordField,()=>password.Password));
            var tls=new CheckBox {Content="TLS",IsChecked=setup.UsesTls,Margin=new Thickness(0,8,0,0)};panel.Children.Add(tls);
            fields.Add((LinkSetup.TlsField,()=>tls.IsChecked==true?LinkSetup.On:""));
        }
        var buttons=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,16,0,0)};
        var save=new Button {Content="저장",IsDefault=true};
        save.Click+=(_,_)=>{if(Model.ApplySettings(row,fields.ToDictionary(item=>item.Field,item=>item.Value()))) window.DialogResult=true;};
        var cancel=new Button {Content="취소",IsCancel=true};
        var reset=new Button {Content="기본값"};
        reset.Click+=(_,_)=>{if(MessageBox.Show(window,"기본값으로 되돌릴까요?","확인",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK && Model.ResetSettings(row)) window.DialogResult=true;};
        buttons.Children.Add(reset); buttons.Children.Add(cancel);buttons.Children.Add(save);panel.Children.Add(buttons);
        window.Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};window.ShowDialog();
    }
}
