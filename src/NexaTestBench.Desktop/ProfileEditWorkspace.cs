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
        public ProfileEditWorkspace(string? sourcePath,string original,string bundledFolder,string draftFolder,bool repair=false)
        {
            _sourcePath=sourcePath is null?null:Path.GetFullPath(sourcePath);
            IsRepair=repair;_sourceWritten=original;_bundledFolder=Path.GetFullPath(bundledFolder);_draftFolder=draftFolder;
            Draft=ProfileDraft.Read(original) ?? throw new InvalidDataException("편집할 수 없는 프로필입니다.");
            DraftPath=Path.Combine(draftFolder,sourcePath is null?"new.json":
                Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(_sourcePath!.ToUpperInvariant())))+".json");
        }
        public bool IsRepair {get;}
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
                var problems=Draft.Check();
                if(problems.Count>0)return string.Join("\n",problems.Select(problem=>problem.Text));
                if(ProfileFile.Read(Draft.Written).Profile is null)return "프로필 검증을 통과하지 못했습니다.";
                if(File.Exists(path) && (!StringComparer.OrdinalIgnoreCase.Equals(_sourcePath,path) || File.ReadAllText(path)!=_sourceWritten) && !overwrite())
                    return "기존 파일 덮어쓰기를 취소했습니다.";
                if(ProfileFile.Save(path,Draft.Written) is string problem)return problem;
                _sourceWritten=Draft.Written;_sourcePath=SavedPath=path;Draft.MarkSaved();
                DiscardDraft();return null;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){return FileTrouble.Of(error,"다시 저장",elsewhere:true);}
        }

        // A native import is always a copy. The final move is create-only even if
        // another process creates the destination after the dialog's existence check.
        internal string? SaveNew(string path)
        {
            string? temp=null;bool owned=false;
            try
            {
                path=Path.GetFullPath(path);
                if(IsBundled(path)||HasReparse(path)||SimulatorWorkspace.LocalFolder(Path.GetDirectoryName(path)!) is not null)return "새 프로필은 설치 폴더, 네트워크 경로, 연결 경로에 저장할 수 없습니다.";
                if(File.Exists(path))return "이미 존재하는 프로필입니다. 새 이름을 선택하세요.";
                string written=Draft.Written;
                var problems=Draft.Check();
                if(problems.Count>0)return string.Join("\n",problems.Select(problem=>problem.Text));
                if(ProfileFile.Read(written).Profile is null)return "프로필 검증 실패.";
                temp=path+"."+Guid.NewGuid().ToString("N")+".new";
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    owned=true;byte[] bytes=new UTF8Encoding(false,true).GetBytes(written);
                    stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                }
                if(HasReparse(path))return "저장 경로가 변경되었습니다.";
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
