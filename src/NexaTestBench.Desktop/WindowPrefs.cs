using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed class WindowPrefs
    {
        public bool Dark {get;set;}
        public BenchDensity Density {get;set;}=BenchDensity.Standard;
        public BenchWorkspace WorkflowWorkspace {get;set;}=BenchWorkspace.Edit;
        public string? Program {get;set;}
        public Dictionary<string,string> Modes {get;set;}=new();
        public Dictionary<string,string> Opened {get;set;}=new();
        public Dictionary<string,Dictionary<string,string>> Scenarios {get;set;}=new();
        public double[]? Place {get;set;}
        public bool Maximized {get;set;}
        public int Tab {get;set;}=1;
        /// <summary>연결 화면에서 보던 구역의 이름.</summary>
        public string? ConnectionSection {get;set;}
        public double LeftPane {get;set;}=220;
        public double RightPane {get;set;}=270;
        public double CanvasZoom {get;set;}=.95;
        public int LowerTab {get;set;}=2;
        public double LowerRatio {get;set;}=.39;
        public bool EvidenceExpanded {get;set;}=true;
        public int Presentation {get;set;}
        /// <summary>결과 화면에서 고른 판정의 이름.</summary>
        public string? ResultFilter {get;set;}
        /// <summary>표마다 고른 정렬과 열 너비, 순서, 숨김. LayoutStore의 글.</summary>
        public string? Tables {get;set;}

        public static WindowPrefs Load(string path)
        {
            try
            {
                if(File.Exists(path)&&JsonSerializer.Deserialize<WindowPrefs>(File.ReadAllText(path)) is { } stored)
                {
                    if(!Enum.IsDefined(typeof(BenchDensity),stored.Density))stored.Density=BenchDensity.Standard;
                    if(stored.WorkflowWorkspace!=BenchWorkspace.Run)stored.WorkflowWorkspace=BenchWorkspace.Edit;
                    stored.Modes ??= new Dictionary<string, string>();stored.Opened ??= new Dictionary<string, string>();
                    stored.Scenarios ??= new Dictionary<string,Dictionary<string,string>>();
                    if(!Bcl.IsFinite(stored.LeftPane))stored.LeftPane=220;
                    if(!Bcl.IsFinite(stored.RightPane))stored.RightPane=270;
                    if(!Bcl.IsFinite(stored.CanvasZoom))stored.CanvasZoom=.95;
                    if(!Bcl.IsFinite(stored.LowerRatio))stored.LowerRatio=.39;
                    if(stored.Place is not {Length:4} place || place.Any(value=>!Bcl.IsFinite(value)))stored.Place=null;
                    return stored;
                }
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){}
            return new();
        }
        public string? Save(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                return ProfileFile.Save(path,JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true}));
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){return FileTrouble.Of(error,"다시 저장");}
        }
    }
}
