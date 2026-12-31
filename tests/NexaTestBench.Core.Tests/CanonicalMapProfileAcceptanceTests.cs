// Canonical MAP Phase B acceptance.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class CanonicalMapProfileAcceptanceTests
    {
        private const string Raw=@"{""schema"":""nexa-scenario/0.1"",""id"":""bound"",""name"":""Bound"",
            ""participants"":[{""id"":""client"",""name"":""Client""},{""id"":""eq"",""name"":""PLC""}],
            ""modes"":[{""id"":""target"",""name"":""Target"",""target"":[""eq""],""hide"":[], ""caution"":false}],
            ""links"":[{""id"":""plc"",""name"":""PLC"",""client"":""client"",""server"":""eq"",""kind"":""mc3e"",""address"":""127.0.0.1:57001"",""signals"":true,""nativeDefinition"":""native.xml""}],
            ""nativePlcBindings"":{""version"":1,""references"":[{""alias"":""Data.LOT"",""linkId"":""plc"",""deviceId"":""EQ01"",""block"":""Data"",""item"":""LOT"",""kind"":""typed""}]},
            ""scenarios"":[{""id"":""T"",""name"":""Write"",""steps"":[{""t"":0,""from"":""client"",""to"":""eq"",""plcItem"":""Data.LOT"",""plcValue"":""ABC"",""text"":""Lot""},{""t"":1,""at"":""eq"",""label"":""Verify"",""text"":""Verify"",""ask"":""OK?""}]}]}";
        private static NativeMapBindingSource Source(string head="18608",string representation="A",string device="EQ01",string identity="native.xml")=>
            new("plc",device,identity,Encoding.UTF8.GetBytes($@"<PLCDriver><BlockMap><Block Name=""Data"" DeviceCode=""D"" HeadDevice=""{head}"" Points=""10""><Item Name=""LOT"" Offset=""0"" Points=""10"" Representation=""{representation}""/></Block></BlockMap></PLCDriver>"));

        [Fact]
        public void Only_map_is_address_authority_and_materialized_profile_is_immutable()
        {
            var read=ProfileFile.ReadWithNativeMap(Raw,new[]{Source()});
            Assert.Empty(read.Problems);
            var profile=Assert.IsType<Profile>(read.Profile);
            Assert.Equal(Raw,profile.Written);
            Assert.DoesNotContain("D18608",profile.Written);Assert.DoesNotContain("representation",profile.Written);
            Assert.Equal("D18608",profile.PlcItems["Data.LOT"].Address);Assert.Equal(10,profile.PlcItems["Data.LOT"].Points);
            Assert.Empty(profile.Signals);Assert.NotNull(profile.NativeMapBindings);
            Assert.Throws<InvalidOperationException>(()=>{profile.PlcItems["Data.LOT"]=new PlcItemDefinition("D25000","A",10);});
            Assert.Throws<InvalidOperationException>(()=>profile.Signals.Add("new-raw","M100"));
        }

        [Fact]
        public void No_map_wrong_source_and_repeated_legacy_fields_are_rejected_without_runtime_profile()
        {
            Assert.Null(ProfileFile.Read(Raw).Profile);
            Assert.Null(ProfileFile.ReadWithNativeMap(Raw,Array.Empty<NativeMapBindingSource>()).Profile);
            Assert.Null(ProfileFile.ReadWithNativeMap(Raw,new[]{Source(identity:"another.xml")}).Profile);
            Assert.Null(ProfileFile.ReadWithNativeMap(Raw,new[]{Source(device:"OTHER")}).Profile);
            var node=JsonNode.Parse(Raw)!.AsObject();
            node["plcItems"]=new JsonObject{["Data.LOT"]=new JsonObject{["address"]="D18608",["representation"]="A",["points"]=10}};
            Assert.Null(ProfileFile.ReadWithNativeMap(node.ToJsonString(),new[]{Source()}).Profile);
        }

        [Fact]
        public void Same_profile_bytes_changed_source_address_has_different_binding_revision()
        {
            var first=Assert.IsType<Profile>(ProfileFile.ReadWithNativeMap(Raw,new[]{Source()}).Profile);
            var second=Assert.IsType<Profile>(ProfileFile.ReadWithNativeMap(Raw,new[]{Source("18609")}).Profile);
            Assert.Equal(first.Written,second.Written);
            Assert.NotEqual(first.NativeMapBindings!.EffectiveBindingRevision,second.NativeMapBindings!.EffectiveBindingRevision);
            Assert.False(first.NativeMapBindings!.IsCurrent(new[]{Source("18609")}));
            Assert.Equal("D18608",first.PlcItems["Data.LOT"].Address);
            Assert.Equal("D18609",second.PlcItems["Data.LOT"].Address);
        }

        [Fact]
        public void Exact_one_link_scope_is_required_even_if_other_link_would_be_inactive()
        {
            var node=JsonNode.Parse(Raw)!.AsObject();
            node["links"]!.AsArray().Add(JsonNode.Parse(@"{""id"":""plc2"",""name"":""PLC2"",""client"":""client"",""server"":""eq"",""kind"":""mc3e"",""address"":""127.0.0.1:57002"",""signals"":true,""nativeDefinition"":""native2.xml""}"));
            Assert.Null(ProfileFile.ReadWithNativeMap(node.ToJsonString(),new[]{Source()}).Profile);
            // Two distinct device MAPs can be captured for inspection by Phase A;
            // they must not bypass the v1 runtime one-transport admission guard.
            var a=Source();var b=new NativeMapBindingSource("plc2","EQ02","native2.xml",Encoding.UTF8.GetBytes(@"<PLCDriver><BlockMap><Block Name=""Data"" DeviceCode=""D"" HeadDevice=""20000"" Points=""10""><Item Name=""LOT"" Offset=""0"" Points=""10"" Representation=""A""/></Block></BlockMap></PLCDriver>"));
            Assert.Null(ProfileFile.ReadWithNativeMap(node.ToJsonString(),new[]{a,b}).Profile);
        }

        [Fact]
        public void Replaced_profile_directory_junction_with_identical_bytes_is_not_a_current_source()
        {
            string root=Path.Combine(Path.GetTempPath(),"nexa-native-binding-"+Guid.NewGuid().ToString("N"));
            string local=Path.Combine(root,"local"),moved=Path.Combine(root,"moved");
            Directory.CreateDirectory(local);
            string path=Path.Combine(local,"fixture.json"),map=Path.Combine(local,"native.xml");
            File.WriteAllText(path,Raw);
            File.WriteAllText(map,@"<PLCDriver><BlockMap><Block Name=""Data"" DeviceCode=""D"" HeadDevice=""18608"" Points=""10""><Item Name=""LOT"" Offset=""0"" Points=""10"" Representation=""A""/></Block></BlockMap></PLCDriver>");
            try
            {
                var current=Assert.IsType<Profile>(ProfileFile.ReadAtPath(Raw,path).Profile);
                Assert.True(ProfileFile.IsSourceCurrent(current,path));
                Directory.Move(local,moved);
                // Windows junction creation needs no elevated symbolic-link privilege. Both paths
                // are unique, synthetic test-owned directories on the same local fixed disk.
                using(var process=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "cmd.exe","/d /c mklink /J \""+local+"\" \""+moved+"\"")
                    {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true})!)
                {
                    Assert.True(process.WaitForExit(10000),"Local junction creation timed out.");
                    Assert.True(process.ExitCode==0,process.StandardError.ReadToEnd());
                }
                Assert.True(File.GetAttributes(local).HasFlag(FileAttributes.ReparsePoint));
                Assert.False(ProfileFile.IsSourceCurrent(current,path));
                Assert.Equal(NativeMapSourceState.UnsafeLocation,ProfileFile.InspectNativeMap(current,path).State);
                Assert.Null(ProfileFile.ReadAtPath(Raw,path).Profile);
            }
            finally
            {
                if(Directory.Exists(local)&&File.GetAttributes(local).HasFlag(FileAttributes.ReparsePoint))
                    Directory.Delete(local,false); // delete only the synthetic junction, never its target
                if(Directory.Exists(root))Directory.Delete(root,true);
            }
        }
        [Fact]
        public void Legacy_profile_still_loads_with_no_native_snapshot()
        {
            string legacy=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"));
            var profile=Assert.IsType<Profile>(ProfileFile.Read(legacy).Profile);
            Assert.Equal(legacy,profile.Written);Assert.Null(profile.NativeMapBindings);
        }
    }
}
