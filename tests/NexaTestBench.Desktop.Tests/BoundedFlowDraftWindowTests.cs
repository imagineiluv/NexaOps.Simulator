using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class BoundedFlowDraftWindowTests
    {
        internal const string Source = @"{""schema"":""nexa-scenario/0.1"",""id"":""source"",""name"":""Source"",""participants"":[{""id"":""client"",""name"":""client""}],
""modes"":[{""id"":""yes"",""name"":""Yes"",""target"":[""client""],""hide"":[],""caution"":false},{""id"":""no"",""name"":""No"",""target"":[""client""],""hide"":[],""caution"":false}],
""links"":[],""scenarios"":[{""id"":""case"",""name"":""Case"",""steps"":[
{""t"":0,""at"":""client"",""label"":""Observe"",""text"":""Observe synthetic result"",""ask"":""Does it match?""},
{""t"":0,""at"":""client"",""label"":""A"",""check"":""none"",""text"":""A""},
{""t"":0,""at"":""client"",""label"":""B"",""check"":""none"",""text"":""B""}]}]}";

        [Fact]
        public void Review_uses_exact_source_and_invalidates_after_operation_change()
        {
            string current = Source;
            var review = new BoundedFlowDraftReview(Source, "yes", "case", () => current);
            Assert.Equal(new[] { 0, 1, 2 }, review.SourceRows.Select(row => row.Index));
            Assert.Null(review.Accept());
            review.AddRepeat(0, 1, 3);
            review.AddBranch(1, 1, 1, "yes");
            var preview = review.Preview();
            Assert.True(preview.IsSuccess, string.Join("\n", preview.Diagnostics));
            Assert.True(preview.RequiresReview);
            Assert.Equal(preview.SourceRevision, review.Accept()!.SourceRevision);
            Assert.Contains(preview.Occurrences, row => row.SourceIndex == 2 && row.Disposition == ScenarioFlowDisposition.NotSelected && row.OutputIndex is null);
            review.RemoveAt(1);
            Assert.Null(review.Accept());
            Assert.True(review.Preview().IsSuccess);
            current += " ";
            Assert.Null(review.Accept());
        }

        [Fact]
        public void Full_compiler_diagnostics_prevent_acceptance_of_a_required_branch()
        {
            var review = new BoundedFlowDraftReview(Source, "yes", "case");
            review.AddBranch(0, 1, 1, "yes");
            Assert.False(review.Preview().IsSuccess);
            Assert.Null(review.Accept());
        }

        [Fact]
        public void Window_exposes_original_rows_and_96dpi_preview_without_accepting_or_executing() => PreviewTests.OnSta(() =>
        {
            var window = new BoundedFlowDraftWindow(Source, "yes", "case");
            Assert.False(window.AcceptButton.IsEnabled);
            Assert.Null(window.DraftJson);
            Assert.Equal(3, window.SourceGrid.Items.Count);
            window.RepeatStart.SelectedIndex = 0;
            window.RepeatCount.Text = "1";
            window.RepeatTimes.SelectedItem = 3;
            window.AddRepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.ConfigurationTabs.SelectedIndex = 1;
            window.BranchStart.SelectedIndex = 1;
            window.ThenCount.Text = "1";
            window.ElseCount.Text = "1";
            window.ConditionMode.SelectedIndex = 0;
            window.AddBranchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, window.OperationList.Items.Count);
            window.PreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.AcceptButton.IsEnabled);
            Assert.Null(window.DraftJson);
            Assert.Null(window.AcceptedPreview);
            Assert.Equal(5, window.OccurrenceGrid.Items.Count);
            Assert.Contains("미선택 1개", window.DiagnosticBox.Text);
            Assert.Contains(window.OccurrenceGrid.Items.OfType<BoundedFlowOutputRow>(), row => row is { State: "미선택", OutputIndex: null, OutputNumber: "없음" });
            // 두 표가 같은 단계를 같은 번호와 이름으로 부른다.
            var source = window.SourceGrid.Items.OfType<BoundedFlowSourceRow>().ToDictionary(row => row.Number, row => row.Label);
            Assert.All(window.OccurrenceGrid.Items.OfType<BoundedFlowOutputRow>(), row => Assert.Equal(source[row.SourceNumber], row.Label));
            Assert.Equal(new[] { "1번", "2번", "3번", "4번" }, window.OccurrenceGrid.Items.OfType<BoundedFlowOutputRow>().Where(row => row.OutputIndex is not null).OrderBy(row => row.OutputIndex).Select(row => row.OutputNumber));
            string[] shown = window.OperationList.Items.OfType<BoundedFlowOperation>().Select(item => item.Description).Cast<string>().Concat(window.SourceGrid.Items.OfType<BoundedFlowSourceRow>().Select(row => row.Choice).Cast<string>()).Concat(window.SourceGrid.Columns.Concat(window.OccurrenceGrid.Columns).Select(column => (string)column.Header).Cast<string>()).Concat(window.ConfigurationTabs.Items.OfType<TabItem>().Select(tab => (string)tab.Header).Cast<string>()).Concat(new string[] { window.DiagnosticBox.Text }).ToArray();
            Assert.All(shown, text => Assert.DoesNotMatch("index|then|else|mode|SHA|FLOW", text));
            Assert.Contains("반복: 1번 단계를 3회", shown);
            Assert.Contains("분기: 시험 방식 yes에서 2번, 다른 시험 방식에서 3번", shown);
            var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            var size = new Size(1000, 700);
            content.Measure(size);
            content.Arrange(new Rect(size));
            content.UpdateLayout();
            Assert.True(window.SourceGrid.ActualWidth > 160);
            Assert.True(window.OccurrenceGrid.ActualHeight > 75);
            Assert.True(window.AddBranchButton.ActualHeight > 20);
            Assert.True(window.ConditionMode.ActualWidth > 120);
            var bitmap = new RenderTargetBitmap(1000, 700, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            Assert.Equal(96, bitmap.DpiX);
            var pixels = new byte[1000 * 700 * 4];
            bitmap.CopyPixels(pixels, 1000 * 4, 0);
            Assert.Contains(pixels, pixel => pixel != 0);
            window.OperationList.SelectedIndex = 1;
            window.RemoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.AcceptButton.IsEnabled);
            Assert.Null(window.DraftJson);
            window.Close();
        });

        [Fact]
        public void Invalid_source_and_stale_source_cancel_acceptance() => PreviewTests.OnSta(() =>
        {
            var invalid = new BoundedFlowDraftWindow("{bad", "yes", "case");
            Assert.False(invalid.PreviewButton.IsEnabled);
            Assert.False(invalid.AcceptButton.IsEnabled);
            Assert.NotEmpty(invalid.DiagnosticBox.Text);
            invalid.Close();
            string current = Source;
            var window = new BoundedFlowDraftWindow(Source, "yes", "case", () => current);
            window.RepeatStart.SelectedIndex = 0;
            window.RepeatCount.Text = "1";
            window.RepeatTimes.SelectedItem = 2;
            window.AddRepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.PreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.AcceptButton.IsEnabled);
            current += " ";
            window.AcceptButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(window.DraftJson);
            Assert.False(window.AcceptButton.IsEnabled);
            window.Close();
        });

        [Fact]
        public void Explicit_confirmation_returns_only_the_validated_distinct_draft() => PreviewTests.OnSta(() =>
        {
            var window = new BoundedFlowDraftWindow(Source, "yes", "case");
            Assert.False(window.ConfirmReview());
            window.RepeatStart.SelectedIndex = 0;
            window.RepeatCount.Text = "1";
            window.RepeatTimes.SelectedItem = 3;
            window.AddRepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.PreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(window.DraftJson);
            Assert.True(window.ConfirmReview());
            var accepted = Assert.IsType<ScenarioFlowDraftResult>(window.AcceptedPreview);
            Assert.Equal(accepted.DraftJson, window.DraftJson);
            var draft = ProfileFile.Read(window.DraftJson!).Profile!;
            Assert.NotEqual(ProfileFile.Read(Source).Profile!.Id, draft.Id);
            Assert.True(draft.FlowLocalOnly);
            Assert.Equal(accepted.SourceRevision, draft.FlowSourceRevision);
            Assert.Equal(accepted.Occurrences, draft.FlowOccurrences);
            window.Close();
        });
    }
}
