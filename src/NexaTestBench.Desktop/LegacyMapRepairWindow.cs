using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Desktop
{
    internal sealed partial class ProfileEditorWindow
    {
        private void BrowseLegacyMap()
        {
            var picker=new OpenFileDialog{Title="기존 Emulator PLC MAP 선택",Filter="PLC MAP (*.xml)|*.xml",CheckFileExists=true};
            if(_workspace.SourcePath is string source)picker.InitialDirectory=Path.GetDirectoryName(source);
            if(picker.ShowDialog(this)!=true)return;
            try
            {
                var plan=LegacyMapRepair.Preview(Draft,picker.FileName);
                if(plan.Rows.Count==0){_notice.Text="MAP 기준 변환이 필요한 WORD/WORD-BIT 신호가 없습니다.";return;}
                if(plan.Rows.Count>500||plan.Rows.Sum(r=>r.Steps.Count)>500){_notice.Text="검토할 신호/참조가 500개를 초과합니다. 일부 프로필을 정리한 후 다시 시도하세요.";return;}
                var review=new LegacyMapRepairWindow(plan){Owner=this};
                if(review.ShowDialog()!=true)return;
                var error=ApplyMapRepair(plan,review.Values,review.DeclarationsOnly);
                if(error is not null)_notice.Text=error;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or System.Xml.XmlException)
            {_notice.Text="MAP을 읽지 못했습니다: "+error.Message;}
        }
        internal string? ApplyMapRepair(LegacyMapRepair plan,IReadOnlyDictionary<string,string> values,bool declarationsOnly)
        {
            if(!_workspace.IsRepair)return "프로필 복구 모드에서만 사용할 수 있습니다.";
            var error=plan.Apply(Draft,true,values,declarationsOnly);
            if(error is not null)return error;
            FillItems();
            NavigateFirstRepairProblem();
            _notice.Text="MAP 자료형을 복구 초안에 반영했습니다. 원본은 그대로입니다. 남은 신호/단계 오류를 수정하고 새 이름으로 저장하세요.";
            return null;
        }
    }

    internal sealed class LegacyMapRepairWindow:Window
    {
        private readonly LegacyMapRepair _plan;
        private readonly Dictionary<string,(TextBox Value,CheckBox Explicit)> _input=new();
        internal IReadOnlyDictionary<string,string> Values {get;private set;}=new Dictionary<string,string>();
        internal bool DeclarationsOnly {get;private set;}
        internal LegacyMapRepairWindow(LegacyMapRepair plan)
        {
            _plan=plan;Title="MAP 기준 자료형 변환 미리보기";Width=850;Height=620;MinWidth=650;MinHeight=420;BenchDialogs.Dress(this);
            var root=new DockPanel{Margin=new Thickness(12)};
            var controls=new WrapPanel{Margin=new Thickness(0,8,0,0)};
            DockPanel.SetDock(controls,Dock.Bottom);root.Children.Add(controls);
            var error=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};DockPanel.SetDock(error,Dock.Bottom);root.Children.Add(error);
            controls.Children.Add(BenchDialogs.Button("선언과 확인한 단계 변환",null,()=>Accept(false),ButtonVariant.Primary));
            controls.Children.Add(BenchDialogs.Button("선언만 이동 (단계는 직접 수정)",null,()=>Accept(true)));
            controls.Children.Add(BenchDialogs.Button("취소",null,()=>DialogResult=false));
            var body=new StackPanel();
            body.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Text="원본 MAP과 일치하는 항목만 PLC 데이터로 이동합니다. 기존 방향과 단계는 유지됩니다. ON/OFF를 WORD/문자열 값으로 추정하지 않습니다. 값을 직접 입력하고 확인하세요. 복합 참조는 초안의 오류로 남아 실행 및 저장이 차단됩니다. 제한 시간이 없는 단순 단계에는 5초 기본 제한을 추가합니다.",Margin=new Thickness(0,0,0,12)});
            foreach(var row in plan.Rows)
            {
                body.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,2),
                    Text=$"{row.Name}: {row.OldAddress} → {row.NativeName??"일치 없음"} / {row.NativeAddress??"-"} / {row.Representation??"-"}"});
                body.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Text=row.Status+" / "+row.NativeDetail});
                foreach(var other in row.OtherReferences)body.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Text="직접 수정할 참조: "+other});
                foreach(var step in row.Steps)
                {
                    body.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Text=step.Caption});
                    if(row.CanConvertSteps)
                    {
                        var entry=new StackPanel{Orientation=Orientation.Horizontal};
                        var box=new TextBox{MinWidth=230,Margin=new Thickness(0,2,8,2)};
                        var confirm=new CheckBox{Content="값과 방향 확인 (빈 문자열도 명시)",VerticalAlignment=VerticalAlignment.Center};
                        entry.Children.Add(box);entry.Children.Add(confirm);body.Children.Add(entry);
                        _input.Add(step.Key,(box,confirm));
                    }
                }
            }
            root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});Content=root;
            void Accept(bool declarationOnly)
            {
                if(!plan.Rows.Any(r=>r.CanMove)){error.Text="일치하는 지원 항목이 없습니다.";return;}
                var values=new Dictionary<string,string>();
                if(!declarationOnly)
                {
                    foreach(var pair in _input)
                    {
                        if(pair.Value.Explicit.IsChecked!=true){error.Text="각 단계의 실제 값과 방향을 확인하세요.";return;}
                        values[pair.Key]=pair.Value.Value.Text;
                    }
                }
                if(!BenchDialogs.Ask(this,"MAP 자료형을 복구 초안에 적용할까요?",
                    $"일치 항목 {plan.Rows.Count(r=>r.CanMove)}개. 원본 파일이나 PLC에는 쓰지 않습니다. 남은 오류는 직접 수정해야 합니다.",
                    "초안에 적용"))return;
                Values=values;DeclarationsOnly=declarationOnly;DialogResult=true;
            }
        }
    }
}
