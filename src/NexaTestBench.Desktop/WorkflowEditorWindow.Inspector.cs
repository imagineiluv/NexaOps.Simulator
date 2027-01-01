using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    /// <summary>
    /// 단계 상세. 그 종류의 단계에 쓰는 칸만 먼저 보이고, 나머지는 접어 둔다.
    /// 쓰지 않는 칸이라도 값이 적혀 있으면 접지 않는다. 적힌 값이 눈에 안 띄면 잘못된 것을 찾을 수 없다.
    /// </summary>
    internal sealed partial class WorkflowEditorWindow
    {
        private const string SkipFact="SKIP은 통과가 아닙니다. 실행하면 '확인 못 함'으로 남습니다.";
        private const string SkipRule="정보만 표시하는 단계(check:none)에만 쓸 수 있고, 통신, PLC, 조작, 판정, 대기, 제한 시간, 의존성이 있는 단계와 fresh, replay, caution 시나리오에는 쓸 수 없습니다. 적용한 뒤 검증 결과를 확인하세요.";

        private sealed record Option(string Json,string Name){public override string ToString()=>Name;}

        private void RenderInspector()
        {
            _fields.Children.Clear();_inputs.Clear();
            if(_index<0||_index>=StepCount){_details.Text="단계가 없습니다.";return;}
            var step=_workspace.Draft.StepsOf(_scenario)[_index];string kind=StepDetail.KindOf(step);
            _details.Text=$"단계 {_index+1} · {kind}. 수정 후 적용. 비워 둔 선택 필드는 삭제됩니다.";
            if(ProfileDraft.TextOf(step,"secsMatch")=="nativeShape")
            {
                bool values=step["secsValues"]?.GetValueKind()==JsonValueKind.True;
                _details.Text+="\nNative SMD 수신 검사: 실제 반복 개수 0~64, 구조 확인. "+
                    (values?"반복 외 명시된 고정값만 검사합니다.":"수신된 실제 값은 기록만 합니다.")+
                    " 반복값은 재사용하지 않습니다.";
            }
            var basic=new StackPanel();var advanced=new StackPanel();var others=new StackPanel();
            foreach(var field in StepDetail.Fields)
            {
                var panel=field.Main(kind)||step[field.Key] is not null?basic:field.More(kind)?advanced:others;
                Place(panel,step,field);
            }
            _fields.Children.Add(basic);
            _fields.Children.Add(Fold("고급 (시험 방식, 판정, 메시지 본문)",advanced));
            _fields.Children.Add(Fold("다른 종류의 단계에 쓰는 항목",others));
            _fields.Children.Add(Fold("원본 단계 JSON (읽기 전용)",new TextBox{Text=step.ToJsonString(new JsonSerializerOptions{WriteIndented=true}),IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,MaxHeight=240,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}));
        }
        private static Expander Fold(string title,UIElement content)=>new(){Header=title,Content=content,Margin=new Thickness(0,8,0,0),IsExpanded=false};

        private void Place(StackPanel panel,JsonObject step,StepField field)
        {
            switch(field.Key)
            {
                case "check" when step["check"]==null || step["check"]?.GetValueKind()==JsonValueKind.String:
                    ChoiceField(panel,step,field,new Option[]{new("\"auto\"","테스터가 판정"),new("\"manual\"","사람이 확인"),
                        new("\"self\"","테스터가 대신 처리"),new("\"send\"","송신"),new("\"wait\"","대기"),new("\"none\"","판정하지 않음")},"기본 규칙");break;
                case "tone":
                    ChoiceField(panel,step,field,new Option[]{new("\"ok\"","정상"),new("\"warn\"","보류"),new("\"fail\"","이상 발생")},"기본 색");break;
                case "skip":SkipField(panel,step,field);break;
                case "plcValue":PlcValueField(panel,step,field);break;
                case "on":ChoiceField(panel,step,field,new Option[]{new("true","ON"),new("false","OFF")});break;
                case "both" or "reply" or "early" or "wait" or "off":ChoiceField(panel,step,field,new Option[]{new("true","예"),new("false","아니요")});break;
                case "since":ChoiceField(panel,step,field,StepsBefore(),"바로 앞 단계");break;
                default:
                    Field(panel,step,field,field.Key switch
                    {
                        "at" or "from" or "to"=>Choices(DraftList.Participants).Select(choice=>choice.Id),
                        "link"=>Choices(DraftList.Links).Select(choice=>choice.Id),
                        "msg"=>Choices(DraftList.Messages).Select(choice=>choice.Id),
                        "sig"=>_workspace.NativeAliases(NativeMapBindingKind.Signal),
                        "plcItem"=>_workspace.NativeAliases(NativeMapBindingKind.Typed),
                        _=>null,
                    });
                    break;
            }
        }
        /// <summary>앞 단계들. 프로필에는 0부터 센 번호를 적지만, 화면에는 목록과 같은 번호와 이름을 보인다.</summary>
        private Option[] StepsBefore()=>_workspace.Cards(_scenario,ModeId).Take(_index).Select(card=>
            new Option(card.Index.ToString(CultureInfo.InvariantCulture),$"{card.Index+1}번 · {card.Title}")).ToArray();

        private static Grid Row(StackPanel panel,StepField field,FrameworkElement control,double bottom=2)
        {
            var row=new Grid{Margin=new Thickness(0,2,0,bottom)};
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(152)});row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            var caption=Label(field.Label);caption.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(caption);
            Grid.SetColumn(control,1);row.Children.Add(control);row.ToolTip=field.Tip;panel.Children.Add(row);
            return row;
        }
        private void SkipField(StackPanel panel,JsonObject step,StepField field)
        {
            // Explicit user edit only. Never rewrite check, action, timing or judgment to make a row eligible.
            string before=step["skip"]?.ToJsonString()??"";
            bool touched=false;
            var toggle=new SkipToggle{IsChecked=ProfileDraft.FlagOf(step,"skip"),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(5,2,5,2),ToolTip="정보만 표시하는 단계 건너뛰기"};
            AutomationProperties.SetName(toggle,"정보 단계 SKIP");
            Row(panel,field,toggle,0).ToolTip=SkipRule;
            // 쓸 수 있는 단계의 조건은 켤 때 필요하다. 꺼져 있을 때는 SKIP의 뜻만 보인다.
            var rule=Label("");rule.FontSize=11;rule.SetResourceReference(ForegroundProperty,"Nx.TextMuted");panel.Children.Add(rule);
            void Explain()=>rule.Text=toggle.IsChecked==true?$"{SkipFact} {SkipRule}":SkipFact;
            toggle.Checked+=(_,_)=>{touched=true;Explain();};toggle.Unchecked+=(_,_)=>{touched=true;Explain();};Explain();
            _inputs["skip"]=(before,()=>touched?(toggle.IsChecked==true?"true":""):before,true,false);
        }
        /// <summary>정해진 값 가운데 고르는 칸. 목록에 없는 값이 적혀 있으면 그대로 보여 주고, 고르기 전에는 바꾸지 않는다.</summary>
        private void ChoiceField(StackPanel panel,JsonObject step,StepField field,IReadOnlyList<Option> options,string empty="")
        {
            string before=step[field.Key]?.ToJsonString()??"";
            List<Option> all=new Option[]{new("",empty)}.Concat(options).ToList();
            if(all.All(option=>option.Json!=before))all.Add(new(before,before));
            var combo=new ComboBox{ItemsSource=all,SelectedItem=all.First(option=>option.Json==before),MinHeight=30,Margin=new Thickness(5,0,5,4)};
            AutomationProperties.SetName(combo,field.Label);Row(panel,field,combo);
            _inputs[field.Key]=(before,()=>(combo.SelectedItem as Option)?.Json??before,true,false);
        }
        private void PlcValueField(StackPanel panel,JsonObject step,StepField field)
        {
            string before=step[field.Key]?.ToJsonString()??"";
            bool isText=step[field.Key] is JsonValue text&&text.GetValueKind()==JsonValueKind.String;
            string value=isText?step[field.Key]!.GetValue<string>():before;
            var input=new TextBox{Text=value,Padding=new Thickness(6),MinHeight=30,Margin=new Thickness(5,0,5,4)};
            AutomationProperties.SetName(input,field.Label);
            var empty=new CheckBox{Content="빈 문자열을 값으로 지정",IsChecked=isText&&value.Length==0,Margin=new Thickness(5,0,5,4),IsEnabled=value.Length==0};
            AutomationProperties.SetName(empty,"PLC 빈 문자열 지정");
            var stack=new StackPanel();stack.Children.Add(input);stack.Children.Add(empty);Row(panel,field,stack);
            bool changed=false;
            input.TextChanged+=(_,_)=>{changed=true;empty.IsEnabled=input.Text.Length==0;if(input.Text.Length>0)empty.IsChecked=false;};
            empty.Checked+=(_,_)=>changed=true;empty.Unchecked+=(_,_)=>changed=true;
            _inputs[field.Key]=(before,()=>!changed?before:input.Text.Length>0||empty.IsChecked==true?JsonValue.Create(input.Text)!.ToJsonString():"",true,false);
        }

        private void Field(StackPanel panel,JsonObject step,StepField field,IEnumerable<string>? choices)
        {
            string key=field.Key;
            bool json=key is "plcValue" or "t" or "limit" or "modes" or "do" or "check" or "frame" or "items" or "json" or "see";
            string before=json?step[key]?.ToJsonString()??"":ProfileDraft.TextOf(step,key)??"";
            Func<string> read;Control control;
            if(choices is not null)
            {
                var options=choices.Where(id=>id.Length>0).Distinct().Select(id=>new Option(id,_workspace.ReferenceLabel(key,id))).ToList();
                bool automatic=key=="link" && (step["sig"]??step["plcItem"]??step["at"])!=null;
                if (automatic) options.Clear();
                options.Insert(0,new Option("",automatic?"자동 연결":"선택 안 함"));
                if (!options.Any(o=>o.Json==before)) options.Add(new Option(before,before+" (목록에 없음)"));
                var combo=new ComboBox{ItemsSource=options,SelectedItem=options.First(o=>o.Json==before),IsEditable=false,
                    IsEnabled=!automatic || before.Length>0,IsTextSearchEnabled=true,MaxDropDownHeight=280,MinHeight=30,Margin=new Thickness(5,0,5,4)};
                control=combo;read=()=>(combo.SelectedItem as Option)?.Json??before;
            }
            else
            {
                bool multi=key is "text" or "expect" or "ask" or "note" or "frame" or "items" or "json" or "see";
                var box=new TextBox{Text=before,Padding=new Thickness(6),MinHeight=multi?50:30,AcceptsReturn=multi,TextWrapping=multi?TextWrapping.Wrap:TextWrapping.NoWrap,Margin=new Thickness(5,0,5,4),MaxHeight=125,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
                control=box;read=()=>box.Text;
            }
            AutomationProperties.SetName(control,field.Label);Row(panel,field,control);
            _inputs[key]=(before,read,json,key is "t" or "text");
        }
    }

    /// <summary>단계 하나를 이루는 칸과, 그 칸을 쓰는 단계의 종류.</summary>
    /// <param name="Shown">접지 않고 보이는 종류. 비어 있으면 모든 종류.</param>
    /// <param name="Folded">"고급"에 넣는 종류. 둘 다 아니면 "다른 종류의 단계에 쓰는 항목"에 든다.</param>
    internal sealed record StepField(string Key,string Label,string Shown,string Folded="",string? Tip=null)
    {
        public bool Main(string kind)=>Has(Shown,kind);
        public bool More(string kind)=>Has(Folded,kind);
        private static bool Has(string kinds,string kind)=>kinds==StepDetail.Every||kinds.Split('|').Contains(kind);
    }

    internal static class StepDetail
    {
        public const string Message="메시지",Signal="PLC 신호",PlcData="PLC 데이터",Wait="대기",Off="신호 모두 끄기",Local="확인 / 작업",Span="참여자 사이의 일",Every="*";
        private const string Ends=Message+"|"+Signal+"|"+PlcData+"|"+Span,Alone=Local+"|"+Wait+"|"+Off;

        public static readonly StepField[] Fields=
        new StepField[] {
            new("t","계획 시간(초)",Every),
            new("label","표시명",Alone+"|"+Span),
            new("skip","정보 단계 건너뛰기",Local),
            new("at","참여자(로컬 확인)",Alone),
            new("from","보내는 참여자",Ends),
            new("to","받는 참여자",Ends),
            new("link","연결 ID",Message+"|"+Signal+"|"+PlcData,Span),
            new("msg","메시지 ID (SECS / 기타)",Message),
            new("sig","PLC 신호 ID",Signal),
            new("on","PLC 값",Signal),
            new("plcItem","PLC 데이터 ID",PlcData),
            new("plcValue","PLC 데이터 값",PlcData,Tip:"예: LOT-001, 123, 1. 빈 ASCII는 빈 문자열 지정에 체크합니다. 값은 반드시 직접 지정합니다."),
            new("text","설명",Every),
            new("expect","기대 결과",Ends+"|"+Local+"|"+Off,Wait),
            new("ask","수동 확인 질문",Local+"|"+Span,Message+"|"+Signal+"|"+PlcData+"|"+Off),
            new("note","참고",Every),
            new("limit","제한 시간 (JSON)",Every,Tip:"예: \"3초\". 시험 방식마다 다르면 {\"방식 ID\":\"3초\"}"),
            new("since","시간 기준 단계",Every),
            new("both","양쪽이 함께 하는 일","",Span),
            new("reply","앞 단계에 답하는 일","",Message+"|"+Span),
            new("early","먼저 와도 정상","",Message+"|"+Signal,"앞 단계보다 먼저 와도 정상으로 봅니다."),
            new("wait","다음 단계까지 대기","",Wait),
            new("off","켠 신호 모두 끄기","",Off),
            new("modes","쓰는 시험 방식 (JSON)","",Every),
            new("do","사람이 할 일 (JSON)","",Every),
            new("check","판정 방법 (JSON)","",Every),
            new("see","테스터가 볼 것 (JSON)","",Local+"|"+Span),
            new("frame","전문 본문 (JSON)","",Message),
            new("items","SECS 값 (JSON)","",Message),
            new("json","JSON 본문","",Message),
            new("tone","강조 색","",Every),
            new("src","출처","",Every),
            new("srcNote","출처 참고","",Every),
        };

        public static string KindOf(JsonObject step)=>
            step["msg"] is not null?Message:step["plcItem"] is not null?PlcData:step["sig"] is not null?Signal
            :ProfileDraft.FlagOf(step,"wait")?Wait:ProfileDraft.FlagOf(step,"off")?Off
            :step["at"] is not null?Local:Span;
    }
}
