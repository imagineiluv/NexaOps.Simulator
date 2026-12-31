using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    public enum SimulatorKind { Plc, Secs }

    internal sealed record WorkspacePaths(string Folder="",string YamlPath="",string CliPath="",string EditorPath="",string LinkName="");
    internal sealed record SimulatorProcessSpec(string FileName,string WorkingDirectory,IReadOnlyList<string> Arguments);
    internal sealed record SimulatorProcessResult(int? ExitCode,bool TimedOut,string Stdout,string Stderr);
    internal sealed record SimulatorCheckResult(bool Success,int? ExitCode,string Diagnostic);
    internal sealed record SimulatorLaunchResult(int? Pid,string Message);

    internal interface ISimulatorProcessRunner
    {
        Task<SimulatorProcessResult> CheckAsync(SimulatorProcessSpec spec,TimeSpan timeout,CancellationToken token);
        int Launch(SimulatorProcessSpec spec);
    }

    /// <summary>Only the two explicit workspace operations create processes. No shell, command-string interpolation, or runtime startup.</summary>
    internal sealed class SimulatorProcessRunner : ISimulatorProcessRunner
    {
        private static ProcessStartInfo StartInfo(SimulatorProcessSpec spec) {
            var info=new ProcessStartInfo { FileName=spec.FileName,WorkingDirectory=spec.WorkingDirectory,UseShellExecute=false,Arguments=PathTools.CommandLine(spec.Arguments) };
            return info;
        }

        public async Task<SimulatorProcessResult> CheckAsync(SimulatorProcessSpec spec,TimeSpan timeout,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var info=StartInfo(spec);
            info.RedirectStandardOutput=info.RedirectStandardError=true;
            info.StandardOutputEncoding=info.StandardErrorEncoding=new UTF8Encoding(false);
            info.CreateNoWindow=true;
            using Process process=Process.Start(info)??throw new InvalidOperationException("검사 프로그램을 열지 못했습니다.");
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeout);
            Task<string> output=ReadBoundedAsync(process.StandardOutput,deadline.Token);
            Task<string> errors=ReadBoundedAsync(process.StandardError,deadline.Token);
            Task all=Task.WhenAll(process.WaitForExitAsync(deadline.Token),output,errors);
            try
            {
                await all.WaitAsync(deadline.Token).ConfigureAwait(false);
                return new(process.ExitCode,false,await output.ConfigureAwait(false),await errors.ConfigureAwait(false));
            }
            catch(OperationCanceledException)
            {
                // This process was created by this operation. Never terminate an editor or existing emulator.
                try { if(!process.HasExited)process.Kill(); }
                catch(InvalidOperationException){}
                catch(Win32Exception){}
                _=all.ContinueWith(task=>_ = task.Exception,CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
                if(token.IsCancellationRequested)throw;
                return new(null,true,"","");
            }
        }

        private static async Task<string> ReadBoundedAsync(StreamReader stream,CancellationToken token)
        {
            char[] buffer=new char[2048];
            var text=new StringBuilder();
            bool truncated=false;
            int read;
            while((read=await stream.ReadAsync(buffer,0,buffer.Length).WaitAsync(token).ConfigureAwait(false))>0)
            {
                int take=Math.Min(read,SimulatorWorkspace.DiagnosticLimit-text.Length);
                if(take>0)text.Append(buffer,0,take);
                if(take<read)truncated=true;
                // Continue draining both streams even after the display limit; avoid pipe backpressure.
            }
            return text+(truncated?"\n[출력 제한]":"");
        }

        public int Launch(SimulatorProcessSpec spec)
        {
            using Process process=Process.Start(StartInfo(spec))??throw new InvalidOperationException("편집기 실행 요청 실패.");
            return process.Id;
        }
    }

    internal sealed class SimulatorWorkspace
    {
        public const int DiagnosticLimit=16*1024;
        private const int FileLimit=4*1024*1024;
        private static readonly UTF8Encoding Utf8=new(false,true);
        private static readonly Regex Sensitive=new(@"(?i)\b(?:token|password|passwd|secret|authorization|api[_-]?key|credential|private[_-]?key|access[_-]?key)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        private readonly ISimulatorProcessRunner _runner;
        private byte[]? _baseline;
        private string _loadedText="";
        private bool _bom;
        public SimulatorWorkspace(SimulatorKind kind,ISimulatorProcessRunner runner){Kind=kind;_runner=runner;}
        public SimulatorKind Kind {get;}
        public WorkspacePaths Paths {get;private set;}=new();
        public string Text {get;set;}="";
        public bool IsLoaded=>_baseline is not null;
        public bool IsDirty=>IsLoaded && Text!=_loadedText;
        public string? LastBackup {get;private set;}
        public string CliName=>Kind==SimulatorKind.Plc?"NexaEmulator.Console.exe":"NexaSimulator.Console.exe";
        public string EditorName=>Kind==SimulatorKind.Plc?"NexaEmulator.exe":"NexaSimulator.exe";

        /// <summary>Path selection does not read YAML, save settings, validate, or launch an executable.</summary>
        public string? Configure(WorkspacePaths paths)
        {
            bool different=!StringComparer.OrdinalIgnoreCase.Equals(Paths.YamlPath,paths.YamlPath)||
                           !StringComparer.OrdinalIgnoreCase.Equals(Paths.Folder,paths.Folder);
            if(different&&IsDirty)return "편집 중인 YAML을 저장하거나 다시 읽어 변경을 취소하세요.";
            Paths=paths;
            if(different){_baseline=null;_loadedText=Text="";LastBackup=null;}
            return null;
        }

        internal void DiscardEdits(){Text=_loadedText;}

        /// <summary>Returns an error for non-local, noncanonical, missing, or unexpected files.</summary>
        internal static string? LocalFile(string path,string? expectedName)
        {
            if(LocalPath(path) is string problem)return problem;
            try
            {
                if(!File.Exists(path))return "파일이 없습니다.";
                if(expectedName is not null&&!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(path),expectedName))
                    return $"정확히 {expectedName} 파일을 선택하세요.";
                if(HasReparse(path,includeFile:true))return "바로가기 및 재분석 경로는 선택할 수 없습니다.";
                return null;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){return FileTrouble.Of(error,"다시 확인",reading:true);}
        }
        internal static string? LocalFolder(string path)
        {
            if(LocalPath(path) is string problem)return problem;
            try
            {
                if(!Directory.Exists(path))return "폴더가 없습니다.";
                if(HasReparse(path,includeFile:false))return "바로가기 및 재분석 경로는 선택할 수 없습니다.";
                return null;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){return FileTrouble.Of(error,"다시 확인",reading:true);}
        }
        private static string? LocalPath(string path)
        {
            if(string.IsNullOrWhiteSpace(path))return "경로를 선택하세요.";
            try
            {
                if(!PathTools.IsFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal))return "네트워크 경로가 아닌 로컬 절대 경로가 필요합니다.";
                string full=Path.GetFullPath(path);
                string? root=Path.GetPathRoot(full);
                if(root is null||root.Length!=3||root[1]!=':'||new DriveInfo(root).DriveType==DriveType.Network)
                    return "로컬 드라이브만 사용할 수 있습니다.";
                if(full.IndexOf(':',2)>=0)return "대체 데이터 스트림은 사용할 수 없습니다.";
                return null;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return "경로가 올바르지 않습니다.";}
        }
        private static bool HasReparse(string path,bool includeFile)
        {
            if(includeFile&&File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return true;
            DirectoryInfo? parent=includeFile?Directory.GetParent(Path.GetFullPath(path)):new DirectoryInfo(Path.GetFullPath(path));
            for(;parent is not null;parent=parent.Parent)
                if(parent.Exists&&parent.Attributes.HasFlag(FileAttributes.ReparsePoint))return true;
            return false;
        }
        private string? ConfigProblem()
        {
            if(LocalFolder(Paths.Folder) is string folder)return "작업 폴더: "+folder;
            if(LocalFile(Paths.YamlPath,null) is string file)return "YAML: "+file;
            string ext=Path.GetExtension(Paths.YamlPath);
            if(!ext.Equals(".yaml",StringComparison.OrdinalIgnoreCase)&&!ext.Equals(".yml",StringComparison.OrdinalIgnoreCase))return "YAML (*.yaml, *.yml) 파일이 필요합니다.";
            string relative=PathTools.Relative(Paths.Folder,Paths.YamlPath);
            if(Path.IsPathRooted(relative)||relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
                return "YAML은 선택한 작업 폴더 안에 있어야 합니다.";
            return null;
        }
        private static byte[] ReadFile(string path)
        {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length>FileLimit)throw new InvalidDataException("4MB보다 큰 YAML은 여기에서 편집할 수 없습니다.");
            var data=new byte[checked((int)stream.Length)];
            stream.ReadExactly(data);
            return data;
        }
        public string? Load()
        {
            if(ConfigProblem() is string problem)return problem;
            try
            {
                byte[] bytes=ReadFile(Paths.YamlPath);
                bool bom=bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble());
                string decoded=Utf8.GetString(bytes,bom?3:0,bytes.Length-(bom?3:0));
                _baseline=bytes;_bom=bom;_loadedText=Text=decoded;LastBackup=null;
                return null;
            }
            catch(DecoderFallbackException){return "UTF-8 YAML 파일만 편집할 수 있습니다.";}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException){return FileTrouble.Of(error,"다시 읽기",reading:true);}
        }
        private string? DiskProblem()
        {
            if(ConfigProblem() is string problem)return problem;
            if(_baseline is null)return "먼저 YAML을 읽으세요.";
            try { return ReadFile(Paths.YamlPath).AsSpan().SequenceEqual(_baseline)?null:"다른 프로그램에서 YAML이 변경되었습니다. 다시 읽고 비교하세요."; }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException){return FileTrouble.Of(error,"다시 읽기",reading:true);}
        }
        /// <summary>Read-only snapshot for offline compatibility inspection; never loads, saves or launches anything.</summary>
        internal string? SnapshotForInspection(out string text)
        {
            text="";
            if(!IsLoaded)return "YAML을 먼저 읽으세요.";
            if(IsDirty)return "저장하지 않은 YAML 변경이 있습니다. 저장하거나 다시 읽으세요.";
            if(DiskProblem() is not null)return "YAML 파일이 외부에서 변경되었거나 경로를 사용할 수 없습니다. 다시 읽으세요.";
            text=Text;return null;
        }
        public string? Save()
        {
            if(DiskProblem() is string problem)return problem;
            if(!IsDirty)return null;
            string full=Path.GetFullPath(Paths.YamlPath);
            string temp=full+"."+Guid.NewGuid().ToString("N")+".tmp";
            string backup=full+"."+Guid.NewGuid().ToString("N")+".bak";
            try
            {
                byte[] content=Utf8.GetBytes(Text);
                byte[] bytes=_bom?Encoding.UTF8.GetPreamble().Concat(content).ToArray():content;
                if(bytes.Length>FileLimit)return "YAML 편집 한도(4MB)를 넘었습니다.";
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
                {
                    stream.Write(bytes,0,bytes.Length);stream.Flush(flushToDisk:true);
                }
                // Block in-place external writers during comparison and replacement. Preserve concurrent rename content in the unique backup.
                using(var guard=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
                {
                    if(guard.Length!=_baseline!.Length)return "다른 프로그램에서 YAML이 변경되었습니다. 저장을 중단했습니다.";
                    var seen=new byte[_baseline.Length];guard.ReadExactly(seen);
                    if(!seen.AsSpan().SequenceEqual(_baseline))return "다른 프로그램에서 YAML이 변경되었습니다. 저장을 중단했습니다.";
                    File.Replace(temp,full,backup);
                }
                LastBackup=backup;
                if(!ReadFile(backup).AsSpan().SequenceEqual(_baseline))
                {
                    _baseline=null;
                    return $"동시에 교체된 외부 내용이 백업에 보존되었습니다: {backup}. 저장 결과를 확인하고 다시 읽으세요.";
                }
                _baseline=bytes;_loadedText=Text;
                return null;
            }
            catch(EncoderFallbackException){return "UTF-8로 저장할 수 없는 문자가 있습니다.";}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException){return FileTrouble.Of(error,"다시 저장");}
            finally {try {if(File.Exists(temp))File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        private SimulatorProcessSpec Spec(string executable,IReadOnlyList<string> args)=>new(Path.GetFullPath(executable),Path.GetDirectoryName(Path.GetFullPath(executable))!,args);
        private string? ReadyFor(string executable,string expected)
        {
            if(IsDirty)return "저장하지 않은 YAML 변경이 있습니다. 저장하거나 다시 읽으세요.";
            return DiskProblem()??LocalFile(executable,expected);
        }
        public async Task<SimulatorCheckResult> CheckAsync(CancellationToken token)
        {
            if(ReadyFor(Paths.CliPath,CliName) is string error)return new(false,null,error);
            var spec=Spec(Paths.CliPath,new[]{Path.GetFullPath(Paths.YamlPath),"--check","--strict"});
            try
            {
                byte[] checkedBytes=_baseline!.ToArray();
                string checkedText=Text;
                var result=await _runner.CheckAsync(spec,TimeSpan.FromSeconds(30),token);
                if(result.TimedOut)return new(false,null,"검사 제한 시간 30초 초과. 이 검사 프로세스에만 종료를 요청했습니다.");
                if(!File.Exists(spec.Arguments[0])||!ReadFile(spec.Arguments[0]).AsSpan().SequenceEqual(checkedBytes))
                    return new(false,result.ExitCode,"검사 중 YAML이 변경되었습니다. 다시 읽은 뒤 검사하세요.");
                bool success=result.ExitCode==0;
                string report=SafeDiagnostic(checkedText,result.Stdout,result.Stderr);
                return new(success,result.ExitCode,$"{(success?"검사 통과":"검사 실패")} (exit {result.ExitCode?.ToString()??"?"})\n"+report);
            }
            catch(OperationCanceledException){return new(false,null,"검사를 취소했습니다.");}
            catch(Exception exception) when(exception is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or InvalidDataException)
            {return new(false,null,"검사 프로그램을 실행하지 못했거나 결과를 읽을 수 없습니다. "+exception.GetType().Name);}
        }
        private static string SafeDiagnostic(string yaml,string stdout,string stderr)
        {
            try
            {
                // YAML supports aliases and block scalars; without parsing all of them, robust token-value
                // redaction cannot be guaranteed. Suppress raw CLI text completely for sensitive configurations.
                if(Sensitive.IsMatch(yaml))return "비밀 설정이 포함된 YAML이라 명령줄의 원문 출력을 표시하거나 저장하지 않습니다.";
                var output=new StringBuilder();
                foreach(string stream in new[]{stdout,stderr})
                {
                    var span=stream.AsSpan(0,Math.Min(stream.Length,DiagnosticLimit));
                    foreach(string line in span.ToString().Split('\n'))
                    {
                        string safe=Sensitive.IsMatch(line)?"[민감한 진단 행 숨김]":line;
                        int room=DiagnosticLimit-output.Length;
                        if(room<=0)return output+"\n[출력 제한]";
                        if(safe.Length+1>room){output.Append(safe,0,Math.Min(safe.Length,room));return output+"\n[출력 제한]";}
                        output.AppendLine(safe);
                    }
                }
                return output.ToString();
            }
            catch(RegexMatchTimeoutException){return "안전하게 표시할 수 없는 진단 출력은 숨겼습니다.";}
        }
        public SimulatorLaunchResult OpenEditor()
        {
            if(ReadyFor(Paths.EditorPath,EditorName) is string error)return new(null,error);
            if(Kind==SimulatorKind.Secs&&(string.IsNullOrWhiteSpace(Paths.LinkName)||Paths.LinkName.Length>128||
                Paths.LinkName.StartsWith("-",StringComparison.Ordinal)||Paths.LinkName.Any(char.IsControl)))
                return new(null,"SECS YAML의 링크 이름(secs[].name)을 정확히 입력하세요.");
            try
            {
                string path=Path.GetFullPath(Paths.YamlPath);
                IReadOnlyList<string> args=Kind==SimulatorKind.Plc?new[]{"--edit-only",path}:new[]{"--edit-only",path,"--link",Paths.LinkName};
                int pid=_runner.Launch(Spec(Paths.EditorPath,args));
                return new(pid,$"설정 전용 편집기 실행 요청 (PID {pid}). 연결/장치 시작 요청 없음. 편집기 저장 후 YAML을 다시 읽으세요.");
            }
            catch(Exception exception) when(exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {return new(null,"편집기 실행 요청 실패: "+exception.GetType().Name);}
        }
        public string ExecutableStatus(string path,string expected)
        {
            if(LocalFile(path,expected) is string problem)return problem;
            try {string? version=FileVersionInfo.GetVersionInfo(path).FileVersion;return string.IsNullOrWhiteSpace(version)?"파일 있음 · 버전 정보 없음":"파일 버전 "+version;}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or Win32Exception){return "파일 있음 · 버전 확인 실패";}
        }
    }

    internal sealed class SimulatorWorkspacePreferences
    {
        public WorkspacePaths Plc {get;set;}=new();
        public WorkspacePaths Secs {get;set;}=new();
        public static SimulatorWorkspacePreferences Load(string path)
        {
            try
            {
                if(File.Exists(path)&&new FileInfo(path).Length<256*1024&&JsonSerializer.Deserialize<SimulatorWorkspacePreferences>(File.ReadAllText(path)) is { } value)
                {
                    value.Plc??=new();value.Secs??=new();return value;
                }
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){}
            return new();
        }
        public string? Save(string path)
        {
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                File.WriteAllText(temp,JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true}),new UTF8Encoding(false));
                Bcl.Replace(temp,path);
                return null;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){return "경로 설정을 저장하지 못했습니다: "+error.GetType().Name;}
            finally {try{if(File.Exists(temp))File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        public string CoderYaml()
        {
            var lines=new List<string>{"simulators:"};
            if(LocalYaml(Plc.YamlPath))lines.Add("  plcSettings: "+Quote(Plc.YamlPath));
            if(LocalYaml(Secs.YamlPath))lines.Add("  secsSettings: "+Quote(Secs.YamlPath));
            return lines.Count==1?"# PLC 또는 SECS의 YAML 설정 파일을 선택하세요.":string.Join("\n",lines);
            static bool LocalYaml(string path)=>SimulatorWorkspace.LocalFile(path,null) is null &&
                (Path.GetExtension(path).Equals(".yaml",StringComparison.OrdinalIgnoreCase)||Path.GetExtension(path).Equals(".yml",StringComparison.OrdinalIgnoreCase));
            static string Quote(string text)=>"'"+text.Replace("'","''")+"'";
        }
    }
}
