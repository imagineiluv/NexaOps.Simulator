using System.Linq;
using NexaGEM.Abstractions;

namespace NexaSimulator.Secs
{
    /// <summary>Transport receipt and a recognized SECS acknowledgement are separate evidence.
    /// Even an accepted acknowledgement does not prove equipment process completion.</summary>
    public static class AckReceipt
    {
        public static string? Name(byte stream, byte function) => (stream, function) switch
        {
            (1, 14) => "COMMACK", (1, 16) => "OFLACK", (1, 18) => "ONLACK",
            (2, 42) => "HCACK", (5, 2) => "ACKC5", (6, 12) => "ACKC6",
            (6, 14) => "ACKC6", (10, 4) => "ACKC10", _ => null
        };

        private static bool IsCode(Item? item) => item?.Format == SecsFormat.Binary && item.Count == 1;

        private static bool ValidName(Item item) => item.Format == SecsFormat.ASCII
            ? !string.IsNullOrWhiteSpace(item.GetString())
            : item.Count == 1 && (item.Format == SecsFormat.U1 || item.Format == SecsFormat.U2 ||
                item.Format == SecsFormat.U4 || item.Format == SecsFormat.U8 ||
                item.Format == SecsFormat.I1 || item.Format == SecsFormat.I2 || item.Format == SecsFormat.I4 || item.Format == SecsFormat.I8);

        public static bool TryRead(SecsMessage message, out byte code)
        {
            code = 0;
            if (message.ReplyExpected || Name(message.Stream, message.Function) == null) return false;
            var ack = message.Root;
            if ((message.Stream == 1 && message.Function == 14) || (message.Stream == 2 && message.Function == 42))
            {
                if (ack?.Format != SecsFormat.List || ack.Items.Count != 2) return false;
                var details = ack.Items[1];
                if (details.Format != SecsFormat.List) return false;
                if (message.Stream == 1 && details.Items.Count != 0 &&
                    (details.Items.Count != 2 || details.Items.Any(i => i.Format != SecsFormat.ASCII))) return false;
                if (message.Stream == 2 && details.Items.Any(i => i.Format != SecsFormat.List ||
                    i.Items.Count != 2 || !ValidName(i.Items[0]) || !IsCode(i.Items[1]) || i.Items[1].GetValue<byte>() > 3)) return false;
                ack = ack.Items[0];
            }
            if (!IsCode(ack)) return false;
            code = ack!.GetValue<byte>();
            if (message.Stream == 2 && message.Function == 42 && code == 0 &&
                message.Root!.Items[1].Items.Any(i => i.Items[1].GetValue<byte>() != 0)) return false;
            return Name(message.Stream, message.Function) switch
            {
                "HCACK" => code <= 6,
                "ONLACK" or "ACKC10" => code <= 2,
                _ => code <= 1
            };
        }
    }
}
