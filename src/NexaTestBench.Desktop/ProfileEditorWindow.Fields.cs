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
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    /// <summary>고른 항목의 칸. 이름은 한국어로, 값은 모양에 맞는 입력으로 보인다. 파일에 적는 이름은 풍선 도움말에 있다.</summary>
    internal sealed partial class ProfileEditorWindow
    {
        private const string UsualCaution="설비가 실제로 움직일 수 있습니다.",NotListed=" (목록에 없음)";
        private static readonly JsonSerializerOptions Indented=new(){WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
        /// <summary>짧은 값. 두 칸을 한 줄에 놓는다.</summary>
        private static readonly HashSet<string> Short=new HashSet<string> {"t","from","to","at","link","msg","sig","on","plcItem","plcValue","both","reply","wait","off","early","skip","check","limit","since","tone","label","src",
            "id","name","version","equipment","sub","client","server","kind","kindName","via","ready","group","fresh","replay","logSince","logUntil","title","flowSourceStepCount","flowSourceRevision"};
        private readonly Dictionary<string,FormFieldWidget> _shown=new();
        private Grid? _pair;

        private sealed record Pick(string? Value,string Text){public override string ToString()=>Text;}

        private DraftList? Page=>General?null:Steps?DraftList.Scenarios:List;

        private void RenderFields()
        {
            _fields.Children.Clear();_shown.Clear();_invalidFields.Clear();_pair=null;
            _itemTools.IsEnabled=!General;_rename.IsEnabled=!General&&!Steps&&ItemIndex>=0;
            if(Node() is not JsonNode node){Validate();return;}
            if(node is JsonObject item)
            {
                var fields=ProfileDraft.FieldsOf(Page,Steps);
                foreach(var field in fields.Where(field=>(field.Required||item.ContainsKey(field.Name)||AlwaysShown(field.Name))&&!Elsewhere(field.Name)))Place(item,field);
                foreach(string name in item.Select(pair=>pair.Key).Where(name=>fields.All(field=>field.Name!=name)).ToArray())
                    Place(item,new ProfileField(name,item[name] is JsonValue text&&text.GetValueKind()==JsonValueKind.String?ProfileForm.Text:ProfileForm.CheckedLater,false,false));
                AddMenu(item,fields.Where(field=>!field.Required&&!item.ContainsKey(field.Name)&&!AlwaysShown(field.Name)&&!Elsewhere(field.Name)).ToArray());
            }
            else if(!General&&!Steps&&List==DraftList.Signals)
            {
                string id=Draft.ItemsOf(List)[ItemIndex].Id;
                var address = new TextBox { Text=node?.ToString()??"", MinHeight=30 };
                Typed("address",address,"",text=>{Draft.Root["signals"]![id]=text;return true;});
                var pick = new Button { Content="M 주소 선택…", Margin=new Thickness(3,0,3,8), HorizontalAlignment=HorizontalAlignment.Left };
                _fields.Children.Add(pick);
                pick.Click+=(_,__) =>
                {
                    int? Bit(string text) => text.StartsWith("M",StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(text.Substring(1),NumberStyles.None,CultureInfo.InvariantCulture,out int n) && n<=65535 ? n : null;
                    var used = new HashSet<int>(Draft.Root["signals"]!.AsObject().Where(s=>s.Key!=id)
                        .Select(s=>Bit(s.Value?.ToString()??"")).OfType<int>());
                    var number=ProcessLibraryDialog.PickNumber(this,"PLC 신호 · "+id,"M",Bit(address.Text)??0,used);
                    if (number.HasValue) address.Text="M"+number.Value;
                };
            }
            Validate();
        }

        /// <summary>다른 자리에서 고치거나 바꾸면 안 되는 항목.</summary>
        private bool AlwaysShown(string name)=>Steps&&name is ("link" or "skip");
        private bool Elsewhere(string name)=>General?name is "schema" or "participants" or "modes" or "links" or "signals" or "messages" or "scenarios":
            !Steps&&(name=="id"||List==DraftList.Scenarios&&name=="steps");

        private void Place(JsonObject item,ProfileField field)
        {
            if(field.ByMode&&item[field.Name] is JsonObject each)
            {
                foreach(string mode in each.Select(pair=>pair.Key).ToArray())
                    Input($"{field.Name}/{mode}",field,each[mode],value=>
                    {
                        if(value is not null)each[mode]=value;
                        else each.Remove(mode);
                        if(each.Count==0)item.Remove(field.Name);
                    });
                return;
            }
            Input(field.Name,field,item[field.Name],value=>{if(value is null)item.Remove(field.Name);else item[field.Name]=value;});
        }

        private void Input(string key,ProfileField field,JsonNode? value,Action<JsonNode?> set)
        {
            string? text=value is JsonValue one&&one.GetValueKind()==JsonValueKind.String?one.GetValue<string>():null;
            if(!Steps&&!General&&List==DraftList.Modes&&field.Name=="caution"){Caution(value,set);return;}
            if(!Steps&&!General&&List==DraftList.Links&&field.Name=="kind")
            {
                var item=(JsonObject)Node()!;
                Choice(key,new Pick[]{new(null,"연결하지 않음")}.Concat(LinkOptionNames.Kinds.Select(kind=>new Pick(kind.Key,kind.Value))).ToArray(),text,next=>item["kind"]=next);
                return;
            }
            if(Steps&&field.Name=="since"&&(value is null||value.GetValueKind()==JsonValueKind.Number))
            {
                Choice(key,new Pick[]{new(null,"바로 앞 단계")}.Concat(Draft.StepsOf(ScenarioIndex).Take(ItemIndex).Select((step,index)=>new Pick(index.ToString(CultureInfo.InvariantCulture),NameOf(step,index)))).ToArray(),
                    value?.ToJsonString(),next=>set(next is null?null:int.TryParse(next,NumberStyles.None,CultureInfo.InvariantCulture,out int index)?index:JsonNode.Parse(next)));
                return;
            }
            if(Steps&&field.Name=="plcValue"){Json(key,value,field.Required,set);return;}
            if(field.Form==ProfileForm.Flag&&value?.GetValueKind() is null or JsonValueKind.True or JsonValueKind.False){Flag(key,field,value,set);return;}
            if((field.Form==ProfileForm.Text||field.Name=="kind")&&(value is null||text is not null))
            {
                if(ChoicesOf(field.Name) is { } choices)
                {
                    if(Steps && field.Name=="link" && Node() is JsonObject step && (step["sig"]??step["plcItem"]??step["at"])!=null)
                    {
                        Choice(key,new Pick[]{new(null,"자동 연결")},text,next=>set(next));
                        return;
                    }
                    if(!field.Required)choices=new Pick[]{new(null,"정하지 않음")}.Concat(choices).ToArray();
                    Choice(key,choices,text,next=>
                    {
                        // 메시지를 바꾸면 싣는 값도 그 메시지에 맞춰 새로 채운다.
                        if(Steps&&field.Name=="msg"&&next is not null)Draft.SetMessage((JsonObject)Node()!,next);
                        else set(next);
                    },again:field.Name=="msg");
                }
                else Text(key,value,field.Required,set);
                return;
            }
            if(field.Form==ProfileForm.Number&&(value is null||value.GetValueKind()==JsonValueKind.Number)){Number(key,value,field.Required,set);return;}
            if(field.Form==ProfileForm.Names&&(value is null||value is JsonArray names&&names.All(name=>name?.GetValueKind()==JsonValueKind.String)))
            {
                string[] on=(value as JsonArray??new JsonArray()).Select(name=>name!.GetValue<string>()).ToArray();
                if(NamesFor(field.Name) is { } all)Checks(key,field,all,on,set);
                else Lines(key,field,on,set);
                return;
            }
            Json(key,value,field.Required,set);
        }

        private Pick[]? ChoicesOf(string name)=>name switch
        {
            "from" or "to" or "at" or "client" or "server"=>Named(DraftList.Participants).ToArray(),
            "link"=>Draft.ItemsOf(DraftList.Links).Select(link=>new Pick(link.Id,$"{ProfileDraft.TextOf(link.Node,"name")} ({link.Id}) · {ProfileDraft.TextOf(link.Node,"kind")?.ToUpperInvariant()} · {ProfileDraft.TextOf(link.Node,"client")} → {ProfileDraft.TextOf(link.Node,"server")}")).ToArray(),
            "sig"=>_workspace.NativeMapBindings is { } map?map.Fields.Where(f=>f.Kind==NativeMapBindingKind.Signal).Select(f=>new Pick(f.Alias,f.Alias+" / "+f.Address)).ToArray():Draft.ItemsOf(DraftList.Signals).Select(signal=>new Pick(signal.Id,signal.Id+" / "+Draft.Root["signals"]?[signal.Id])).ToArray(),
            "plcItem"=>_workspace.NativeMapBindings is { } native?native.Fields.Where(f=>f.Kind==NativeMapBindingKind.Typed).Select(f=>new Pick(f.Alias,f.Alias+" / "+f.Address+" / "+f.Representation)).ToArray():(Draft.Root["plcItems"] as JsonObject)?.Select(pair=>new Pick(pair.Key,pair.Key+" / "+(string?)pair.Value?["address"])).ToArray()??Array.Empty<Pick>(),
            "msg"=>Draft.ItemsOf(DraftList.Messages).Select(message=>new Pick(message.Id,$"{ProfileDraft.TextOf(message.Node,"title")} ({message.Id})")).ToArray(),
            "kind"=>new Pick[]{new("frame","TCP 전문"),new("secs","SECS"),new("json","JSON")},
            "check"=>new Pick[]{new("auto","테스터가 판정"),new("manual","사람이 확인"),new("self","테스터가 대신 처리"),new("send","송신"),new("wait","대기"),new("none","판정하지 않음")},
            "tone"=>new Pick[]{new("ok","정상"),new("warn","보류"),new("fail","이상 발생")},
            _=>null,
        };

        private IEnumerable<Pick> Named(DraftList list)=>Draft.ItemsOf(list).Select(item=>new Pick(item.Id,ProfileDraft.TextOf(item.Node,"name") is { Length:>0 } name?name:item.Id));

        private Pick[]? NamesFor(string name)=>name switch
        {
            "target" or "hide"=>Named(DraftList.Participants).ToArray(),
            "modes"=>Named(DraftList.Modes).ToArray(),
            "signalsOn" or "safetyOn" or "wave"=>ChoicesOf("sig"),
            _=>null,
        };

        private string ModeName(string id)=>Named(DraftList.Modes).FirstOrDefault(mode=>mode.Value==id)?.Text??id;

        /// <summary>칸 하나를 놓는다. 짧은 칸은 앞의 짧은 칸 옆에 놓는다.</summary>
        private FormFieldWidget Add(string key,FrameworkElement input,string? hint=null)
        {
            string[] parts=key.Split('/');
            string label=EditorText.LabelOf(Page,Steps,parts[0])+(parts.Length>1?$" · {ModeName(parts[1])}":"");
            AutomationProperties.SetName(input,label);
            var field=new FormFieldWidget{Label=label,Hint=hint,Content=input,ToolTip=$"파일의 항목 이름: {parts[0]}",Margin=new Thickness(3,0,3,10),VerticalAlignment=VerticalAlignment.Top};
            FormFieldWidget.SetLabelPlacement(field,LabelPlacement.Top);
            _shown[key]=field;
            if(!Short.Contains(parts[0])){_pair=null;_fields.Children.Add(field);return field;}
            if(_pair is null)
            {
                _pair=new Grid();_pair.ColumnDefinitions.Add(new());_pair.ColumnDefinitions.Add(new());
                _pair.Children.Add(field);_fields.Children.Add(_pair);return field;
            }
            Grid.SetColumn(field,1);_pair.Children.Add(field);_pair=null;return field;
        }

        private void Edit(Action edit,string? typing=null)
        {
            Draft.Change(edit,typing is null?null:$"{_kind.SelectedIndex}/{ScenarioIndex}/{ItemIndex}/{typing}");
            Validate();
        }

        /// <summary>글자를 치는 칸. 읽지 못한 값은 저장하지 않고 칸 아래에 사유를 적는다.</summary>
        private void Typed(string key,TextBox input,string wrong,Func<string,bool> set,string? hint=null)
        {
            var field=Add(key,input,hint);
            input.TextChanged+=(_,_)=>
            {
                if(_filling)return;
                bool read=true;
                Edit(()=>read=set(input.Text),key);
                if(read)_invalidFields.Remove(input);
                else{_invalidFields.Add(input);field.ErrorText=wrong;_save.IsEnabled=false;return;}
                Validate();
            };
        }

        /// <summary>한 줄 글자. 꼭 적지 않아도 되는 칸은 비우면 항목이 없어진다.</summary>
        private void Text(string key,JsonNode? value,bool required,Action<JsonNode?> set)=>
            Typed(key,new TextBox{Text=value?.GetValue<string>()??"",TextWrapping=TextWrapping.Wrap,MinHeight=30},"",text=>
            {
                set(text.Trim().Length==0&&!required?null:JsonValue.Create(text));return true;
            });

        private void Number(string key,JsonNode? value,bool required,Action<JsonNode?> set)=>
            Typed(key,new TextBox{Text=value?.ToJsonString()??"",MinHeight=30},"숫자만 입력 가능",text=>
            {
                if(text.Trim().Length==0&&!required){set(null);return true;}
                if(!decimal.TryParse(text.Trim(),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out decimal number))return false;
                set(JsonValue.Create(number));return true;
            });

        private void Lines(string key,ProfileField field,string[] names,Action<JsonNode?> set)=>
            Typed(key,new TextBox{Text=string.Join("\n",names),AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=48,MaxHeight=180,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},"",text=>
            {
                string[] lines=text.SplitTrimmed('\n');
                set(lines.Length==0&&!field.Required?null:NameList(lines));return true;
            },"한 줄에 하나씩");

        private void Json(string key,JsonNode? value,bool required,Action<JsonNode?> set)
        {
            string original=value?.ToJsonString(Indented)??(required?"null":"");
            Typed(key,new TextBox{Text=original,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=original.Contains('\n')?65:30,FontFamily=new System.Windows.Media.FontFamily("Consolas, Malgun Gothic"),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto},"JSON 형식 오류",text=>
            {
                if(text.Trim().Length==0&&!required){set(null);return true;}
                try{set(JsonNode.Parse(text));return true;}
                catch(JsonException){return false;}
            },"JSON");
        }

        private void Flag(string key,ProfileField field,JsonNode? value,Action<JsonNode?> set)
        {
            bool on=value?.GetValueKind()==JsonValueKind.True;
            if(field.Name=="on")
            {
                Choice(key,new Pick[]{new("true","켜기 (ON)"),new("false","끄기 (OFF)")},on?"true":"false",next=>set(next=="true"));
                return;
            }
            // 저장을 눌러야 적용되므로 스위치가 아니라 확인란이다. 적지 않은 것은 끈 것과 같다.
            var input=new CheckBox{Content=on?"예":"아니요",IsChecked=on,MinHeight=30,VerticalContentAlignment=VerticalAlignment.Center};
            Add(key,input,key=="skip"?"SKIP은 통과가 아니라 확인 못 함입니다. 정보 단계(at, check:none) 및 안전한 로컬 조건만 허용됩니다. 검증 오류를 확인하세요.":null);
            input.Click+=(_,_)=>{input.Content=input.IsChecked==true?"예":"아니요";Edit(()=>set(input.IsChecked==true?JsonValue.Create(true):null));};
        }

        private void Choice(string key,IReadOnlyList<Pick> choices,string? value,Action<string?> set,bool again=false)
        {
            // 고를 수 없는 값도 그대로 보이고, 바꾸기 전에는 지우지 않는다.
            if(choices.All(choice=>choice.Value!=value))choices=choices.Concat(new Pick[]{new(value,value is null?"고르지 않음":value+NotListed)}).ToArray();
            var input=new ComboBox{ItemsSource=choices,SelectedItem=choices.First(choice=>choice.Value==value),MinHeight=30,Margin=new Thickness(0)};
            Add(key,input,key=="link"?"연결 ID를 직접 선택하세요. 연결 추가·변경: 왼쪽 연결 목록. 선택하지 않으면 기존 규칙으로 검증합니다.":null);
            input.SelectionChanged+=(_,_)=>
            {
                if(_filling||input.SelectedItem is not Pick next)return;
                Edit(()=>set(next.Value));
                if(again)RenderFields();
            };
        }

        private void Checks(string key,ProfileField field,IReadOnlyList<Pick> all,string[] on,Action<JsonNode?> set)
        {
            var row=new WrapPanel();
            CheckBox[] boxes=all.Concat(on.Where(name=>all.All(one=>one.Value!=name)).Select(name=>new Pick(name,name+NotListed)))
                .Select(one=>new CheckBox{Content=one.Text,Tag=one.Value,IsChecked=on.Contains(one.Value),Margin=new Thickness(0,3,16,3)}).ToArray();
            foreach(var box in boxes)
            {
                row.Children.Add(box);
                box.Click+=(_,_)=>
                {
                    string[] picked=boxes.Where(one=>one.IsChecked==true).Select(one=>(string)one.Tag).ToArray();
                    // 시험 방식은 적지 않으면 모든 방식이라는 뜻이라, 하나도 고르지 않은 것을 없애면 안 된다.
                    bool drop=field.Name=="modes"?picked.Length==boxes.Length:picked.Length==0;
                    Edit(()=>set(drop&&!field.Required?null:NameList(picked)));
                };
            }
            Add(key,row,field.Name=="modes"?"모두 고르면 모든 시험 방식":null);
        }

        /// <summary>실제 설비에 보내는 시험 방식인지. 켜 두면 시작하기 전에 확인 창이 뜬다.</summary>
        private void Caution(JsonNode? value,Action<JsonNode?> set)
        {
            bool real=value?.GetValueKind()!=JsonValueKind.False;
            var ask=new CheckBox{Content="실제 설비에 보내는 방식",IsChecked=real,MinHeight=30,VerticalContentAlignment=VerticalAlignment.Center};
            var input=new TextBox{Text=ProfileDraft.TextOf(Node(),"caution")??"",TextWrapping=TextWrapping.Wrap,MinHeight=30,IsEnabled=real};
            var box=new StackPanel();box.Children.Add(ask);box.Children.Add(input);
            Add("caution",box,"끄면 실제 설비 경고 없이 시작. 실제 설비에 보내는 방식이면 켜기");AutomationProperties.SetName(input,EditorText.LabelOf(Page,false,"caution"));
            ask.Click+=(_,_)=>{Edit(()=>set(ask.IsChecked==true?JsonValue.Create(UsualCaution):JsonValue.Create(false)));RenderFields();};
            input.TextChanged+=(_,_)=>{if(!_filling&&input.IsEnabled)Edit(()=>set(JsonValue.Create(input.Text)),"caution");};
        }

        private static JsonArray NameList(IEnumerable<string> names)=>new JsonArray(names.Select(name=>(JsonNode?)JsonValue.Create(name)).ToArray());

        /// <summary>아직 적지 않은 항목을 이름으로 골라 더한다.</summary>
        private void AddMenu(JsonObject item,IReadOnlyList<ProfileField> missing)
        {
            var menu=new ContextMenu();menu.SetResourceReference(StyleProperty,"Nx.ContextMenu");
            foreach(var field in missing)
            {
                var entry=new MenuItem{Header=EditorText.LabelOf(Page,Steps,field.Name),Tag=field.Name,ToolTip=$"파일의 항목 이름: {field.Name}"};
                entry.Click+=(_,_)=>
                {
                    Draft.Change(()=>Start(item,field));RenderFields();
                    if(!_shown.TryGetValue(field.Name,out var added))return;
                    added.BringIntoView();added.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                };
                menu.Items.Add(entry);
            }
            ButtonWidget add=null!;
            add=BenchDialogs.Button("항목 추가",Icons.Add,()=>{menu.PlacementTarget=add;menu.Placement=PlacementMode.Bottom;menu.IsOpen=true;});
            add.ContextMenu=menu;add.HorizontalAlignment=HorizontalAlignment.Left;add.IsEnabled=missing.Count>0;_pair=null;_fields.Children.Add(add);
        }

        /// <summary>더한 항목의 첫 값. 고르는 칸은 첫 번째 것, 글자는 빈칸이다.</summary>
        private void Start(JsonObject item,ProfileField field)
        {
            if(Steps&&field.Name=="msg"&&ChoicesOf("msg") is { Length:>0 } messages&&messages[0].Value is string message){Draft.SetMessage(item,message);return;}
            if(Steps&&field.Name=="sig")item["on"]??=true;
            item[field.Name]=field.Form switch
            {
                ProfileForm.Text=>ChoicesOf(field.Name) is { Length:>0 } picks?picks[0].Value:"",
                ProfileForm.Flag=>true,
                ProfileForm.Number=>0,
                ProfileForm.Names=>field.Name=="modes"?NameList(Named(DraftList.Modes).Select(mode=>mode.Value!)):new JsonArray(),
                ProfileForm.List=>new JsonArray(),
                ProfileForm.Map=>new JsonObject(),
                _=>field.Name=="caution"?UsualCaution:field.Name=="body"?new JsonArray():null,
            };
        }

        private static string NameOf(JsonObject step,int index)=>
            $"{index+1}. {ProfileDraft.TextOf(step,"label")??ProfileDraft.TextOf(step,"msg")??ProfileDraft.TextOf(step,"sig")??ProfileDraft.TextOf(step,"plcItem")??"단계"}";

        /// <summary>고칠 곳을 아래에 모아 보이고, 지금 보이는 칸의 것은 그 칸 아래에도 적는다.</summary>
        private void Validate()
        {
            var problems=_workspace.Check();
            _currentProblems=problems;
            _problems.Text=problems.Count==0?"검증 통과":string.Join("\n",problems.Select(problem=>$"{problem.Where} · {EditorText.Of(problem).Replace("\r"," ").Replace("\n"," ")}"));
            foreach(var (key,field) in _shown)
            {
                if(field.Content is TextBox input&&_invalidFields.Contains(input))continue;
                string name=key.Split('/')[0];
                field.ErrorText=problems.FirstOrDefault(problem=>problem.Field==name&&IsHere(problem)) is { } here?EditorText.Of(here):null;
            }
            _save.IsEnabled=_saveAs.IsEnabled=!InvalidInput&&problems.Count==0;
            _undo.IsEnabled=Draft.CanUndo;_redo.IsEnabled=Draft.CanRedo;
        }

        private bool IsHere(DraftProblem problem)=>General?problem.List is null:
            Steps?problem.List==DraftList.Scenarios&&problem.Item==ScenarioIndex&&problem.Step==ItemIndex:
            problem.List==List&&problem.Item==ItemIndex&&problem.Step<0;
    }
}
