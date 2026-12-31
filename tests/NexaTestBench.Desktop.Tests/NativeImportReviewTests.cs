using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class NativeImportReviewTests
    {
        [Fact]
        public void Successful_preview_requires_explicit_acceptance_and_current_selection()
        {
            int conversions = 0;
            var review = new NativeImportReview(_ =>
            {
                conversions++;
                return new NativeImportPreview("{draft}", "review warning", true);
            });
            var selection = new NativeImportSelection("plc.workflow", "map.xml", "", "", 0, 0, "", "127.0.0.1:57930", "127.0.0.1:57931");
            Assert.Null(review.Accept(selection));
            var preview = review.Preview(selection);
            Assert.Equal("{draft}", preview.DraftJson);
            Assert.Equal(1, conversions);
            Assert.Null(review.Accept(selection with { PlcWorkflow = "another.workflow" }));
            Assert.Equal("{draft}", review.Accept(selection));
            Assert.Null(review.Accept(selection)); // one-shot accepted draft
            Assert.Equal(1, conversions);
        }

        [Fact]
        public void Failed_or_invalidated_preview_never_returns_a_draft()
        {
            var selection = new NativeImportSelection("", "", "secs.yaml", "spec.smd", 0, 1, "", "127.0.0.1:57930", "127.0.0.1:57931");
            var review = new NativeImportReview(_ => new NativeImportPreview(null, "unsupported", false));
            Assert.Null(review.Preview(selection).DraftJson);
            Assert.Null(review.Accept(selection));
            review = new NativeImportReview(_ => throw new InvalidOperationException("unreadable"));
            Assert.Contains("unreadable", review.Preview(selection).Diagnostic);
            review = new NativeImportReview(_ => throw new System.IO.InvalidDataException("invalid file"));
            Assert.Contains("invalid file", review.Preview(selection).Diagnostic);
            Assert.Null(review.Accept(selection));
            review = new NativeImportReview(_ => new NativeImportPreview("{draft}", "okay", false));
            review.Preview(selection);
            review.Invalidate();
            Assert.Null(review.Accept(selection));
        }
    }
}
