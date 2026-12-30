using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class LinkSetupTests
    {
        private static readonly Profile Indexer = Open("indexer"), Conveyor = Open("sample-conveyor");

        [Fact]
        public void Roles_follow_the_test_target()
        {
            Assert.Equal(
                new (string, LinkRole, string)[] { ("eqp", LinkRole.Listen, "127.0.0.1:17000"), ("plc", LinkRole.Listen, "127.0.0.1:15000"), ("tc", LinkRole.Dial, "127.0.0.1:15001"), ("mes", LinkRole.None, ":") },
                Setups(Indexer, "all").Select(setup => (setup.Link.Id, setup.Role, setup.Address)));
            Assert.Equal(
                new (string, LinkRole, string)[] { ("eqp", LinkRole.Dial, "192.0.2.20:7000"), ("plc", LinkRole.Dial, "192.0.2.10:5000") },
                Setups(Indexer, "vendor").Select(setup => (setup.Link.Id, setup.Role, setup.Address)));
            Assert.Equal(LinkRole.Join, Setups(Conveyor, "all")[0].Role);
        }

        [Theory]
        [InlineData("host", "192.0.2", "주소를 확인하세요. 예: 192.0.2.20")]
        [InlineData("host", "192.0.2.256", "주소를 확인하세요. 예: 192.0.2.20")]
        [InlineData("host", "설비", "주소를 확인하세요. 예: 192.0.2.20")]
        [InlineData("host", "", "주소를 확인하세요. 예: 192.0.2.20")]
        [InlineData("port", "0", "1에서 65535 사이로 적으세요.")]
        [InlineData("port", "65536", "1에서 65535 사이로 적으세요.")]
        [InlineData("port", "80a", "1에서 65535 사이로 적으세요.")]
        [InlineData("T3", "0", "0보다 큰 수로 적으세요.")]
        [InlineData("T3", "45초", "0보다 큰 수로 적으세요.")]
        [InlineData("세션 번호", "", "값을 적으세요.")]
        [InlineData("세션 번호", "1.5", "0에서 65535 사이의 숫자로 적으세요.")]
        [InlineData("세션 번호", "65536", "0에서 65535 사이의 숫자로 적으세요.")]
        public void Wrong_values_are_found_before_connecting(string field, string value, string text)
        {
            IReadOnlyList<LinkSetup> all = Setups(Indexer, "all");
            LinkSetup tc = all[2];
            Assert.Empty(tc.Problems(all));
            tc.Set(field, value);
            Assert.Equal(new LinkProblem(field, text), Assert.Single(tc.Problems(all)));
            tc.Reset();
            Assert.Empty(tc.Problems(all));
            Assert.False(tc.IsChanged);
        }

        [Theory]
        [InlineData("localhost")]
        [InlineData("eqp-01.plant.local")]
        [InlineData("198.51.100.1")]
        public void Names_and_addresses_are_accepted(string host)
        {
            IReadOnlyList<LinkSetup> all = Setups(Indexer, "vendor");
            all[0].Set(LinkSetup.HostField, $" {host} ");
            Assert.Empty(all[0].Problems(all));
            Assert.Equal($"{host}:7000", all[0].Address);
        }

        [Fact]
        public void Two_waiting_links_cannot_share_a_port()
        {
            IReadOnlyList<LinkSetup> all = Setups(Indexer, "all");
            all[0].Set(LinkSetup.PortField, "15000");
            Assert.Equal("설비 신호가 쓰는 번호입니다.", Assert.Single(all[0].Problems(all)).Text);
            Assert.Equal("설비 명령이 쓰는 번호입니다.", Assert.Single(all[1].Problems(all)).Text);
            // 접속하는 연결은 상대의 포트라 겹쳐도 된다.
            all[0].Reset();
            all[2].Set(LinkSetup.PortField, "15000");
            Assert.Empty(all[2].Problems(all));
        }

        [Fact]
        public void Values_to_match_follow_the_edited_address()
        {
            LinkSetup eqp = Setups(Indexer, "all")[0];
            Assert.Equal(new (string Name, string Value)[] { ("eqp.host", "127.0.0.1"), ("eqp.port", "17000") }, eqp.Matches());
            eqp.Set(LinkSetup.HostField, LinkSetup.AnyComputer);
            eqp.Set(LinkSetup.PortField, "x");
            Assert.Equal(new (string Name, string Value)[] { ("eqp.host", "이 PC의 IP 주소"), ("eqp.port", "–") }, eqp.Matches());
        }

        [Fact]
        public void Only_changed_values_are_kept_on_this_computer()
        {
            string path = Path.Combine(Directory.CreateTempSubdirectory("nexatestbench-").FullName, "없던 폴더", "links.json");
            var changes = new LinkChanges(path);
            Assert.Null(changes.Load());
            LinkSetup eqp = Setups(Indexer, "vendor")[0];
            eqp.Set(LinkSetup.HostField, "198.51.100.11");
            eqp.Set("접속 제한", "5");
            eqp.Set("없는 설정", "1");
            Assert.Null(changes.Save(eqp));

            var again = new LinkChanges(path);
            Assert.Null(again.Load());
            IReadOnlyList<LinkSetup> next = Setups(Indexer, "vendor");
            foreach (LinkSetup setup in next) again.Apply(setup);
            Assert.Equal(("198.51.100.11:7000", "5", "3"), (next[0].Address, next[0].ValueOf("접속 제한"), next[0].ValueOf("응답 제한")));
            Assert.False(next[1].IsChanged);

            next[0].Reset();
            Assert.Null(again.Save(next[0]));
            Assert.Equal("{}", File.ReadAllText(path));
        }

        [Fact]
        public void The_broker_password_is_never_written_as_it_is()
        {
            Profile conveyor = ProfileFile.Read(File.ReadAllText(Path.Combine("profiles", "sample-conveyor.json"))).Profile!;
            LinkSetup Conv() => Setups(conveyor, "vendor").Single(setup => setup.Link.Id == "conv");
            string path = Path.Combine(Directory.CreateTempSubdirectory("nexatestbench-").FullName, "links.json");
            LinkSetup setup = Conv();
            setup.Set(LinkSetup.PasswordField, " 비밀 1 ");
            Assert.Equal(LinkSetup.UserField, Assert.Single(setup.Problems(Array.Empty<LinkSetup>())).Field);
            setup.Set(LinkSetup.UserField, " tester ");
            setup.Set(LinkSetup.TlsField, LinkSetup.On);
            Assert.Empty(setup.Problems(Array.Empty<LinkSetup>()));

            Assert.Null(new LinkChanges(path, new Backwards()).Save(setup));
            Assert.DoesNotContain("비밀 1", File.ReadAllText(path), StringComparison.Ordinal);
            LinkSetup again = Conv();
            Load(new Backwards()).Apply(again);
            Assert.Equal(("tester", " 비밀 1 ", true), (again.User, again.Password, again.UsesTls));

            // 암호화할 수 없으면 비밀번호를 저장하지 않고, 다음에 다시 적으라고 한다.
            Assert.Null(new LinkChanges(path).Save(setup));
            Assert.DoesNotContain("비밀", File.ReadAllText(path), StringComparison.Ordinal);
            again = Conv();
            Load(new Backwards()).Apply(again);
            Assert.Equal(LinkSetup.PasswordField, Assert.Single(again.Problems(Array.Empty<LinkSetup>())).Field);

            again.Reset();
            Assert.False(again.IsChanged);
            LinkSetup tcp = Setups(Indexer, "vendor")[0];
            tcp.Set(LinkSetup.UserField, "tester");
            Assert.False(tcp.IsChanged);

            LinkChanges Load(ISecretKeeper secrets)
            {
                var changes = new LinkChanges(path, secrets);
                Assert.Null(changes.Load());
                return changes;
            }
        }

        private sealed class Backwards : ISecretKeeper
        {
            public string? Seal(string secret) => new(secret.Reverse().ToArray());

            public string? Open(string hidden) => new(hidden.Reverse().ToArray());
        }

        [Theory]
        [InlineData("{ 깨진 파일", true)]
        [InlineData("[]", true)]
        [InlineData("null", false)]
        [InlineData("{\"indexer/vendor/eqp\":null}", false)]
        [InlineData("{\"indexer/vendor/eqp\":{\"host\":null}}", false)]
        public void A_damaged_file_does_not_stop_the_tester(string text, bool told)
        {
            string path = Path.Combine(Directory.CreateTempSubdirectory("nexatestbench-").FullName, "links.json");
            File.WriteAllText(path, text);
            var changes = new LinkChanges(path);
            Assert.Equal(told, changes.Load() is not null);
            LinkSetup eqp = Setups(Indexer, "vendor")[0];
            changes.Apply(eqp);
            Assert.False(eqp.IsChanged);
        }

        [Fact]
        public void Frames_are_read_back_as_written()
        {
            var frame = new Frame("REP", (byte)'0', "CTL", "0000", "RGET", "CMD-0001|ACK|글라스");
            Assert.Equal(frame, Frame.Read(frame.ToBytes()));
            Assert.Throws<ArgumentException>(() => Frame.Read(new byte[19]));
            Assert.Throws<InvalidOperationException>(() => (frame with { Body = new string('가', 30000) }).ToBytes());
        }

        [Fact]
        public void One_tcp_link_cannot_carry_both_kinds_of_message()
        {
            string both = File.ReadAllText(Path.Combine("profiles", "indexer.json"))
                .Replace("\"RCAN\":{\"kind\":\"frame\",\"title\":\"취소\",\"fields\":[\"명령 번호\",\"동작\"]}", "\"RCAN\":{\"kind\":\"json\",\"title\":\"취소\"}", StringComparison.Ordinal);
            both = System.Text.RegularExpressions.Regex.Replace(both, "(\"msg\":\"RCAN\",)\"frame\":\\{[^}]*\\}", "$1\"json\":{\"id\":\"1\"}");
            Assert.Contains(ProfileFile.Read(both).Problems, problem => problem.EndsWith("설비 명령 연결에 frame과 json을 함께 쓸 수 없습니다. 연결을 나누세요.", StringComparison.Ordinal));
        }

        private static IReadOnlyList<LinkSetup> Setups(Profile profile, string mode) => LinkSetup.For(profile, profile.Modes.Single(item => item.Id == mode));

        private static Profile Open(string name) => ProfileFile.Read(File.ReadAllText(Path.Combine("profiles", name + ".json"))).Profile!;
    }
}
