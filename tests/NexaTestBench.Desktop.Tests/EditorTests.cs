using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class EditorTests
    {
        [Fact]
        public void Bundled_profile_is_never_overwritten_and_invalid_draft_cannot_save() => PreviewTests.OnSta(() =>
        {
            string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            string bundles=Path.Combine(root,"profiles");Directory.CreateDirectory(bundles);
            try
            {
                string source=Path.Combine(bundles,"sample.json");
                string original=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"));
                File.WriteAllText(source,original);
                var workspace=new ProfileEditWorkspace(source,original,bundles,Path.Combine(root,"drafts"));
                workspace.Draft.Change(()=>workspace.Draft.Root["name"]="새 이름");
                Assert.NotNull(workspace.Save(source,()=>true));
                Assert.Equal(original,File.ReadAllText(source));
                string output=Path.Combine(root,"copy.json");
                Assert.Null(workspace.Save(output,()=>false));
                Assert.Equal("새 이름",ProfileFile.Read(File.ReadAllText(output)).Profile!.Name);
                workspace.Draft.Change(()=>workspace.Draft.Root.Remove("modes"));
                Assert.NotNull(workspace.Save(Path.Combine(root,"bad.json"),()=>true));
                Assert.False(File.Exists(Path.Combine(root,"bad.json")));
            }
            finally { Directory.Delete(root,true); }
        });

        [Fact]
        public void Concurrent_external_edit_requires_new_confirmation() => PreviewTests.OnSta(() =>
        {
            string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            try
            {
                string source=Path.Combine(root,"source.json");
                string original=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"));
                File.WriteAllText(source,original);
                var workspace=new ProfileEditWorkspace(source,original,Path.Combine(root,"profiles"),Path.Combine(root,"drafts"));
                workspace.Draft.Change(()=>workspace.Draft.Root["name"]="변경");
                File.WriteAllText(source,"external edit");
                Assert.NotNull(workspace.Save(source,()=>false));
                Assert.Equal("external edit",File.ReadAllText(source));
                Assert.Null(workspace.Save(source,()=>true));
                Assert.Equal("external edit",File.ReadAllText(source+".bak"));
            }
            finally { Directory.Delete(root,true); }
        });
    }
}
