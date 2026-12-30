using System.IO;
using System.Text.Json;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

internal sealed class WindowPrefs
{
    public bool Dark {get;set;}
    public string? Program {get;set;}
    public Dictionary<string,string> Modes {get;set;}=[];
    public Dictionary<string,string> Opened {get;set;}=[];
    public double[]? Place {get;set;}
    public bool Maximized {get;set;}
    public int Tab {get;set;}=1;

    public static WindowPrefs Load(string path)
    {
        try
        {
            if(File.Exists(path)&&JsonSerializer.Deserialize<WindowPrefs>(File.ReadAllText(path)) is { } stored)
            {
                stored.Modes ??= [];stored.Opened ??= [];
                if(stored.Place is not {Length:4} place || place.Any(value=>!double.IsFinite(value)))stored.Place=null;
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
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){return error.Message;}
    }
}
