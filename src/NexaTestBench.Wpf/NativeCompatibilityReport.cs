using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

internal sealed record NativeCompatibilitySetting(string Path,string Value,bool Explicit,NativeSettingStatus Status,string Detail)
{
    public string Origin=>Explicit?"YAML":"기본값 / 파생";
}
internal sealed record NativeCompatibilityDiagnostic(string Code,string Path,NativeConfigSeverity Severity,string Message);

/// <summary>UI-only projection: no raw YAML, unknown keys or arbitrary scalar/credential values are rendered.</summary>
internal sealed record NativeCompatibilityReport(bool CanMapTransport,bool HasUnrepresentedBehavior,string Summary,
    IReadOnlyList<NativeCompatibilitySetting> Settings,IReadOnlyList<NativeCompatibilityDiagnostic> Diagnostics)
{
    private static readonly HashSet<string> KnownFields=new(StringComparer.Ordinal)
    {
        "name","listenAddress","port","mapFile","ioConfigFile","ioDriverName","workflowFolder","enabled","writeInitValues",
        "snapshotFile","runtimeProtocol","role","mode","address","deviceId","smdFile","autoReply","scenarioFolder","t3","t5","t6","t7","t8",
        "linkTest","sendS1F13","logs","remote","folder","keepDays","intervalRuns","reads","token"
    };
    private static readonly HashSet<string> References=new(StringComparer.Ordinal)
    {
        "mapFile","ioConfigFile","ioDriverName","workflowFolder","snapshotFile","smdFile","scenarioFolder","folder"
    };
    private static readonly Regex SafeStructure=new(@"^(emulator\.yaml|simulator\.yaml)(?:\.(devices|secs)(?:\[\d{1,5}\])?|\.(logs|remote))?$",
        RegexOptions.CultureInvariant|RegexOptions.Compiled,TimeSpan.FromMilliseconds(100));

    public static NativeCompatibilityReport From(NativeConfigInspection result)
    {
        var summary=new StringBuilder();
        summary.AppendLine(result.CanMapTransport
            ?"CanMapTransport = true · 연결 설정 매핑 가능 후보 (not full parity)"
            :"CanMapTransport = false · 연결 설정 매핑 불가 (not full parity)");
        summary.AppendLine("전송 방식 후보만 표시합니다. 원본 PLC/SECS 동작 전체와 동일하지 않으며 설정 반영, 연결, 실행은 하지 않았습니다.");
        if(result.CanMapTransport && result.Plc is { } plc && result.Hsms is { } hsms)
        {
            summary.AppendLine($"PLC: {plc.Protocol} / {plc.Frame} / {plc.Role} / {plc.Address}:{plc.Port}");
            summary.AppendLine($"HSMS: {hsms.EquipmentRole} / {hsms.Role} / {hsms.Address}:{hsms.Port} / Device ID {hsms.DeviceId}");
            // Core options are known timer/session keys with numeric values only.
            summary.AppendLine(string.Join(" · ",hsms.Options.Where(option=>int.TryParse(option.Value,NumberStyles.None,CultureInfo.InvariantCulture,out _))
                .Select(option=>$"{option.Name}: {option.Value}")));
        }
        summary.AppendLine(result.HasUnrepresentedBehavior
            ?"미지원 동작 및 참조 전용 항목이 있습니다. MAP/IOConfig/SMD/워크플로우·시나리오 파일은 열거나 적용하지 않았습니다."
            :"미지원 항목이 표시되지 않아도 완전한 동작 동일성을 보증하지 않습니다.");
        var settings=result.Settings.Select(setting=>new NativeCompatibilitySetting(SafePath(setting.Path),SafeValue(setting),setting.Explicit,setting.Status,setting.Detail)).ToArray();
        var diagnostics=result.Diagnostics.Select(diagnostic=>new NativeCompatibilityDiagnostic(diagnostic.Code,
            SafePath(diagnostic.Path,diagnostic.Code=="unknown-native-key"),diagnostic.Severity,diagnostic.Message)).ToArray();
        return new(result.CanMapTransport,result.HasUnrepresentedBehavior,summary.ToString(),settings,diagnostics);
    }

    private static string SafePath(string path,bool unknown=false)
    {
        if(path=="selected endpoints")return path;
        // The core reports an unrecognized YAML key in its path. A key itself can be a secret, so never echo it.
        if(!unknown&&SafeStructure.IsMatch(path))return path;
        int cut=path.LastIndexOf('.');
        if(!unknown&&cut>0&&KnownFields.Contains(path[(cut+1)..])&&SafeStructure.IsMatch(path[..cut]))return path;
        string root=path.StartsWith("emulator.yaml",StringComparison.Ordinal)?"emulator.yaml":
            path.StartsWith("simulator.yaml",StringComparison.Ordinal)?"simulator.yaml":"native YAML";
        return root+".[unknown field withheld]";
    }
    private static string SafeValue(NativeSetting setting)
    {
        string? raw=setting.Value;
        string field=setting.Path.Split('.').Last();
        if(setting.Status==NativeSettingStatus.Invalid)return "[rejected value withheld]";
        if(field=="token")return raw is null?"(not set)":"[redacted]";
        if(raw is null)return "(not set)";
        if(References.Contains(field))return raw.Length==0?"(not set)":"[reference present · not opened]";
        if(field=="name")return "[identifier withheld]";
        if(field is "listenAddress" or "address")return raw=="127.0.0.1"?"127.0.0.1":"[other address withheld]";
        if(KnownFields.Contains(field)&&(int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out _)||bool.TryParse(raw,out _)))return raw;
        if(field is "role" or "mode" or "autoReply" && new[]{"equipment","host","passive","active","all","marked","off"}.Contains(raw,StringComparer.Ordinal))return raw;
        if(field=="runtimeProtocol")return "MC3E binary only";
        return "[value withheld · inspect original YAML]";
    }
}
