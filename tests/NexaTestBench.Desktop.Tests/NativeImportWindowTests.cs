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
    }
}
