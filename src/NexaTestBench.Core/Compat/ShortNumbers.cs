using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexaTestBench
{
    /// <summary>소수를 .NET과 같이 짧게 적는다. .NET Framework에서 System.Text.Json은 0.2를 0.20000000000000001로 적는다.</summary>
    public sealed class ShortNumbers : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
        {
            if (!Bcl.IsFinite(value)) writer.WriteNumberValue(value);
            else writer.WriteRawValue(Text(value));
        }

        /// <summary>다시 읽으면 같은 값이 되는 가장 짧은 글.</summary>
        internal static string Text(double value)
        {
            foreach (string digits in new[] { "G15", "G16" })
            {
                string text = value.ToString(digits, CultureInfo.InvariantCulture);
                if (double.Parse(text, CultureInfo.InvariantCulture).Equals(value)) return text;
            }

            return value.ToString("G17", CultureInfo.InvariantCulture);
        }
    }
}
