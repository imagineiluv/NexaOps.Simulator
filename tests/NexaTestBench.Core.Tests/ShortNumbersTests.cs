using System.Text.Json;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class ShortNumbersTests
    {
        private static readonly JsonSerializerOptions Options = new() { Converters = { new ShortNumbers() } };

        [Theory]
        [InlineData(0.2, "0.2")]
        [InlineData(14.5 - 14.4, "0.09999999999999965")]
        [InlineData(1.4, "1.4")]
        [InlineData(-3, "-3")]
        [InlineData(0, "0")]
        [InlineData(1e300, "1E+300")]
        public void Numbers_are_written_short_and_read_back_the_same(double value, string written)
        {
            Assert.Equal(written, JsonSerializer.Serialize(value, Options));
            Assert.Equal(value, JsonSerializer.Deserialize<double>(written, Options));
        }

        [Fact]
        public void A_missing_number_stays_missing() => Assert.Equal("null", JsonSerializer.Serialize<double?>(null, Options));
    }
}
