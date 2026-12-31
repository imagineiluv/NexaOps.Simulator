using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using NexaTestBench.Core;
using static NexaTestBench.Shared.RepeatedSecsFixture;

namespace NexaTestBench.Shared
{
    public static class DynamicSecsFixture
    {
        public const string SourceHash="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        public static string SelectedSmd(string source=NativeSmd)
        {
            XElement selected=XDocument.Parse(source).Root!.Elements().Single(x=>x.Element("Header")!.Element("MessageName")!.Value=="Event");
            return new XElement("SECSMessage",selected).ToString(SaveOptions.DisableFormatting);
        }

        public static JsonNode DynamicDocument(bool values=false)
        {
            if(!NativeSecsShapeContract.TryCreate(SelectedSmd(),SourceHash,"Event",values,out var contract,out string? problem))
                throw new System.InvalidOperationException(problem);
            JsonNode doc=JsonNode.Parse(Document("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"0\"]]"))!;
            doc["links"]![0]!["options"]=new JsonArray(new JsonArray("SECS role","host"));
            JsonNode step=doc["scenarios"]![0]!["steps"]![0]!;
            step.AsObject().Remove("items");
            step["secsMatch"]="nativeShape";
            step["secsValues"]=values;
            step["secsNative"]=contract!.ToJson();
            step["src"]="synthetic.scenario.yaml #steps[0]; reference synthetic.smd sha256:"+SourceHash;
            doc["messages"]!["S6F11"]!["body"]=contract.Descriptor;
            return doc;
        }
    }
}