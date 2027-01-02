using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed class WorkflowQualitySnapshot
    {
        private sealed record Artifact(string Path,string Hash,string Text);
        private readonly Artifact root;
        private readonly Artifact? spec;
        private readonly Artifact[] library;
        private WorkflowQualitySnapshot(Artifact root,Artifact? spec,Artifact[] library){this.root=root;this.spec=spec;this.library=library;}
        internal string Revision=>root.Hash;
        internal string Source=>root.Path;
        internal string Context=>root.Path+"\n"+(spec?.Path??"")+"\n"+(spec?.Hash??"")+"\n"+string.Join("\n",library.Select(x=>x.Path+" "+x.Hash));
        internal static WorkflowQualitySnapshot Read(string path,string specification,string[] subflows,CancellationToken token)
        {
            Artifact ReadOne(string file,string suffix,int max)
            {
                token.ThrowIfCancellationRequested();
                byte[] bytes=NativeImportFileReader.ReadRaw(file,suffix);
                if(bytes.Length>max)throw new InvalidDataException("검사 원본 크기 제한을 초과했습니다.");
                int offset=bytes.Length>=3&&bytes[0]==0xef&&bytes[1]==0xbb&&bytes[2]==0xbf?3:0;
                return new Artifact(file,Bcl.ToHexString(Bcl.Sha256(bytes)),new UTF8Encoding(false,true).GetString(bytes,offset,bytes.Length-offset));
            }
            if(subflows.Length>32)throw new InvalidDataException("하위 워크플로우는 최대 32개입니다.");
            int remaining=1024*1024;var children=new List<Artifact>();
            foreach(var file in subflows.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
            {
                var child=ReadOne(file,".workflow",remaining);remaining-=Encoding.UTF8.GetByteCount(child.Text);children.Add(child);
            }
            return new WorkflowQualitySnapshot(ReadOne(path,".workflow",1024*1024),
                string.IsNullOrEmpty(specification)?null:ReadOne(specification,".json",32768),children.ToArray());
        }
        internal WorkflowQuality.Report Check(CancellationToken token)
        {
            string? childText=library.Length==0?null:new JsonArray(library.Select(x=>JsonNode.Parse(x.Text)).ToArray()).ToJsonString();
            return WorkflowQuality.Check(root.Text,token,spec?.Text,childText);
        }
        internal bool IsCurrent()
        {
            try{return new[]{root}.Concat(spec==null?Array.Empty<Artifact>():new[]{spec}).Concat(library)
                .All(x=>Bcl.ToHexString(Bcl.Sha256(NativeImportFileReader.ReadRaw(x.Path,Path.GetExtension(x.Path))))==x.Hash);}
            catch(Exception){return false;}
        }
    }

    internal sealed class WorkflowQualityWindow:Window
    {
        private readonly TextBox source=new(){IsReadOnly=true},spec=new(){IsReadOnly=true},library=new(){IsReadOnly=true};
        private readonly ListBox findings=new();
        private readonly TextBox evidence=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        internal readonly TextBlock Status=BenchDialogs.Muted("PLC 원본을 선택하고 검사하세요. 저장, 연결, 실행을 하지 않습니다.");
        private readonly TextBlock limits=BenchDialogs.Muted("");
        private string[] subflows=Array.Empty<string>();
        private CancellationTokenSource? active;
        private bool closed;
        internal WorkflowQualitySnapshot? Snapshot{get;private set;}
        private WorkflowQualitySnapshot? baseline;
        private WorkflowQuality.Report? lastComplete;
        private sealed record Row(WorkflowQuality.Finding Finding,string State)
        {
            public override string ToString()=>$"{State} | {Finding.Severity} | {Finding.Rule} | {string.Join(" → ",Finding.Nodes)}";
        }
        internal WorkflowQualityWindow(string selectedPath)
        {
            Title="PLC 워크플로우 품질 검사 · 읽기 전용";Width=1000;Height=680;MinWidth=780;MinHeight=570;
            BenchDialogs.Dress(this);
            var root=new DockPanel{Margin=new Thickness(16)};
            var header=new StackPanel();
            header.Children.Add(BenchDialogs.Heading("원본 PLC 워크플로우 정적 진단"));
            header.Children.Add(BenchDialogs.Muted("원본 .workflow 전용 검사입니다. TestBench 프로필 변환과 별개이며, 오류·경고·검토 후보는 설비 안전이나 통신 성공을 보장하지 않습니다."));
            header.Children.Add(Picker("PLC 원본",source,"PLC workflow (*.workflow)|*.workflow",false));
            header.Children.Add(Picker("인터록 사양 (선택)",spec,"Interlock (*.json)|*.json",false));
            header.Children.Add(Picker("호출 워크플로우 (선택)",library,"PLC workflow (*.workflow)|*.workflow",true));
            source.Text=selectedPath??"";
            AutomationProperties.SetName(Status,"검사 상태");header.Children.Add(Status);header.Children.Add(limits);
            DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            var actions=BenchDialogs.Footer(BenchDialogs.Button("원본 현재성 확인",null,CheckCurrent),BenchDialogs.Button("검사 / 재검사",BenchIcons.Checklist,()=>_=Inspect(),ButtonVariant.Primary),BenchDialogs.Button("취소",null,()=>active?.Cancel()),BenchDialogs.Button("닫기",null,Close));
            DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
            var grid=new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=220});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(6)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=220});
            var left=new DockPanel{Margin=new Thickness(0,0,4,0)};var title=BenchDialogs.Heading("진단 목록 · 심각도 / 원인 노드");DockPanel.SetDock(title,Dock.Top);left.Children.Add(title);
            AutomationProperties.SetName(findings,"품질 진단 목록");VirtualizingStackPanel.SetIsVirtualizing(findings,true);VirtualizingStackPanel.SetVirtualizationMode(findings,VirtualizationMode.Recycling);left.Children.Add(findings);grid.Children.Add(left);
            var split=new GridSplitter{Width=5,HorizontalAlignment=HorizontalAlignment.Stretch};Grid.SetColumn(split,1);grid.Children.Add(split);
            var detail=new DockPanel{Margin=new Thickness(4,0,0,0)};var dt=BenchDialogs.Heading("근거 / 원인 경로 (복사 가능)");DockPanel.SetDock(dt,Dock.Top);detail.Children.Add(dt);AutomationProperties.SetName(evidence,"품질 진단 근거");detail.Children.Add(evidence);Grid.SetColumn(detail,2);grid.Children.Add(detail);
            root.Children.Add(grid);Content=root;
            findings.SelectionChanged+=(_,_)=>{evidence.Text=findings.SelectedItem is Row row?row+"\n\n"+row.Finding.Reason:"진단을 선택하세요.";};
            source.TextChanged+=(_,_)=>Invalidate();spec.TextChanged+=(_,_)=>Invalidate();library.TextChanged+=(_,_)=>Invalidate();
            Closed+=(_,_)=>{closed=true;active?.Cancel();};
        }
        private FrameworkElement Picker(string label,TextBox field,string filter,bool multiple)
        {
            var row=new DockPanel{Margin=new Thickness(0,2,0,4)};
            var heading=new TextBlock{Text=label,Width=165,VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(heading,Dock.Left);row.Children.Add(heading);
            var clear=BenchDialogs.Button("지우기",null,()=>{if(multiple)subflows=Array.Empty<string>();field.Clear();});
            var choose=BenchDialogs.Button("선택",null,()=>
            {
                var dialog=new OpenFileDialog{Filter=filter,Multiselect=multiple,CheckFileExists=true};
                if(dialog.ShowDialog(this)!=true)return;
                if(multiple){subflows=dialog.FileNames;field.Text=string.Join("; ",subflows.Select(Path.GetFileName));Invalidate();}
                else field.Text=dialog.FileName;
            });
            DockPanel.SetDock(clear,Dock.Right);row.Children.Add(clear);DockPanel.SetDock(choose,Dock.Right);row.Children.Add(choose);
            AutomationProperties.SetName(field,label);row.Children.Add(field);return row;
        }
        private void Invalidate()
        {
            active?.Cancel();Snapshot=null;Status.Text="원본 선택 변경 · 검사 결과를 새로 확인해야 합니다 (이전 진단은 과거 기록).";
        }
        private void CheckCurrent()
        {
            if(Snapshot==null){Status.Text="현재 검사가 없습니다. 재검사하세요.";return;}
            if(!Snapshot.IsCurrent()){Snapshot=null;Status.Text="원본 내용이 바뀌었거나 읽을 수 없습니다. 이전 결과는 과거 기록이며 재검사가 필요합니다.";}
            else Status.Text="현재 원본 SHA256 일치 · "+Snapshot.Revision;
        }
        private static string Key(WorkflowQuality.Finding f)=>JsonSerializer.Serialize(f);
        private async Task Inspect()
        {
            if(active!=null)return;
            if(string.IsNullOrWhiteSpace(source.Text)){Status.Text="PLC 원본을 선택하세요.";return;}
            using var cancel=new CancellationTokenSource();active=cancel;
            string file=source.Text,requirements=spec.Text;var children=subflows.ToArray();
            Status.Text="정적 검사 진행 중… 이전 결과는 과거 기록입니다.";Snapshot=null;
            try
            {
                var result=await Task.Run(()=>
                {
                    var snap=WorkflowQualitySnapshot.Read(file,requirements,children,cancel.Token);
                    var report=snap.Check(cancel.Token);cancel.Token.ThrowIfCancellationRequested();
                    if(!snap.IsCurrent())throw new IOException("검사 중 원본이 변경되었습니다.");
                    return (snap,report);
                },cancel.Token);
                if(closed||cancel.IsCancellationRequested)return;
                Snapshot=result.snap;
                var prior=baseline?.Context==result.snap.Context?lastComplete:null;
                var old=(prior?.Findings??Array.Empty<WorkflowQuality.Finding>()).GroupBy(Key).ToDictionary(g=>g.Key,g=>g.First());
                var rows=result.report.Findings.Select(f=>new Row(f,old.Remove(Key(f))?"기존":prior==null?"발견":"신규")).ToList();
                rows.AddRange(old.Values.Select(f=>new Row(f,result.report.Truncated?"부분 결과 · 확인 못함":"더 이상 보고되지 않음")));
                findings.ItemsSource=rows.ToArray();if(rows.Count>0)findings.SelectedIndex=0;
                else evidence.Text="표시된 진단 없음 · 안전 또는 성공을 의미하지 않습니다.";
                if(!result.report.Truncated){baseline=result.snap;lastComplete=result.report;}
                Status.Text=$"검사 시점 SHA256 {result.snap.Revision} · 오류 {result.report.Findings.Count(x=>x.Severity=="error")} / 경고 {result.report.Findings.Count(x=>x.Severity=="warning")} / 검토 {result.report.Findings.Count(x=>x.Severity=="review")}"+(result.report.Truncated?" · 부분 결과":"");
                limits.Text=result.report.Limits;
            }
            catch(OperationCanceledException){if(!closed)Status.Text="검사 취소 · 이전 결과는 과거 기록입니다.";}
            catch(Exception ex){if(!closed)Status.Text="검사 실패 · 이전 결과는 과거 기록입니다. "+ex.Message;}
            finally{if(active==cancel)active=null;}
        }
    }
}