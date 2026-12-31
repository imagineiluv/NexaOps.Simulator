using System;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;
using static NexaTestBench.Shared.DynamicSecsFixture;

namespace NexaTestBench.Core.Tests
{
    public sealed class DynamicSecsProfileTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Explicit_nativeShape_receive_profile_is_valid_without_fabricated_examples(bool values)
        {
            var read=ProfileFile.Read(DynamicDocument(values).ToJsonString());
            Assert.Empty(read.Problems);
            Assert.NotNull(read.Profile);
            var p=read.Profile!;
            Assert.Empty(p.Scenarios.Single().Steps.First().Examples(p.Messages["S6F11"]));
        }

        [Theory]
        [InlineData("items")]
        [InlineData("role")]
        [InlineData("missingRole")]
        [InlineData("send")]
        [InlineData("manual")]
        [InlineData("replay")]
        [InlineData("vary")]
        [InlineData("renew")]
        [InlineData("key")]
        [InlineData("answer")]
        [InlineData("autoReply")]
        [InlineData("missingReply")]
        [InlineData("missingFlag")]
        [InlineData("changedDigest")]
        [InlineData("source")]
        [InlineData("shape")]
        [InlineData("changedMode")]
        public void Dynamic_contract_cannot_be_silently_widened_narrowed_reused_or_sent(string kind)
        {
            JsonNode doc=DynamicDocument();
            var step=doc["scenarios"]![0]!["steps"]![0]!.AsObject();
            var message=doc["messages"]!["S6F11"]!.AsObject();
            switch(kind)
            {
                case "items":step["items"]=new JsonArray(new JsonArray("REPORTS.#","0"));break;
                case "role":doc["links"]![0]!["options"]=new JsonArray(new JsonArray("SECS role","equipment"));break;
                case "missingRole":doc["links"]![0]!.AsObject().Remove("options");break;
                case "send":doc["modes"]![0]!["target"]=new JsonArray("tc");break;
                case "manual":step["check"]="manual";break;
                case "replay":doc["scenarios"]![0]!["replay"]=true;break;
                case "vary":message["vary"]=new JsonArray("DATAID");break;
                case "renew":message["renew"]=new JsonArray("DATAID");break;
                case "key":message["key"]=new JsonArray("DATAID");break;
                case "answer":message["answer"]=new JsonArray(new JsonArray("DATAID","1"),new JsonArray("REPORTS.#","0"));break;
                case "autoReply":doc["messages"]!["S6F12"]!["answer"]=new JsonArray(new JsonArray("ACK","0"));break;
                case "missingReply":doc["scenarios"]![0]!["steps"]!.AsArray().RemoveAt(1);break;
                case "missingFlag":step.Remove("secsValues");break;
                case "changedDigest":step["secsNative"]!["snapshotSha256"]=new string('b',64);break;
                case "source":step["src"]="synthetic source with no digest";break;
                case "shape":message["body"]=new JsonArray("DATAID:U4");break;
                case "changedMode":step["secsMatch"]="exact";break;
            }
            Assert.Null(ProfileFile.Read(doc.ToJsonString()).Profile);
        }

        [Fact]
        public void Planned_dynamic_criteria_are_visible_without_snapshot_or_guessed_items()
        {
            var p=ProfileFile.Read(DynamicDocument(true).ToJsonString()).Profile!;
            var rows=MessageContent.Of(p.Scenarios.Single().Steps[0],p)!;
            Assert.Contains(rows.Rows,row=>row.Value.Contains("0~64"));
            Assert.DoesNotContain(rows.Rows,row=>row.Value.Contains("<SECSMessage")||row.Key=="REPORTS.#");
            Assert.Empty(rows.Raw);
        }

        [Fact]
        public void Editing_dynamic_body_never_generates_example_rows()
        {
            var doc=DynamicDocument();
            ProfileDraft draft=ProfileDraft.Read(doc.ToJsonString())!;
            var original=draft.StepsOf(0)[0]["secsNative"]!.DeepClone();
            JsonNode body=doc["messages"]!["S6F11"]!["body"]!.DeepClone();
            draft.Change(()=>draft.SetBody("S6F11",body));
            Assert.Null(draft.StepsOf(0)[0]["items"]);
            Assert.True(JsonNode.DeepEquals(original,draft.StepsOf(0)[0]["secsNative"]));
            Assert.NotNull(ProfileFile.Read(draft.Written).Profile);
        }
    }
}