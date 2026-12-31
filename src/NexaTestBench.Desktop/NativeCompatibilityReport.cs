using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Design;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed record NativeCompatibilitySetting(string Path,string Value,bool Explicit,NativeSettingStatus Status,string Detail)
    {
        public string Origin=>Explicit?"YAML":"기본값";
        public string StatusText=>Status switch
        {
            NativeSettingStatus.MappedTransport=>"사용 가능",
            NativeSettingStatus.ReferenceOnly=>"참고만",
            NativeSettingStatus.Unsupported=>"지원 안 함",
            NativeSettingStatus.ReadOnly=>"보기만",
            _=>"잘못된 값",
        };
        public VisualTone Tone=>Status switch
        {
            NativeSettingStatus.MappedTransport=>VisualTone.Success,
            NativeSettingStatus.ReferenceOnly=>VisualTone.Info,
            NativeSettingStatus.Unsupported=>VisualTone.Warning,
            NativeSettingStatus.ReadOnly=>VisualTone.Neutral,
            _=>VisualTone.Danger,
        };
    }
    internal sealed record NativeCompatibilityDiagnostic(string Code,string Path,NativeConfigSeverity Severity,string Message)
    {
        public string SeverityText=>Severity switch{NativeConfigSeverity.Error=>"오류",NativeConfigSeverity.Blocker=>"사용 불가",_=>"주의"};
        public VisualTone Tone=>Severity==NativeConfigSeverity.Warning?VisualTone.Warning:VisualTone.Danger;
    }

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

        /// <summary>점검 결과 한 마디. 연결 설정만 본 결과라 "호환됨"이라고 적지 않는다.</summary>
        public string Verdict=>CanMapTransport?"연결 설정 사용 가능":"연결 설정 사용 불가";

        public static NativeCompatibilityReport From(NativeConfigInspection result)
        {
            var summary=new StringBuilder();
            if(result.CanMapTransport && result.Plc is { } plc && result.Hsms is { } hsms)
            {
                summary.AppendLine($"PLC: MC 3E 바이너리, {SideOf(plc.Role)}, {plc.Address}:{plc.Port}");
                summary.AppendLine($"SECS: HSMS {(hsms.EquipmentRole=="equipment"?"장비":"호스트")}, {SideOf(hsms.Role)}, {hsms.Address}:{hsms.Port}, Device ID {hsms.DeviceId}");
                // Core options are known timer/session keys with numeric values only.
                summary.AppendLine(string.Join(", ",hsms.Options.Where(option=>int.TryParse(option.Value,NumberStyles.None,CultureInfo.InvariantCulture,out _))
                    .Select(option=>$"{option.Name} {option.Value}{option.Unit}")));
            }
            else summary.AppendLine("사유는 문제 목록에 표시");
            summary.AppendLine("연결 설정만 비교한 결과. 에뮬레이터와 시뮬레이터의 전체 동작이 같다는 보증 아님");
            summary.Append(result.HasUnrepresentedBehavior
                ?"지원하지 않거나 참고만 하는 설정 있음. MAP, IOConfig, SMD, 워크플로우, 시나리오 파일은 열거나 적용하지 않음"
                :"지원하지 않는 설정이 목록에 없어도 전체 동작이 같다는 보증 아님");
            var settings=result.Settings.Select(setting=>new NativeCompatibilitySetting(SafePath(setting.Path),SafeValue(setting),setting.Explicit,setting.Status,setting.Detail)).ToArray();
            var diagnostics=result.Diagnostics.Select(diagnostic=>new NativeCompatibilityDiagnostic(diagnostic.Code,
                SafePath(diagnostic.Path,diagnostic.Code=="unknown-native-key"),diagnostic.Severity,diagnostic.Message)).ToArray();
            return new(result.CanMapTransport,result.HasUnrepresentedBehavior,summary.ToString(),settings,diagnostics);
        }

        private static string SideOf(LinkRole role)=>role==LinkRole.Listen?"테스터가 대기":"테스터가 접속";

        private static string SafePath(string path,bool unknown=false)
        {
            if(path=="selected endpoints")return "고른 PLC와 SECS";
            // The core reports an unrecognized YAML key in its path. A key itself can be a secret, so never echo it.
            if(!unknown&&SafeStructure.IsMatch(path))return path;
            int cut=path.LastIndexOf('.');
            if(!unknown&&cut>0&&KnownFields.Contains(path[(cut+1)..])&&SafeStructure.IsMatch(path[..cut]))return path;
            string root=path.StartsWith("emulator.yaml",StringComparison.Ordinal)?"emulator.yaml":
                path.StartsWith("simulator.yaml",StringComparison.Ordinal)?"simulator.yaml":"YAML";
            return root+" (모르는 항목, 이름 숨김)";
        }
        private static string SafeValue(NativeSetting setting)
        {
            string? raw=setting.Value;
            string field=setting.Path.Split('.').Last();
            if(setting.Status==NativeSettingStatus.Invalid)return "(잘못된 값, 숨김)";
            if(field=="token")return raw is null?"(없음)":"(숨김)";
            if(raw is null)return "(없음)";
            if(References.Contains(field))return raw.Length==0?"(없음)":"(지정됨, 열지 않음)";
            if(field=="name")return "(이름 숨김)";
            if(field is "listenAddress" or "address")return raw=="127.0.0.1"?"127.0.0.1":"(다른 주소, 숨김)";
            if(KnownFields.Contains(field)&&(int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out _)||bool.TryParse(raw,out _)))return raw;
            if(field is "role" or "mode" or "autoReply" && new[]{"equipment","host","passive","active","all","marked","off"}.Contains(raw,StringComparer.Ordinal))return raw;
            if(field=="runtimeProtocol")return "MC 3E 바이너리만";
            return "(숨김, 원본 YAML에서 확인)";
        }
    }
}
