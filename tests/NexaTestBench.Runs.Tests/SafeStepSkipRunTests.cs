using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Runs.Tests
{
    public sealed class SafeStepSkipRunTests
    {
        private const string Info = "{\"t\":0,\"at\":\"client\",\"label\":\"Info\",\"check\":\"none\",\"text\":\"Informational annotation\",\"skip\":true}";
        private const string Manual = "{\"t\":0,\"at\":\"client\",\"label\":\"Result\",\"text\":\"Observe result\",\"ask\":\"Did result match?\"}";
        private const string Open = "{\"t\":0,\"at\":\"client\",\"label\":\"Connected\",\"check\":\"auto\",\"see\":{\"open\":\"tc\"},\"text\":\"Connected\",\"expect\":\"Link connected\"}";
        private const string Link = "{\"id\":\"tc\",\"name\":\"TC\",\"client\":\"tc\",\"server\":\"client\",\"kind\":\"tcp\",\"address\":\"127.0.0.1:57932\"}";
        private static string Document(bool connected) =>
            $@"{{""schema"":""nexa-scenario/0.1"",""id"":""skip"",""name"":""Skip"",""participants"":[{{""id"":""client"",""name"":""client""}},{{""id"":""tc"",""name"":""TC""}}],""modes"":[{{""id"":""local"",""name"":""Local"",""target"":[""client""],""hide"":[],""caution"":false}}],""links"":[{(connected ? Link : "")}],""scenarios"":[{{""id"":""test"",""name"":""Test"",""steps"":[{(connected ? Open + "," : "")}{Info},{Manual}]}}]}}";
        private static Stage Make(bool connected) => new("sample-minimal.json", "local", "test", _ => Document(connected));

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Skip_keeps_framework_node_and_does_not_prompt_or_send(bool connected)
        {
            var stage = Make(connected);
            if (connected) stage.Connected();
            stage.Start();
            int skipped = connected ? 1 : 0;
            Assert.Equal(skipped + 1, stage.Run.Position);
            Assert.Equal(RunPrompt.Answer, stage.Run.Prompt);
            var row = Assert.IsType<StepRecord>(stage.Run.Record.Of(skipped));
            Assert.Equal(StepResult.Unchecked, row.Result);
            Assert.Equal("SKIP", row.Mark);
            Assert.Empty(row.Checks);
            Assert.Null(row.Content);
            stage.Run.Answer(StepResult.Pass);
            stage.Drain();
            RunRecord record = stage.End();
            Assert.Equal(RunVerdict.Unchecked, record.Verdict);
            Assert.Equal(stage.Plan.Visible, record.Steps.Select(step => step.Index));
            Assert.True(stage.Run.WorkflowResult!.IsSuccessful);
            Assert.Equal("Unchecked", stage.Run.WorkflowResult.NodeResults[ScenarioWorkflowCompiler.NodeId(skipped)].Outputs["stepResult"].GetString());
            Assert.All(stage.Made.Values, link => { Assert.Empty(link.Sent); Assert.Empty(link.Written); });
        }

        [Fact]
        public void Disconnected_link_rejects_run_before_any_open()
        {
            var stage = Make(true).Start();
            Assert.True(stage.Running.IsFaulted);
            Assert.Throws<InvalidOperationException>(() => stage.End());
            Assert.Empty(stage.Made);
            Assert.Empty(stage.Run.Record.Steps);
        }

        [Fact]
        public void Effective_nonloopback_override_rejects_run_even_if_fake_link_is_connected()
        {
            var stage = Make(true);
            stage.Items.Single().Setup.Set(LinkSetup.HostField, "192.0.2.20");
            stage.Connected().Start();
            Assert.True(stage.Running.IsFaulted);
            Assert.Throws<InvalidOperationException>(() => stage.End());
            Assert.Empty(stage.Run.Record.Steps);
            Assert.All(stage.Made.Values, link => { Assert.Empty(link.Sent); Assert.Empty(link.Written); });
        }

        [Fact]
        public void Edited_setup_cannot_disguise_an_already_open_nonloopback_connection()
        {
            var stage = Make(true);
            stage.Items.Single().Setup.Set(LinkSetup.HostField, "192.0.2.20");
            stage.Connected();
            stage.Items.Single().Setup.Set(LinkSetup.HostField, "127.0.0.1");
            stage.Start();
            Assert.True(stage.Running.IsFaulted);
            Assert.Throws<InvalidOperationException>(() => stage.End());
            Assert.Empty(stage.Run.Record.Steps);
        }
        [Fact]
        public void Required_manual_fail_still_fails_the_run()
        {
            var stage = Make(false).Start();
            stage.Run.Answer(StepResult.Fail);
            stage.Drain();
            Assert.Equal(RunVerdict.Fail, stage.End().Verdict);
        }

        [Fact]
        public void Skip_changes_profile_fingerprint_but_never_node_indexes_or_connections()
        {
            string source = Document(true);
            ScenarioPlan Of(string text)
            {
                var profile = ProfileFile.Read(text).Profile!;
                return new(profile, profile.Modes[0], profile.Scenarios[0]);
            }

            var skipped = Of(source);
            var ordinary = Of(source.Replace("\"skip\":true", "\"skip\":false"));
            var first = ScenarioWorkflowCompiler.Compile(skipped);
            var second = ScenarioWorkflowCompiler.Compile(ordinary);
            Assert.Equal(ordinary.Visible, skipped.Visible);
            Assert.Equal(ordinary.Links.Select(link => link.Id), skipped.Links.Select(link => link.Id));
            Assert.Equal(ordinary.Scenario.Steps.Select(step => step.Time), skipped.Scenario.Steps.Select(step => step.Time));
            Assert.Equal(second.Definition.Graph.Nodes.Select(node => node.Id), first.Definition.Graph.Nodes.Select(node => node.Id));
            Assert.NotEqual(second.ExportUtf8().ToArray(), first.ExportUtf8().ToArray());
            Assert.Throws<InvalidOperationException>(() => ScenarioWorkflowCompiler.Import(skipped, second.ExportUtf8().Span));
        }
    }
}
