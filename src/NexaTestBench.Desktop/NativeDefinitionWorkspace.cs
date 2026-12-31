using System;
using System.IO;
using System.Text;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed record NativeDefinition(string Path,bool Generated,NativeCatalog Catalog);

    // A native catalog for optional workflow authoring; never modifies the profile or transport.
    // Blank selection means a stock, synthetic example, not an actual equipment address mapping.
    internal sealed class NativeDefinitionWorkspace
    {
        private readonly string _root,_folder,_selection,_default; private readonly string? _profilePath,_reference; private const string DefaultChoice="@default";
        private readonly bool _plc,_canonical; private readonly Profile _profile;
        internal NativeDefinitionWorkspace(string dataFolder,LinkSetup setup,string? profilePath=null)
        {
            _profile=setup.Profile;_plc=setup.Link.Kind=="mc3e";_canonical=_plc&&setup.Profile.NativeMapBindings?.ForLink(setup.Link.Id) is {Count:>0};
            if(!_plc&&setup.Link.Kind!="hsms")throw new ArgumentException("PLC/SECS only",nameof(setup));
            _root=Path.GetFullPath(dataFolder); _profilePath=profilePath; _reference=setup.Link.NativeDefinition;
            var key=Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(setup.Key)));
            _folder=Path.Combine(_root,"native-definitions",key);
            _selection=Path.Combine(_folder,"selected.txt");
            _default=Path.Combine(_folder,_plc?"default-plc-map.xml":"default-secs.smd");
        }
        internal bool IsCanonical=>_canonical;
        internal NativeMapSourceInspection CanonicalInspection()=>ProfileFile.InspectNativeMap(_profile,_profilePath!);
        internal static string StateText(NativeMapSourceState state)=>state switch
        {
            NativeMapSourceState.Current=>"현재 승인된 MAP과 일치",
            NativeMapSourceState.BytesChanged=>"MAP 파일 내용 변경 (참조 자료형/주소 차이 없음, 재승인 필요)",
            NativeMapSourceState.BindingsChanged=>"MAP 참조 주소/자료형 변경 (재승인 필요)",
            NativeMapSourceState.Missing=>"원본 MAP 또는 프로필 파일 없음",
            NativeMapSourceState.UnsafeLocation=>"허용되지 않는 네트워크/연결 경로 또는 링크 파일",
            NativeMapSourceState.Invalid=>"MAP 형식, 참조 항목 또는 크기 오류",
            NativeMapSourceState.Unavailable=>"MAP 읽기 실패 (권한/잠금 확인)",
            NativeMapSourceState.Historical=>"과거 기록용 MAP (실행 금지)",
            _=>"MAP 단일 참조 프로필 아님"
        };
        internal static string RevisionDetails(NativeMapSourceInspection value,int limit=30)
        {
            var lines=new System.Collections.Generic.List<string>{StateText(value.State),
                "승인 MAP SHA256: "+(value.StoredMapSha256??"확인 불가"),"현재 MAP SHA256: "+(value.ObservedMapSha256??"확인 불가"),
                "승인 바인딩: "+(value.StoredBindingRevision??"확인 불가"),"현재 바인딩: "+(value.ObservedBindingRevision??"확인 불가")};
            foreach(var change in System.Linq.Enumerable.Take(value.Changes,limit))lines.Add(change.Alias+": "+change.Before+" → "+change.After);
            if(value.Changes.Count>limit)lines.Add("외 "+(value.Changes.Count-limit)+"개 변경 항목 (전체는 연결 설정에서 확인)");
            return string.Join("\n",lines);
        }
        // Full paths are local display only: never copied to profile, logs, or exported evidence.
        internal string CanonicalDetailsText()
        {
            var snapshot=CanonicalInspection();
            bool current=snapshot.State==NativeMapSourceState.Current&&ProfileFile.IsSourceCurrent(_profile,_profilePath!);
            return "프로필: "+_profilePath+"\n원본 MAP: "+EffectivePath+
                "\n프로필 및 MAP 현재성: "+(current?"일치":"변경/읽기 오류 (검토 필요)")+"\n"+RevisionDetails(snapshot,5000);
        }
        internal bool IsCanonicalCompanion(string selected)=>_canonical&&string.Equals(Path.GetFullPath(selected),Path.GetFullPath(EffectivePath),StringComparison.OrdinalIgnoreCase);

        internal string SelectedPath
        {
            get
            {
                if(!File.Exists(_selection)&&!Directory.Exists(_selection))return "";
                return NativeImportFileReader.Read(_selection,".txt").Content;
            }
        }
        internal string DefaultPath=>_default;
        internal string EffectivePath
        {
            get
            {
                if(_canonical)return Path.Combine(Path.GetDirectoryName(_profilePath!)!,_reference!);
                var selected=SelectedPath;
                if(selected==DefaultChoice)return _default;
                if(selected.Length>0)return selected;
                if(string.IsNullOrWhiteSpace(_reference))return _default;
                if(_profilePath is null||!System.Text.RegularExpressions.Regex.IsMatch(_reference!,@"^[a-zA-Z0-9_\-.]{1,150}$")||_reference is "." or "..")
                    throw new InvalidDataException("Invalid profile-relative MAP/SMD filename.");
                return Path.Combine(Path.GetDirectoryName(_profilePath)!,_reference!);
            }
        }
        private void Prepare()
        {
            if(!Directory.Exists(_root))
            {
                string parentRoot=Path.GetDirectoryName(_root)!;
                if(SimulatorWorkspace.LocalFolder(parentRoot) is string parentProblem)throw new InvalidDataException(parentProblem);
                Directory.CreateDirectory(_root);
            }
            if(SimulatorWorkspace.LocalFolder(_root) is string rootError)throw new InvalidDataException(rootError);
            string parent=Path.GetDirectoryName(_folder)!;
            Directory.CreateDirectory(parent);
            if(SimulatorWorkspace.LocalFolder(parent) is string parentError)throw new InvalidDataException(parentError);
            Directory.CreateDirectory(_folder);
            if(SimulatorWorkspace.LocalFolder(_folder) is string folderError)throw new InvalidDataException(folderError);
        }
        private NativeDefinition Read(string path,bool generated)
        {
            var snapshot=_plc?NativeImportFileReader.Read(path,".xml"):NativeImportFileReader.Read(path,".xml",".smd");
            var catalog=_plc?NativeSettingsCatalog.Plc(snapshot.Content,null,null):NativeSettingsCatalog.Secs(snapshot.Content);
            return new(path,generated,catalog);
        }
        private NativeDefinition EnsureDefault()
        {
            Prepare();
            if(!File.Exists(_default))
            {
                var assembly=typeof(NativeDefinitionWorkspace).Assembly;
                using var resource=assembly.GetManifestResourceStream(_plc?"NexaTestBench.DefaultPlcMap":"NexaTestBench.DefaultSecsSmd")
                    ??throw new InvalidDataException("Default template missing.");
                // Publish only a complete new file. Never overwrite a user-edited or existing default.
                string temporary=Path.Combine(_folder,Guid.NewGuid().ToString("N")+".tmp");
                try
                {
                    using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {resource.CopyTo(output);output.Flush(true);}
                    try{File.Move(temporary,_default);}catch(IOException) when(File.Exists(_default)){}
                }
                finally{if(File.Exists(temporary))File.Delete(temporary);}
            }
            return Read(_default,true);
        }
        internal NativeDefinition Ensure()
        {
            string path=EffectivePath;
            return StringComparer.OrdinalIgnoreCase.Equals(path,_default)?EnsureDefault():Read(path,false);
        }
        internal void Select(string path)
        {
            if(_canonical)throw new InvalidDataException("Canonical MAP is defined by the profile; an override is not allowed.");
            // A malformed existing local selection remains selected. Only an explicit reset may use a default.
            if(SimulatorWorkspace.LocalFile(path,null) is string problem)throw new InvalidDataException(problem);
            WriteSelection(path);
            Read(path,false);
        }
        private void WriteSelection(string path)
        {
            Prepare();
            string temporary=Path.Combine(_folder,Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                File.WriteAllText(temporary,path,new UTF8Encoding(false));
                if(File.Exists(_selection))
                {
                    if(SimulatorWorkspace.LocalFile(_selection,null) is string problem)throw new InvalidDataException(problem);
                    File.Replace(temporary,_selection,null);
                }
                else File.Move(temporary,_selection);
            }
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        internal void UseDefault()
        {
            if(_canonical)throw new InvalidDataException("Canonical MAP requires its explicit companion, not a default.");
            EnsureDefault(); WriteSelection(DefaultChoice);
        }
    }
}