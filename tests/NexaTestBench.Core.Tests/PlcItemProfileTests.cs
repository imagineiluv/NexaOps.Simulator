using System;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class PlcItemProfileTests
    {
        private static JsonObject Fixture()
        {
            return JsonNode.Parse(@"{
                ""schema"":""nexa-scenario/0.1"",
                ""id"":""typed"",""name"":""Typed PLC"",
                ""participants"":[{""id"":""hcm"",""name"":""HCM""},{""id"":""plc"",""name"":""PLC""}],
                ""modes"":[{""id"":""listener"",""name"":""HCM test"",""target"":[""hcm""],""hide"":[],""caution"":false},
                           {""id"":""dial"",""name"":""PLC test"",""target"":[""plc""],""hide"":[],""caution"":false}],
                ""links"":[{""id"":""mc"",""name"":""PLC"",""client"":""hcm"",""server"":""plc"",""kind"":""mc3e"",""address"":""127.0.0.1:12345"",""signals"":true}],
                ""signals"":{""ready"":""B1A0""},
                ""plcItems"":{
                     ""lot"":{""address"":""D2001"",""representation"":""A"",""points"":10},
                     ""wordBit"":{""address"":""W1000.A"",""representation"":""BIT"",""points"":1},
                     ""count"":{""address"":""D1023"",""representation"":""I"",""points"":2},
                     ""scaled"":{""address"":""W1001"",""representation"":""SI"",""points"":1,""multiplier"":0.1}},
                ""scenarios"":[{""id"":""P"",""name"":""PLC test"",""steps"":[
                    {""t"":0,""from"":""hcm"",""to"":""plc"",""plcItem"":""lot"",""plcValue"":""LOT-001"",""text"":""Set LOT"",""expect"":""LOT matches"",""limit"":""5초""},
                    {""t"":1,""from"":""plc"",""to"":""hcm"",""plcItem"":""lot"",""plcValue"":"""",""text"":""Clear LOT"",""expect"":""LOT cleared"",""limit"":""5초""},
                    {""t"":2,""from"":""plc"",""to"":""hcm"",""plcItem"":""wordBit"",""plcValue"":""1"",""text"":""Word bit"",""expect"":""Word bit set"",""limit"":""5초""},
                    {""t"":3,""from"":""hcm"",""to"":""plc"",""sig"":""ready"",""on"":true,""text"":""Ready"",""expect"":""Ready set""}]}]
                }")!.AsObject();
        }

        private static Profile Parse(JsonObject root)
        {
            ProfileReadResult result = ProfileFile.Read(root.ToJsonString());
            Assert.Empty(result.Problems);
            return Assert.IsType<Profile>(result.Profile);
        }

        [Fact]
        public void Typed_items_are_loss_checked_and_have_separate_bit_only_signals()
        {
            Profile profile = Parse(Fixture());
            Assert.Equal(new[] { "ready" }, profile.Signals.Keys);
            PlcItemDefinition lot = profile.PlcItems["lot"];
            Assert.Equal("D2001", lot.Address);
            Assert.Equal(2001, lot.Start);
            Assert.Equal(10, lot.WordCount);
            Assert.Null(lot.BitOffset);
            Assert.Equal("LOT-001", lot.Decode(lot.Encode("LOT-001")));
            Assert.Equal("", lot.Decode(lot.Encode("")));
            PlcItemDefinition bit = profile.PlcItems["wordBit"];
            Assert.True(bit.IsWordBit);
            Assert.Equal(0x1000, bit.Start);
            Assert.Equal(10, bit.BitOffset);
            Assert.Equal((ushort)0x400, Assert.Single(bit.Encode("1")));
            Assert.Equal("1", bit.Decode(new ushort[] { 0x4400 }));
            Assert.Equal("0", bit.Decode(new ushort[] { 0x4000 }));
            Assert.Equal("1234", profile.PlcItems["count"].Decode(profile.PlcItems["count"].Encode("1234")));
            Assert.Equal("-12.3", profile.PlcItems["scaled"].Decode(profile.PlcItems["scaled"].Encode("-12.3")));
            Assert.Equal(Parse(Fixture()).PlcItems["lot"], lot);
        }

        [Fact]
        public void Typed_steps_follow_actual_mc_roles_and_require_confirmation()
        {
            Profile profile = Parse(Fixture());
            var listen = new ScenarioPlan(profile, profile.Modes[0], profile.Scenarios[0]);
            var dial = new ScenarioPlan(profile, profile.Modes[1], profile.Scenarios[0]);
            Assert.Equal(StepKind.Auto, listen.KindOf(0));
            Assert.Equal(StepKind.Send, listen.KindOf(1));
            Assert.Equal(StepKind.Send, listen.KindOf(2));
            Assert.Equal(StepKind.Send, dial.KindOf(0));
            Assert.Equal(StepKind.Auto, dial.KindOf(2));
            Assert.Single(listen.Links);
            Assert.All(listen.Visible.Take(3), i => Assert.Equal("mc", Assert.Single(ScenarioPlan.LinksOf(profile, listen.Mode, listen.Scenario.Steps[i])).Id));
            Assert.Equal("lot = LOT-001", StepText.NameOf(listen.Scenario.Steps[0], profile));
            Assert.NotNull(listen.SkipProblem(0));
        }

        [Fact]
        public void Multiple_active_signal_links_cannot_alias_a_typed_workflow()
        {
            JsonObject root = Fixture();
            root["participants"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""aux"",""name"":""Other PLC""}"));
            root["links"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""second"",""name"":""Other"",""client"":""hcm"",""server"":""aux"",""kind"":""mc3e"",""address"":""127.0.0.1:23456"",""signals"":true}"));
            root["scenarios"]![0]!["steps"]!.AsArray().RemoveAt(3);
            ProfileReadResult result = ProfileFile.Read(root.ToJsonString());
            Assert.Null(result.Profile);
            Assert.True(result.CanRepair);
        }
        [Theory]
        [InlineData("D-1","A",10)]
        [InlineData("D2001","I",3)]
        [InlineData("M100","I",1)]
        [InlineData("W1000.G","BIT",1)]
        [InlineData("W1000","BIT",1)]
        [InlineData("WFFFFFF.F","BIT",2)]
        public void Invalid_item_address_or_width_is_repairable_but_not_runnable(string address, string representation, int points)
        {
            JsonObject root = Fixture();
            root["plcItems"]!["lot"]!["address"] = address;
            root["plcItems"]!["lot"]!["representation"] = representation;
            root["plcItems"]!["lot"]!["points"] = points;
            ProfileReadResult result = ProfileFile.Read(root.ToJsonString());
            Assert.Null(result.Profile);
            Assert.True(result.CanRepair);
            Assert.Contains(result.Problems, p => p.Contains("plcItems"));
        }

        [Fact]
        public void Bad_typed_values_and_unconfirmed_remote_word_bit_write_are_blocked()
        {
            JsonObject root = Fixture();
            var rows = root["scenarios"]![0]!["steps"]!.AsArray();
            rows[0]!["plcValue"] = new string('A',21);
            Assert.Null(ProfileFile.Read(root.ToJsonString()).Profile);
            rows[0]!["plcValue"] = "LOT";
            rows[2]!["from"] = "hcm";
            rows[2]!["to"] = "plc";
            var read = ProfileFile.Read(root.ToJsonString());
            Assert.Null(read.Profile);
            Assert.Contains(read.Problems, p => p.Contains("word-bit"));
        }

        [Fact]
        public void Typed_field_overlap_and_early_receives_are_rejected()
        {
            JsonObject root = Fixture();
            var fields = root["plcItems"]!.AsObject();
            fields["otherBit"] = new JsonObject { ["address"] = "W1000.0", ["representation"] = "BIT", ["points"] = 1 };
            Assert.Equal(5, Parse(root).PlcItems.Count);
            fields["wholeWord"] = new JsonObject { ["address"] = "W1000", ["representation"] = "I", ["points"] = 1 };
            Assert.Contains(ProfileFile.Read(root.ToJsonString()).Problems, p => p.Contains("overlaps"));
            fields.Remove("wholeWord");
            root["scenarios"]![0]!["steps"]![0]!["early"] = true;
            Assert.Null(ProfileFile.Read(root.ToJsonString()).Profile);
        }
        [Fact]
        public void Native_array_values_and_explicit_read_only_aliases_are_validated()
        {
            JsonObject root = Fixture();
            var fields = root["plcItems"]!.AsObject();
            fields["array"] = new JsonObject { ["address"] = "B1A2", ["representation"] = "BIT", ["points"] = 3 };
            fields["cross"] = new JsonObject { ["address"] = "W1010.F", ["representation"] = "BIT", ["points"] = 3 };
            fields["alias"] = new JsonObject { ["address"] = "B1A0", ["representation"] = "BIT", ["points"] = 3 };
            Assert.Contains(ProfileFile.Read(root.ToJsonString()).Problems, p => p.Contains("overlaps"));
            fields["alias"]!["readOnly"] = true;
            var profile = Parse(root);
            Assert.True(profile.PlcItems["array"].IsBitDevice);
            Assert.Equal("011", profile.PlcItems["array"].CanonicalValue("011"));
            Assert.Equal(new ushort[]{0x8000,0x0003},profile.PlcItems["cross"].CreateMasks());
            Assert.True(profile.PlcItems["alias"].ReadOnly);
            var steps = root["scenarios"]![0]!["steps"]!.AsArray();
            steps[0]!["plcItem"]="alias";
            steps[0]!["plcValue"]="011";
            Assert.Contains(ProfileFile.Read(root.ToJsonString()).Problems, p=>p.Contains("read-only"));
        }

        [Fact]
        public void Signal_and_typed_fields_cannot_be_mixed_or_coerced()
        {
            JsonObject root = Fixture();
            var row = root["scenarios"]![0]!["steps"]![0]!;
            row["on"] = true;
            Assert.Null(ProfileFile.Read(root.ToJsonString()).Profile);
            row.AsObject().Remove("on");
            row["plcValue"] = true;
            Assert.Null(ProfileFile.Read(root.ToJsonString()).Profile);
            row["plcValue"] = "LOT";
            root["safetyOn"] = new JsonArray((JsonNode?)"lot");
            Assert.Null(ProfileFile.Read(root.ToJsonString()).Profile);
            root.AsObject().Remove("safetyOn");
            root.AsObject().Remove("signals");
            // Remove legacy bit row and leave only typed signals.
            root["scenarios"]![0]!["steps"]!.AsArray().RemoveAt(3);
            Assert.Empty(Parse(root).Signals.Keys);
        }
    }
}
