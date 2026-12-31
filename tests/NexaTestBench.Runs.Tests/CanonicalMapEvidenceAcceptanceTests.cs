// Canonical MAP Phase B acceptance.
using System;
using System.IO;
using System.Linq;
using System.Text;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Runs.Tests
{
    public sealed class CanonicalMapEvidenceAcceptanceTests
    {
        private const string Raw=@"{""schema"":""nexa-scenario/0.1"",""id"":""bound"",""name"":""Bound"",
            ""participants"":[{""id"":""client"",""name"":""Client""},{""id"":""eq"",""name"":""PLC""}],
            ""modes"":[{""id"":""target"",""name"":""Target"",""target"":[""eq""],""hide"":[], ""caution"":false}],
            ""links"":[{""id"":""plc"",""name"":""PLC"",""client"":""client"",""server"":""eq"",""kind"":""mc3e"",""address"":""127.0.0.1:57001"",""signals"":true,""nativeDefinition"":""native.xml""}],
            ""nativePlcBindings"":{""version"":1,""references"":[{""alias"":""Data.LOT"",""linkId"":""plc"",""deviceId"":""EQ01"",""block"":""Data"",""item"":""LOT"",""kind"":""typed""}]},
            ""scenarios"":[{""id"":""T"",""name"":""Write"",""steps"":[{""t"":0,""from"":""client"",""to"":""eq"",""plcItem"":""Data.LOT"",""plcValue"":""ABC"",""text"":""Lot""},{""t"":1,""at"":""client"",""text"":""Verify"",""ask"":""OK?"",""check"":""manual""}]}]}";
        private static Profile Bound(string address)
        {
            var bytes=Encoding.UTF8.GetBytes($@"<PLCDriver><BlockMap><Block Name=""Data"" DeviceCode=""D"" HeadDevice=""{address}"" Points=""10""><Item Name=""LOT"" Offset=""0"" Points=""10"" Representation=""A""/></Block></BlockMap></PLCDriver>");
            return Assert.IsType<Profile>(ProfileFile.ReadWithNativeMap(Raw,new[]{new NativeMapBindingSource("plc","EQ01","native.xml",bytes)}).Profile);
        }
        private static ScenarioPlan Plan(Profile profile)=>new(profile,Assert.Single(profile.Modes),Assert.Single(profile.Scenarios));

        [Fact]
        public void Previously_exported_workflow_is_not_admitted_against_new_map_revision()
        {
            var old=Plan(Bound("18608"));var changed=Plan(Bound("18609"));
            var export=ScenarioWorkflowCompiler.Compile(old).ExportUtf8();
            Assert.Equal(old.Profile.Written,changed.Profile.Written);
            Assert.NotEqual(old.Profile.NativeMapBindings!.EffectiveBindingRevision,changed.Profile.NativeMapBindings!.EffectiveBindingRevision);
            Assert.Throws<InvalidOperationException>(()=>ScenarioWorkflowCompiler.Import(changed,export.Span));
            Assert.NotNull(ScenarioWorkflowCompiler.Import(old,export.Span));
        }

        [Fact]
        public void Historical_run_keeps_effective_binding_after_map_change_or_unavailability()
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var old=Bound("18608");var newProfile=Bound("18609");var plan=Plan(old);
                var book=new RunBook(folder);
                var run=new RunRecord(plan,DateTimeOffset.Now,Array.Empty<string>());
                run.Add(new StepRecord(0,StepResult.Done,0));run.Close(Array.Empty<string>(),Array.Empty<string>());
                var session=book.Add(run);Assert.Null(book.Save(session));
                string evidence=File.ReadAllText(session.File!);
                Assert.Contains(old.NativeMapBindings!.EffectiveBindingRevision,evidence);Assert.Contains("D18608",evidence);
                Assert.DoesNotContain("PLCDriver",evidence);
                // The lookup has a current profile with same Written but DIFFERENT MAP, and
                // no physical MAP source present on disk. Evidence must not coalesce/re-resolve.
                var restored=new RunBook(folder);Assert.Empty(restored.Load(new[]{newProfile}));
                var historical=Assert.Single(restored.Sessions);
                Assert.Equal("D18608",historical.Profile.PlcItems["Data.LOT"].Address);
                Assert.Equal(old.NativeMapBindings!.EffectiveBindingRevision,historical.Profile.NativeMapBindings!.EffectiveBindingRevision);
                Assert.Null(restored.Current(newProfile,newProfile.Modes[0]));
                Assert.True(historical.Profile.IsHistoricalNativeMapSnapshot);
            }
            finally {Directory.Delete(folder,true);}
        }
    }
}
