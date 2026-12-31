using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Desktop
{
    /// <summary>배치에서 시나리오 하나가 어떻게 됐는지. SKIP과 아직 시도하지 않은 것을 가른다.</summary>
    internal sealed record BatchRow(string Scenario,string Result,VisualTone Tone,string Note)
    {
        internal static BatchRow[] Of(ScenarioBatchSummary batch,Func<string,string?> nameOf)=>batch.RequestedIds.Select(id=>
        {
            string scenario=nameOf(id) is { Length:>0 } name?$"{id} {name}":id;
            if(batch.SkippedIds.Contains(id,StringComparer.Ordinal))return new BatchRow(scenario,"SKIP",VisualTone.Warning,"실행과 판정 없음");
            if(batch.PassedIds.Contains(id,StringComparer.Ordinal))return new BatchRow(scenario,"정상 완료",VisualTone.Success,"");
            if(StringComparer.Ordinal.Equals(batch.StoppedAtId,id))return new BatchRow(scenario,"중단",VisualTone.Danger,batch.Status);
            return batch.AttemptedIds.Contains(id,StringComparer.Ordinal)?new BatchRow(scenario,"완료 안 됨",VisualTone.Warning,""):new BatchRow(scenario,"미시도",VisualTone.Neutral,"");
        }).ToArray();
    }

    /// <summary>마지막 배치의 결과. 시나리오마다 한 줄이다.</summary>
    internal sealed class BatchSummaryWindow:Window
    {
        internal DataGrid Table{get;}

        internal BatchSummaryWindow(ScenarioBatchSummary batch,Func<string,string?> nameOf)
        {
            Title="최근 배치 결과";Width=760;Height=480;MinWidth=520;MinHeight=320;
            BenchDialogs.Dress(this);
            var wrap=new Style(typeof(TextBlock));wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));wrap.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            Table=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,ItemsSource=BatchRow.Of(batch,nameOf)};AutomationProperties.SetName(Table,"시나리오별 배치 결과");
            Table.Columns.Add(new DataGridTextColumn{Header="시나리오",Binding=new Binding(nameof(BatchRow.Scenario)),ElementStyle=wrap,Width=new DataGridLength(3,DataGridLengthUnitType.Star),MinWidth=160});
            Table.Columns.Add(new TableStatusColumn{Header="결과",Binding=new Binding(nameof(BatchRow.Result)),ToneBinding=new Binding(nameof(BatchRow.Tone)),Width=125});
            Table.Columns.Add(new DataGridTextColumn{Header="참고",Binding=new Binding(nameof(BatchRow.Note)),ElementStyle=wrap,Width=new DataGridLength(3,DataGridLengthUnitType.Star),MinWidth=140});
            TableMemory.Follow(this,Table,"BatchSummary");
            ButtonWidget copy=null!;
            copy=BenchDialogs.Button("글로 복사",Icons.Copy,()=>
            {
                try{Clipboard.SetText(batch.Detail);copy.Content="복사됨";}
                catch(ExternalException){BenchDialogs.ClipboardBusy(this);}
            });
            var close=BenchDialogs.Button("닫기",null,Close);close.IsCancel=true;
            var root=new DockPanel{Margin=new Thickness(18)};
            var footer=BenchDialogs.Footer(copy,close);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            foreach(UIElement line in new UIElement[]{BenchDialogs.Heading(batch.Scope),BenchDialogs.Muted($"{batch.Counts}\n{batch.Status}")}){DockPanel.SetDock(line,Dock.Top);root.Children.Add(line);}
            root.Children.Add(Table);Content=root;
        }
    }
}
