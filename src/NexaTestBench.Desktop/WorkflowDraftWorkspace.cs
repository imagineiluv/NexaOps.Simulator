using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed record WorkflowCard(int Index,string Title,string Protocol,string Direction,string Time,string Kind,string Description,bool? Included,bool Invalid)
    {
        public string Caption=>$"{Index+1}. {Title}";
        public bool SkipRequested=>Kind.Contains("SKIP",StringComparison.Ordinal);
    }

    /// <summary>A purely offline edit of the existing profile document. No link desk, runner or new graph syntax.</summary>
    internal sealed partial class WorkflowDraftWorkspace
    {
        private static readonly UTF8Encoding Utf8=new(false,true);
        private byte[]? _sourceBytes;
        private bool _sourceMatches;
        private readonly Profile? _bound;
        public WorkflowDraftWorkspace(string? sourcePath,string original,string bundledFolder,Profile? bound=null)
        {
            _bound=bound?.NativeMapBindings is not null?bound:null;
            SourcePath=sourcePath is null?null:Path.GetFullPath(sourcePath);
            BundledFolder=Path.GetFullPath(bundledFolder);
            Draft=ProfileDraft.Read(original)??throw new InvalidDataException("프로필 JSON을 편집할 수 없습니다.");
            if(SourcePath is not null&&!UnsafePath(SourcePath)&&File.Exists(SourcePath))
            {
                _sourceBytes=File.ReadAllBytes(SourcePath);
                _sourceMatches=ReadText(_sourceBytes)==original;
            }
        }
        public ProfileDraft Draft {get;}
        public string BundledFolder {get;}
        internal IReadOnlyList<DraftProblem> Check()=>Draft.Check(ReadDraft);
        internal ProfileReadResult ReadDraft(string written)=>_bound?.NativeMapBindings is { } native?
            ProfileFile.ReadHistoricalMap(written,native.Evidence()):ProfileFile.Read(written);
        internal string ReferenceLabel(string key, string id)
        {
            if (key is not ("sig" or "plcItem")) return id;
            var kind = key=="sig" ? NativeMapBindingKind.Signal : NativeMapBindingKind.Typed;
            var address = _bound?.NativeMapBindings?.Fields.FirstOrDefault(f=>f.Kind==kind && f.Alias==id)?.Address;
            if (address==null)
            {
                var node = (Draft.Root[key=="sig"?"signals":"plcItems"] as JsonObject)?[id];
                address = key=="sig" ? node?.ToString() : (node as JsonObject)?["address"]?.ToString();
            }
            return string.IsNullOrWhiteSpace(address) ? id : id+" · "+address;
        }

        internal IEnumerable<string> NativeAliases(NativeMapBindingKind kind)=>
            _bound?.NativeMapBindings is { } binding?binding.Fields.Where(f=>f.Kind==kind).Select(f=>f.Alias):
            kind==NativeMapBindingKind.Signal?Draft.ItemsOf(DraftList.Signals).Select(i=>i.Id):
            (Draft.Root["plcItems"] as JsonObject)?.Select(p=>p.Key)??Array.Empty<string>();
        private bool BoundSaveCurrent(string path)=>_bound is null||SourcePath is not null&&
            string.Equals(Path.GetDirectoryName(path),Path.GetDirectoryName(SourcePath),StringComparison.OrdinalIgnoreCase)&&
            ProfileFile.IsNativeMapCurrent(_bound,SourcePath);

        public string? SourcePath {get;private set;}
        public string? SavedPath {get;private set;}
        public bool IsBundled(string path)
        {
            string relative=PathTools.Relative(BundledFolder,Path.GetFullPath(path));
            return !Path.IsPathRooted(relative)&&relative!=".."&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
        }

        public IReadOnlyList<WorkflowCard> Cards(int scenario,string? modeId)
        {
            var problems=Check();
            var profile=problems.Count==0?ReadDraft(Draft.Written).Profile:null;
            ScenarioPlan? plan=null;
            if(profile is not null&&scenario>=0&&scenario<profile.Scenarios.Count&&profile.Modes.FirstOrDefault(mode=>mode.Id==modeId) is { } mode)
            {
                var selected=profile.Scenarios[scenario];
                if(profile.ScenariosOf(mode).Contains(selected))plan=new ScenarioPlan(profile,mode,selected);
            }
            return Draft.StepsOf(scenario).Select((step,index)=>
            {
                var message=ProfileDraft.TextOf(step,"msg");
                var signal=ProfileDraft.TextOf(step,"sig");
                var plcItem=ProfileDraft.TextOf(step,"plcItem");
                string title=ProfileDraft.TextOf(step,"label")??message??signal??plcItem??"확인";
                string protocol=plcItem is not null||signal is not null||ProfileDraft.FlagOf(step,"off")||step["see"] is JsonObject sight&&new[]{"on","off","read"}.Any(sight.ContainsKey)
                    ?"PLC":message is not null?ProfileDraft.TextOf(Draft.Root["messages"]?[message],"kind")?.ToUpperInvariant()??"MESSAGE":"LOCAL";
                string direction=ProfileDraft.TextOf(step,"at")??$"{ProfileDraft.TextOf(step,"from")??"?"} → {ProfileDraft.TextOf(step,"to")??"?"}";
                bool? included=plan is null?null:plan.Visible.Contains(index);
                string kind=included==true?plan!.KindOf(index).ToString():included==false?"Hidden":"Draft";
                if(ProfileDraft.FlagOf(step,"skip"))kind+=" · SKIP 요청 (미확인)";
                return new WorkflowCard(index,title,protocol,direction,step["t"]?.ToJsonString()??"?",kind,
                    ProfileDraft.TextOf(step,"text")??"",included,problems.Any(problem=>problem.List==DraftList.Scenarios&&problem.Item==scenario&&problem.Step==index));
            }).ToArray();
        }

        public void Patch(int scenario,int index,IReadOnlyDictionary<string,JsonNode?> values)
        {
            var step=Draft.StepsOf(scenario)[index];
            // Clone only supplied fields; unrelated, unrecognised and mode-specific fields survive.
            var copy=values.ToDictionary(pair=>pair.Key,pair=>pair.Value?.DeepClone(),StringComparer.Ordinal);
            Draft.Change(()=>
            {
                foreach(var (key,value) in copy)
                    if(value is null)step.Remove(key);else step[key]=value;
            });
        }

        public void AssignGroup(int scenario,string? group)
        {
            var owner=(JsonObject)Draft.ItemsOf(DraftList.Scenarios)[scenario].Node!;
            string? normalized=ScenarioGroupChoice.Normalize(group);
            Draft.Change(()=>ProfileDraft.Set(owner,"group",normalized??""));
        }
        public int RenameGroup(string from,string? to)
        {
            string? original=ScenarioGroupChoice.Normalize(from);
            if(original is null)return 0; // the ungrouped collection has no group name to rename
            string? destination=ScenarioGroupChoice.Normalize(to);
            var members=Draft.ItemsOf(DraftList.Scenarios).Select(item=>(JsonObject)item.Node!)
                .Where(scenario=>StringComparer.Ordinal.Equals(ScenarioGroupChoice.Normalize(ProfileDraft.TextOf(scenario,"group")),original)).ToArray();
            Draft.Change(()=>{foreach(var scenario in members)ProfileDraft.Set(scenario,"group",destination??"");});
            return members.Length;
        }
        public int Add(int scenario,int after,string template)
        {
            var step=Draft.NewStep(scenario,after);
            if(template is "Message" or "PLC" or "PLCData")
            {
                string? target=ProfileDraft.TextOf(step,"at");
                string? other=Draft.ItemsOf(DraftList.Participants).Select(item=>item.Id).FirstOrDefault(id=>id!=target);
                step.Remove("at");step.Remove("ask");step.Remove("label");
                step["from"]=other??"";step["to"]=target??"";
                if(template=="PLC"){step["sig"]=NativeAliases(NativeMapBindingKind.Signal).FirstOrDefault()??"";step["on"]=false;}
                else if(template=="PLCData")
                {
                    step["plcItem"]=NativeAliases(NativeMapBindingKind.Typed).FirstOrDefault()??"";
                    step["limit"]="5초";
                    // A value is never inferred from a native address or initial device memory.
                    // The operator must explicitly choose a value before saving the profile.
                }
                else step["msg"]=Draft.ItemsOf(DraftList.Messages).FirstOrDefault().Id??"";
            }
            else if(template=="Wait"){step.Remove("ask");step["wait"]=true;step["label"]="대기";}
            int index=Bcl.Clamp(after+1,0,Draft.StepsOf(scenario).Count);
            Draft.InsertStep(scenario,index,step);
            return index;
        }
        public string? Remove(int scenario,int index)=>Draft.RemoveStep(scenario,index);
        public int Move(int scenario,int index,int by,bool keepTimeSlots)
        {
            int destination=index+by;
            if(destination<0||destination>=Draft.StepsOf(scenario).Count)return index;
            if(!keepTimeSlots)return Draft.MoveStep(scenario,index,by);
            // Apply the core's reference-remapping logic to a copy and retain the chronological slots.
            // One undo operation covers both changes. Deliberately do not rewrite limit values or dependencies.
            var copy=ProfileDraft.Read(Draft.Written)!;
            var times=copy.StepsOf(scenario).Select(step=>step["t"]?.DeepClone()).ToArray();
            int moved=copy.MoveStep(scenario,index,by);
            copy.Change(()=>{for(int n=0;n<times.Length;n++){if(times[n] is { } time)copy.StepsOf(scenario)[n]["t"]=time;else copy.StepsOf(scenario)[n].Remove("t");}});
            Draft.Replace(copy);
            return moved;
        }

        /// <summary>Save only a valid profile. A changed source is never overwritten; explicitly save a separate copy.</summary>
        public string? Save(string path,bool replaceExisting=false)
        {
            string? temp=null;
            try
            {
                path=Path.GetFullPath(path);
                if(!Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))return "프로필은 JSON 파일이어야 합니다.";
                if(IsBundled(path))return "설치된 기본 프로필은 수정할 수 없습니다. 다른 이름으로 저장하세요.";
                if(UnsafePath(path)||UnsafePath(path+".bak"))return "링크 또는 바로가기 경로에는 저장할 수 없습니다.";
                var problems=Check();
                if(problems.Count>0)return string.Join("\n",problems.Select(problem=>problem.Text));
                if(ReadDraft(Draft.Written).Profile is null)return "프로필 검증 실패.";
                if(!BoundSaveCurrent(path))return "Canonical MAP changed or destination is not beside original MAP. Reload or use the original directory.";
                bool same=StringComparer.OrdinalIgnoreCase.Equals(SourcePath,path);
                byte[]? before=File.Exists(path)?File.ReadAllBytes(path):null;
                if(same&&(!_sourceMatches||!Equal(_sourceBytes,before)))return "원본 파일이 다른 곳에서 변경되었습니다. 다른 이름으로 저장하거나 다시 여세요.";
                if(!same&&before is not null&&!replaceExisting)return "같은 이름의 파일이 이미 있습니다. 다른 이름으로 저장하세요.";
                string folder=Path.GetDirectoryName(path)!;Directory.CreateDirectory(folder);
                temp=Path.Combine(folder,".workflow-"+Guid.NewGuid().ToString("N")+".json");
                byte[] content=Utf8.GetBytes(Draft.Written);
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {stream.Write(content,0,content.Length);stream.Flush(true);}
                if(ProfileFile.Open(temp).Profile is not Profile saved||_bound is not null&&saved.EffectiveBindingRevision!=_bound.EffectiveBindingRevision||!BoundSaveCurrent(path))return "저장할 프로필의 재검증 실패.";
                if(UnsafePath(path)||UnsafePath(path+".bak")||!Equal(before,File.Exists(path)?File.ReadAllBytes(path):null))
                    return "저장 중 대상 파일이 변경되었습니다. 다시 시도하세요.";
                if(before is null)File.Move(temp,path);
                else File.Replace(temp,path,path+".bak");
                temp=null;SourcePath=SavedPath=path;_sourceBytes=content;_sourceMatches=true;Draft.MarkSaved();
                return null;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or DecoderFallbackException)
            {return FileTrouble.Of(error,"다시 저장",elsewhere:true);}
            finally{if(temp is not null)try{File.Delete(temp);}catch(Exception error) when(error is IOException or UnauthorizedAccessException){}}
        }
        private static bool Equal(byte[]? a,byte[]? b)=>a is null?b is null:b is not null&&a.AsSpan().SequenceEqual(b);
        private static string ReadText(byte[] bytes)
        {
            using var reader=new StreamReader(new MemoryStream(bytes),Utf8,true);
            return reader.ReadToEnd();
        }
        private static bool UnsafePath(string path)
        {
            if(File.Exists(path)&&File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return true;
            for(DirectoryInfo? directory=Directory.GetParent(path);directory is not null;directory=directory.Parent)
                if(directory.Exists&&directory.Attributes.HasFlag(FileAttributes.ReparsePoint))return true;
            return false;
        }
    }
}
