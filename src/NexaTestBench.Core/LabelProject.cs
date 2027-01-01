using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace NexaTestBench.Core {

public enum LabelTemplate { Cognex, Printer, Combined }

public static class LabelProject
{
    public static string Title(LabelTemplate type) => type switch
    {
        LabelTemplate.Cognex => "Cognex 바코드 리더",
        LabelTemplate.Printer => "라벨 프린터",
        LabelTemplate.Combined => "라벨 인쇄 + Cognex 판독",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public static string Sample(LabelTemplate type)
    {
        var devices = new List<object> { new { id = "client", name = "시험 클라이언트" } };
        var links = new List<object>();
        var steps = new List<object>();
        void Device(string id, string name, int port)
        {
            devices.Add(new { id, name });
            links.Add(new { id, name, client = "client", server = id, kind = "tcp", address = $"127.0.0.1:{port}" });
        }
        void Step(string from, string to, string label, string text) =>
            steps.Add(new { t = steps.Count, from, to, label, text, check = "manual", expect = label + " 확인" });
        if (type != LabelTemplate.Cognex)
        {
            Device("zpl", "Zebra ZPL", 9100);
            Step("client","zpl","인쇄 요청","^XA^FO30,30^BCN,80,Y,N,N^FDABC123^FS^PQ1^XZ");
            steps.Add(new { t = steps.Count, at = "zpl", label = "인쇄 완료", text = "Code 128 바코드와 매수를 확인합니다." });
        }
        if (type != LabelTemplate.Printer)
        {
            Device("dmcc", "Cognex DataMan", 10023);
            Step("client","dmcc","판독 트리거","||>TRIGGER ON");
            Step("dmcc","client","판독 응답",type == LabelTemplate.Cognex ? "ABC123" : "인쇄 대기열의 첫 라벨");
            steps.Add(new { t = steps.Count, at = "client", label = "결과 비교", expect = "수신값 일치", text = "수신값과 기대값을 비교합니다." });
        }
        var profile = new
        {
            schema = "nexa-scenario/0.1", id = "label-" + type.ToString().ToLowerInvariant(), name = Title(type),
            participants = devices, links,
            modes = new[] { new { id = "listen", name = "장치 시뮬레이션", target = new[] { "client" }, hide = Array.Empty<string>(), caution = false } },
            scenarios = new[] { new { id = "label-test", name = Title(type), goal = "라벨 시험 화면에서 TCP 통신 결과를 확인합니다.", steps } }
        };
        return JsonSerializer.Serialize(profile,
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}

}
