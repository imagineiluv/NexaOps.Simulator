using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    public sealed partial class BenchViewModel
    {
        internal string DataFolder=>_dataFolder;
        internal IReadOnlyList<string> ActiveSignals
        {
            get{try{return _run?.SignalsOn ?? _left;}catch(InvalidOperationException){return Array.Empty<string>();}}
        }

        internal void RestoreChoices(WindowPrefs memory)
        {
            if(ResultFilters.FirstOrDefault(choice=>$"{choice.Filter}"==memory.ResultFilter) is { } filter)ResultFilter=filter;
            foreach(var pair in memory.Opened)
            {
                if(File.Exists(pair.Value))Open(pair.Value,choose:false);
                else Notice=$"지난번 프로필을 찾을 수 없습니다: {pair.Value}";
            }
            if(Profiles.FirstOrDefault(source=>source.Profile.Id==memory.Program) is { } profile)Profile=profile;
            if(Profile is not null && memory.Modes.TryGetValue(Profile.Profile.Id,out string? id) && Modes.FirstOrDefault(mode=>mode.Id==id) is { } mode)Mode=mode;
            if(Profile is not null && Mode is not null && memory.Scenarios.TryGetValue(Profile.Profile.Id,out var choices) && choices!=null &&
                choices.TryGetValue(Mode.Id,out var scenarioId) && Scenarios.FirstOrDefault(scenario=>scenario.Id==scenarioId) is { } scenario)Scenario=scenario;
        }
        internal void RememberChoices(WindowPrefs memory)
        {
            memory.ResultFilter=$"{ResultFilter.Filter}";
            if(Profile is null||Mode is null)return;
            memory.Program=Profile.Profile.Id;
            memory.Modes[Profile.Profile.Id]=Mode.Id;
            if(Scenario is not null)
            {
                if(!memory.Scenarios.TryGetValue(Profile.Profile.Id,out var choices)||choices==null)
                    memory.Scenarios[Profile.Profile.Id]=choices=new Dictionary<string,string>();
                choices[Mode.Id]=Scenario.Id;
            }
            foreach(var source in Profiles)
            {
                if(StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(source.Path),Path.GetFullPath(ProfileFolder).TrimEnd(Path.DirectorySeparatorChar)))
                    memory.Opened.Remove(source.Profile.Id);
                else memory.Opened[source.Profile.Id]=source.Path;
            }
        }

        internal bool OpenStartupInput(string path)
        {
            if(!CanChangeSelection)return false;
            FileStream Hold(string target)
            {
                try
                {
                    var stream=new FileStream(Path.GetFullPath(target),FileMode.Open,FileAccess.Read,FileShare.Read);
                    if(stream.Length<=32L*1024*1024)return stream;
                    stream.Dispose();
                    throw new InvalidDataException("Startup file exceeds 32 MiB.");
                }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {throw new InvalidDataException("Startup file is unavailable: "+error.Message,error);}
            }
            using var input=Hold(path);
            if(RunBook.RecordIn(path) is string record)
            {
                using var receipt=Hold(record);
                return TryImportResult(record,includeWireRecords:false);
            }
            return Open(path);
        }

        internal bool OpenDropped(string path)
        {
            if(!CanChangeSelection)return false;
            if(RunBook.RecordIn(path) is string record)return TryImportResult(record);
            return Open(path);
        }
    }
}
