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

        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            yield return parent;
            foreach(object child in LogicalTreeHelper.GetChildren(parent))
                if(child is DependencyObject node)
                    foreach(var value in Descendants(node))yield return value;
        }

    }
}
