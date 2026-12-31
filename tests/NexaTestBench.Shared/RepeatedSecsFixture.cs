using System;
namespace NexaTestBench.Shared
{
    public static class RepeatedSecsFixture
    {
        public const string Repeat = "{\"repeat\":\"REPORTS\",\"min\":0,\"max\":64,\"item\":[\"RPTID:U4\",\"VALUE:A\"]}";
        public static string Body => "[\"DATAID:U4\"," + Repeat + "]";
        public static string Document(string items, string? body = null, string extra = "")
        {
            return "{\"schema\":\"nexa-scenario/0.1\",\"id\":\"repeat\",\"name\":\"Repeat\"," +
                "\"participants\":[{\"id\":\"client\",\"name\":\"Client\"},{\"id\":\"tc\",\"name\":\"TC\"}]," +
                "\"modes\":[{\"id\":\"test\",\"name\":\"Test\",\"target\":[\"client\"],\"hide\":[],\"caution\":false}]," +
                "\"links\":[{\"id\":\"tc\",\"name\":\"TC\",\"client\":\"tc\",\"server\":\"client\",\"kind\":\"hsms\",\"address\":\"127.0.0.1:57931\"}]," +
                "\"messages\":{\"S6F11\":{\"kind\":\"secs\",\"title\":\"Reports\",\"body\":" + (body ?? Body) + extra + "},\"S6F12\":{\"kind\":\"secs\",\"title\":\"ACK\",\"body\":\"ACK:B\"}}," +
                "\"scenarios\":[{\"id\":\"test\",\"name\":\"Test\",\"steps\":[{\"t\":0,\"from\":\"client\",\"to\":\"tc\",\"link\":\"tc\",\"msg\":\"S6F11\",\"items\":" + items + ",\"text\":\"Receive reports\",\"expect\":\"Reports match\",\"limit\":\"3초\"}," +
                "{\"t\":1,\"from\":\"tc\",\"to\":\"client\",\"link\":\"tc\",\"msg\":\"S6F12\",\"items\":[[\"ACK\",\"0\"]],\"reply\":true,\"text\":\"Ack\",\"expect\":\"Ack\",\"limit\":\"3초\"}]}]}";
        }

    }
}
