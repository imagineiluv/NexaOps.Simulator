using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class NativeImportWindowTests
    {
        [Fact]
        public void Preview_only_enables_acceptance_until_a_field_changes() => PreviewTests.OnSta(() =>
        {
            int attempts = 0;
            var window = new NativeWorkflowImportWindow(s =>
            {
                attempts++;
                return new NativeImportPreview("{draft}", "검토 필요", true);
            });
            Assert.False(window.AcceptButton.IsEnabled);
            Assert.Equal(0, attempts);
            window.PreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, attempts);
            Assert.True(window.AcceptButton.IsEnabled);
            Assert.Contains("검토 필요", window.DiagnosticBox.Text);
            Assert.Null(window.DraftJson);
            window.PlcAddressBox.Text = "127.0.0.1:59999";
            Assert.False(window.AcceptButton.IsEnabled);
            Assert.Null(window.DraftJson);
            window.Close();
        });
        [Fact]
        public void Explicit_order_editor_is_opt_in_and_edits_invalidate_accepted_preview() => PreviewTests.OnSta(() =>
        {
            NativeImportSelection? captured=null;
            var window=new NativeWorkflowImportWindow(selection=>{captured=selection;return new NativeImportPreview("{draft}","review",true);});
            var controls=Descendants((DependencyObject)window.Content).OfType<FrameworkElement>().ToArray();
            var order=controls.OfType<ComboBox>().Single(box=>System.Windows.Automation.AutomationProperties.GetName(box)=="통합 실행 순서");
            var input=controls.OfType<TextBox>().Single(box=>System.Windows.Automation.AutomationProperties.GetName(box)=="교차 실행 순서");
            Assert.Equal(Visibility.Collapsed,((FrameworkElement)input.Parent).Visibility);
            order.SelectedIndex=3;
            Assert.Equal(Visibility.Visible,((FrameworkElement)input.Parent).Visibility);
            input.Text="plc-workflow:node:ready";
            window.PreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3,captured!.Order);
            Assert.Equal(input.Text,captured.ExplicitStepOrderText);
            Assert.True(window.AcceptButton.IsEnabled);
            input.AppendText("\nsecs-scenario:steps[0].primary");
            Assert.False(window.AcceptButton.IsEnabled);
            order.SelectedIndex=1; // Do not hide or discard a conflicting explicit order.
            Assert.Equal(Visibility.Visible,((FrameworkElement)input.Parent).Visibility);
            input.Clear();
            Assert.Equal(Visibility.Collapsed,((FrameworkElement)input.Parent).Visibility);
            window.Close();
        });

        [Fact]
        public void Quality_snapshot_keeps_original_content_and_detects_external_edits()
        {
            string folder=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"quality-fixture-"+Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(folder);
            string file=System.IO.Path.Combine(folder,"test.workflow");
            try
            {
                string text="{\"metadata\":{\"id\":\"root\"},\"graph\":{\"nodes\":[{\"id\":\"a\",\"typeId\":\"delay\",\"properties\":{\"ms\":\"100\"}}],\"edges\":[]}}";
                System.IO.File.WriteAllText(file,text);
                var snap=WorkflowQualitySnapshot.Read(file,"",Array.Empty<string>(),CancellationToken.None);
                Assert.True(snap.IsCurrent());
                Assert.Empty(snap.Check(CancellationToken.None).Findings);
                Assert.Equal(text,System.IO.File.ReadAllText(file));
                System.IO.File.AppendAllText(file," ");
                Assert.False(snap.IsCurrent());
            }
            finally {System.IO.File.Delete(file);System.IO.Directory.Delete(folder);}
        }
        [Fact]
        public void Canonical_quality_inspector_has_explicit_read_only_entry() => PreviewTests.OnSta(()=>
        {
            var import=new NativeWorkflowImportWindow(_=>throw new InvalidOperationException("Must not convert"));
            Assert.Contains(Descendants((DependencyObject)import.Content).OfType<ContentControl>(),x=>Equals(x.Content,"PLC 품질 검사"));
            var quality=new WorkflowQualityWindow("");
            quality.Measure(new Size(820,600));quality.Arrange(new Rect(0,0,820,600));
            Assert.Null(quality.Snapshot);
            Assert.Contains("저장",quality.Status.Text);
            quality.Close();import.Close();
        });
        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            yield return parent;
            foreach(object child in LogicalTreeHelper.GetChildren(parent))
                if(child is DependencyObject node)
                    foreach(var value in Descendants(node))yield return value;
        }

    }
}
