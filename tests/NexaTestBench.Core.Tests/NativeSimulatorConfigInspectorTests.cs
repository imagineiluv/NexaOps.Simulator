using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class NativeSimulatorConfigInspectorTests
    {
        private const string Emu = @"devices:
  - name: first
    listenAddress: 10.0.0.8
    mapFile: offsite.xml
  - name: chosen
    listenAddress: 127.0.0.1
    port: 57930
    mapFile: absent.map.xml
    ioConfigFile: 'C:\never-read\IOConfig.json'
    ioDriverName: Drive
    workflowFolder: missing-workflows
    writeInitValues: true
    snapshotFile: missing.memory.json
logs:
  keepDays: 7
remote:
  enabled: true
  token: REDACT-DO-NOT-EXPOSE";
        private const string Secs = @"secs:
  - name: passive-other
    role: equipment
    mode: passive
    address: 0.0.0.0
  - name: chosen-secs
    role: host
    mode: active
    address: 127.0.0.1
    port: 57931
    deviceId: 23
    smdFile: missing.smd
    scenarioFolder: missing-scenarios
    t3: 7
    t5: 3
    t6: 2
    t7: 9
    t8: 4
    autoReply: marked
    linkTest: 15
    sendS1F13: true";

        [Fact]
        public void Single_protocol_import_uses_native_address_and_crossed_role_without_changing_strict_preflight()
        {
            var method=typeof(NativeSimulatorConfigInspector).GetMethod("InspectSingle");
            Assert.NotNull(method);
            var single=(NativeConfigInspection)method!.Invoke(null,new object[]{Secs.Replace("mode: active","mode: passive").Replace("127.0.0.1","10.0.0.8"),false,"chosen-secs"})!;
            Assert.Null(single.Plc);
            Assert.NotNull(single.Hsms);
            Assert.Equal("10.0.0.8",single.Hsms!.Address);
            Assert.Equal(LinkRole.Listen,single.Hsms.Role);
            Assert.Equal("host",single.Hsms.EquipmentRole);
            Assert.False(single.CanMapTransport); // ordinary two-source preflight remains separate
            Assert.DoesNotContain(single.Diagnostics,d=>d.Severity!=NativeConfigSeverity.Warning);
            var disabled=(NativeConfigInspection)method.Invoke(null,new object[]{Emu.Replace("port: 57930","port: 57930\n    enabled: false"),true,"chosen"})!;
            Assert.Null(disabled.Plc);
        }
        [Fact]
        public void Selected_transport_is_typed_but_native_behavior_is_not_imported()
        {
            object result = Inspect();
            Assert.True(Get<bool>(result, "CanMapTransport"), string.Join(" ", Items(result, "Diagnostics")));
            Assert.True(Get<bool>(result, "HasUnrepresentedBehavior"));
            object plc = Get<object>(result, "Plc"), hsms = Get<object>(result, "Hsms");
            Assert.Equal("chosen", Get<string>(plc,"Name"));
            Assert.Equal("mc3e", Get<string>(plc,"Protocol"));
            Assert.Equal(LinkRole.Listen, Get<LinkRole>(plc,"Role"));
            Assert.Equal(57930, Get<int>(plc,"Port"));
            Assert.Equal("absent.map.xml", Get<string>(plc,"MapFile"));
            Assert.Equal(@"C:\never-read\IOConfig.json", Get<string>(plc,"IoConfigFile"));
            Assert.Equal(LinkRole.Dial, Get<LinkRole>(hsms,"Role"));
            Assert.Equal(23, Get<int>(hsms,"DeviceId"));
            Assert.Equal("missing.smd", Get<string>(hsms,"SmdFile"));
            var options = Get<IEnumerable<LinkOption>>(hsms,"Options").ToDictionary(o => o.Name, o => o.Value);
            Assert.Equal("23", options[LinkOptionNames.Session]);
            Assert.Equal("7", options["T3"]); Assert.Equal("3",options["T5"]);
            Assert.Equal("2",options["T6"]); Assert.Equal("9",options["T7"]); Assert.Equal("4",options["T8"]);
            var settings = Items(result,"Settings");
            Assert.Contains(settings,s=>Get<string>(s,"Path").EndsWith("mapFile") && Get<string>(s,"Value")=="offsite.xml" && Get<object>(s,"Status").ToString()=="ReadOnly");
            Assert.Contains(settings,s=>Get<string>(s,"Path").EndsWith("smdFile") && Get<object>(s,"Status").ToString()=="ReferenceOnly");
            Assert.Contains(settings,s=>Get<string>(s,"Path").EndsWith("autoReply") && Get<object>(s,"Status").ToString()=="Unsupported");
            Assert.Contains(settings,s=>Get<string>(s,"Path").EndsWith("snapshotFile") && Get<object>(s,"Status").ToString()=="Unsupported");
            Assert.DoesNotContain("REDACT-DO-NOT-EXPOSE",string.Join(" ",settings.Concat(Items(result,"Diagnostics"))));
        }

        [Theory]
        [InlineData("127.0.0.2")]
        [InlineData("localhost")]
        [InlineData("0.0.0.0")]
        [InlineData("::1")]
        [InlineData("10.0.0.1")]
        public void Unsafe_or_non_literal_selected_address_has_no_transport_mapping(string host)
        {
            object result = Inspect(Emu.Replace("127.0.0.1",host,StringComparison.Ordinal));
            Assert.False(Get<bool>(result,"CanMapTransport"));
            Assert.Null(Get<object?>(result,"Plc"));
            Assert.Contains(Items(result,"Settings"),s=>Get<string>(s,"Path").EndsWith("listenAddress") && Get<object>(s,"Status").ToString()=="Invalid");
            Assert.Contains(Items(result,"Diagnostics"), d=>Get<string>(d,"Code")=="endpoint-not-literal-loopback");
        }

        [Fact]
        public void Ambiguous_name_unknown_key_duplicate_key_bad_timer_and_alias_are_rejected()
        {
            foreach (var result in new[] {
                Inspect(Emu.Replace("name: first","name: CHOSEN")),
                Inspect(Emu.Replace("port: 57930","port: 57930\n    protocol: ascii")),
                Inspect(Emu.Replace("port: 57930","port: 57930\n    port: 57940")),
                Inspect(secs:Secs.Replace("t3: 7","t3: 0")),
                Inspect(Emu.Replace("name: first","name: &name first").Replace("name: chosen","name: *name"))
            })
            {
                Assert.False(Get<bool>(result,"CanMapTransport"));
                Assert.NotEmpty(Items(result,"Diagnostics"));
            }
        }

        [Fact]
        public void Disabled_selection_and_shared_port_block_mapping_but_crossed_role_is_supported()
        {
            Assert.True(Get<bool>(Inspect(secs:Secs.Replace("mode: active","mode: passive")),"CanMapTransport"));
            foreach (var result in new[] {

                Inspect(Emu.Replace("port: 57930","port: 57930\n    enabled: false")),
                Inspect(secs:Secs.Replace("port: 57931","port: 57930"))
            })
                Assert.False(Get<bool>(result,"CanMapTransport"));
        }

        [Fact]
        public void Defaults_are_explicit_and_missing_paths_are_never_accessed()
        {
            object result = Inspect(@"devices:
  - name: chosen
    listenAddress: 127.0.0.1
    port: 5002
    mapFile: '%NOT_EXPANDED%/absent.xml'",@"secs:
  - name: chosen-secs
    address: 127.0.0.1
    port: 5003");
            Assert.True(Get<bool>(result,"CanMapTransport"));
            object hsms = Get<object>(result,"Hsms");
            Assert.Equal(LinkRole.Listen,Get<LinkRole>(hsms,"Role"));
            Assert.Equal("45",Get<IEnumerable<LinkOption>>(hsms,"Options").Single(o=>o.Name=="T3").Value);
            Assert.Contains(Items(result,"Settings"),s=>Get<string>(s,"Path").EndsWith("t3")&&!Get<bool>(s,"Explicit"));
            Assert.Equal("%NOT_EXPANDED%/absent.xml",Get<string>(Get<object>(result,"Plc"),"MapFile"));
            Assert.True(Get<bool>(result,"HasUnrepresentedBehavior"));
        }

        [Fact]
        public void Invalid_document_boundary_nesting_selection_and_secret_do_not_produce_mappings()
        {
            var cases = new[] {
                NativeSimulatorConfigInspector.Inspect(Emu+"\n---\ndevices: []",Secs,"chosen","chosen-secs"),
                NativeSimulatorConfigInspector.Inspect("devices: "+new string('[',40)+new string(']',40),Secs,"chosen","chosen-secs"),
                NativeSimulatorConfigInspector.Inspect(Emu,Secs,"missing","chosen-secs"),
                NativeSimulatorConfigInspector.Inspect(Emu,Secs,"","chosen-secs"),
                NativeSimulatorConfigInspector.Inspect(Emu.Replace("REDACT-DO-NOT-EXPOSE","BAD-SECRET"),Secs,"chosen","chosen-secs"),
                NativeSimulatorConfigInspector.Inspect(Emu.Replace("port: 57930","port: 0"),Secs,"chosen","chosen-secs")
            };
            foreach (var result in cases)
            {
                Assert.False(result.CanMapTransport);
                Assert.Null(result.Plc); Assert.Null(result.Hsms);
                Assert.Contains(result.Diagnostics,d=>d.Severity is NativeConfigSeverity.Error or NativeConfigSeverity.Blocker);
                Assert.DoesNotContain("BAD-SECRET",string.Join(" ",result.Settings)+" "+string.Join(" ",result.Diagnostics));
            }
        }
        private static object Inspect(string emu=Emu,string secs=Secs)
        {
            Type? inspector=typeof(ProfileFile).Assembly.GetType("NexaTestBench.Core.NativeSimulatorConfigInspector");
            Assert.NotNull(inspector);
            return inspector.GetMethod("Inspect",BindingFlags.Static|BindingFlags.Public)!.Invoke(null,new object?[]{emu,secs,"chosen","chosen-secs"})!;
        }
        private static T Get<T>(object result,string property)=>(T)result.GetType().GetProperty(property)!.GetValue(result)!;
        private static object[] Items(object result,string property)=>Get<System.Collections.IEnumerable>(result,property).Cast<object>().ToArray();
    }
}
