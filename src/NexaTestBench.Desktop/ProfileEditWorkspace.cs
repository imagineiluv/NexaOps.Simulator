using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed class ProfileEditWorkspace
    {
        private readonly string _bundledFolder,_draftFolder;
        private string? _sourcePath;
        private string _sourceWritten;
        private readonly Profile? _bound;
        public ProfileEditWorkspace(string? sourcePath,string original,string bundledFolder,string draftFolder,bool repair=false,Profile? bound=null,bool blankDraft=false)
        {
            _sourcePath=sourcePath is null?null:Path.GetFullPath(sourcePath);
            _bound=bound?.NativeMapBindings is not null?bound:null;IsRepair=repair;IsBlankDraft=blankDraft;_sourceWritten=original;_bundledFolder=Path.GetFullPath(bundledFolder);_draftFolder=draftFolder;
            Draft=ProfileDraft.Read(original) ?? throw new InvalidDataException("편집할 수 없는 프로필입니다.");
            DraftPath=Path.Combine(draftFolder,sourcePath is null?(blankDraft?"blank-new.json":"new.json"):
                Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(_sourcePath!.ToUpperInvariant())))+".json");
        }
        internal NativeMapBindingSnapshot? NativeMapBindings=>_bound?.NativeMapBindings;
        internal IReadOnlyList<DraftProblem> Check()=>Draft.Check(ValidateDraft);
        private ProfileReadResult ValidateDraft(string written)
        {
            // Editor changes scenario values, not the MAP. Validate against the same immutable
            // resolved fields; recheck source bytes before actual save, never on each keystroke.
            return _bound?.NativeMapBindings is { } binding?
                ProfileFile.ReadHistoricalMap(written,binding.Evidence()):ProfileFile.Read(written);
        }
        private bool BoundSaveCurrent(string path)=>_bound is null||_sourcePath is not null&&
            string.Equals(Path.GetDirectoryName(path),Path.GetDirectoryName(_sourcePath),StringComparison.OrdinalIgnoreCase)&&
            ProfileFile.IsNativeMapCurrent(_bound,_sourcePath);
        public bool IsRepair {get;}
        internal bool IsBlankDraft {get;}
        public ProfileDraft Draft {get;private set;}
        public string DraftPath {get;}
        public string? SourcePath=>_sourcePath;
        public string? SavedPath {get;private set;}
        public bool IsBundled(string path)
        {
            string relative=PathTools.Relative(_bundledFolder,Path.GetFullPath(path));
            return !Path.IsPathRooted(relative) && relative!=".." && !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal) && !relative.StartsWith(".."+Path.AltDirectorySeparatorChar,StringComparison.Ordinal);
        }

        public string? Save(string path,Func<bool> overwrite)
        {
            try
            {
                path=Path.GetFullPath(path);
                if(IsRepair)return "복구 프로필은 원본 보호를 위해 새 이름으로 저장하세요." ;
                if(IsBundled(path))return "설치된 예제 프로필에는 저장할 수 없습니다. 다른 폴더에 복사해 저장하세요.";
                if(HasReparse(path))return "바로가기 또는 재분석 지점으로 연결된 경로에는 저장할 수 없습니다.";
                var problems=Check();
                if(problems.Count>0)return string.Join("\n",problems.Select(problem=>problem.Text));
                if(ValidateDraft(Draft.Written).Profile is null)return "프로필 검증을 통과하지 못했습니다.";
                if(File.Exists(path) && (!StringComparer.OrdinalIgnoreCase.Equals(_sourcePath,path) || File.ReadAllText(path)!=_sourceWritten) && !overwrite())
                    return "기존 파일 덮어쓰기를 취소했습니다.";
                if(!BoundSaveCurrent(path))return "Canonical MAP changed or destination is not beside original MAP. Reload or use the original directory.";
                if(ProfileFile.Save(path,Draft.Written) is string problem)return problem;
                _sourceWritten=Draft.Written;_sourcePath=SavedPath=path;Draft.MarkSaved();
                DiscardDraft();return null;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){return FileTrouble.Of(error,"다시 저장",elsewhere:true);}
        }

        // A native import is always a copy. The final move is create-only even if
        // another process creates the destination after the dialog's existence check.
                internal string? SaveNew(string path)=>SaveNewCore(path,null,null);
        internal string? SaveNewBound(string path,Profile validated,Func<bool> fresh)
        {
            if(validated.NativeMapBindings is null||validated.IsHistoricalNativeMapSnapshot||
                validated.Written!=Draft.Written||!fresh())return "Canonical MAP preview is stale; review again.";
            return SaveNewCore(path,validated,fresh);
        }
        private string? SaveNewCore(string path,Profile? validated,Func<bool>? fresh)
        {
            string? temp=null;bool owned=false;
            try
            {
                path=Path.GetFullPath(path);
                if(IsBundled(path)||HasReparse(path)||SimulatorWorkspace.LocalFolder(Path.GetDirectoryName(path)!) is not null)return "새 프로필은 설치 폴더, 네트워크 경로, 연결 경로에 저장할 수 없습니다.";
                if(File.Exists(path))return "이미 존재하는 프로필입니다. 새 이름을 선택하세요.";
                string written=Draft.Written;
                if(validated is null)
                {
                    var problems=Check();
                    if(problems.Count>0)return string.Join("\n",problems.Select(problem=>problem.Text));
                if(ValidateDraft(written).Profile is null)return "프로필 검증 실패.";
                }
                else if(validated.Written!=written||fresh?.Invoke()!=true)return "Canonical MAP preview changed.";
                temp=path+"."+Guid.NewGuid().ToString("N")+".new";
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    owned=true;byte[] bytes=new UTF8Encoding(false,true).GetBytes(written);
                    stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                }
                if(HasReparse(path))return "저장 경로가 변경되었습니다.";
                if(validated is not null&&fresh?.Invoke()!=true)return "Canonical MAP changed before save.";
                File.Move(temp,path); // .NET Framework: fails if destination exists.
                _sourceWritten=written;_sourcePath=SavedPath=path;Draft.MarkSaved();if(IsRepair)DiscardDraft();return null;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){return error.Message;}
            finally
            {
                if(owned&&temp is not null)try {if(File.Exists(temp))File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }

        private static bool HasReparse(string path)
        {
            if(File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return true;
            for(DirectoryInfo? directory=Directory.GetParent(path);directory is not null;directory=directory.Parent)
                if(directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint))return true;
            return false;
        }

        public bool RestoreDraft()
        {
            try
            {
                if(!File.Exists(DraftPath)||ProfileDraft.Read(File.ReadAllText(DraftPath)) is not { } saved)return false;
                saved.CompareWith(Draft);Draft=saved;return true;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){return false;}
        }

        public string? KeepDraft()
        {
            try{Directory.CreateDirectory(_draftFolder);return ProfileFile.Save(DraftPath,Draft.Written);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){return FileTrouble.Of(error,"다시 저장");}
        }

        public void DiscardDraft()
        {
            try { if(File.Exists(DraftPath))File.Delete(DraftPath); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        }
    }
}
