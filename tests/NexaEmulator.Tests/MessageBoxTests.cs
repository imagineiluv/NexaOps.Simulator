using System.IO;
using System.Linq;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>
    /// 물음은 제품의 색과 단추를 쓰는 창(Questions)으로 묻고, 나머지는 알림 막대·알림 목록·입력 칸 옆에 보인다.
    /// Windows 메시지 상자는 우리 창을 띄울 수 없는 예외(App)에만 남는다.
    /// </summary>
    public class MessageBoxTests
    {
        [Fact]
        public void Only_the_last_resort_uses_a_windows_message_box()
        {
            var desktop = Path.Combine(TestSupport.RepoRoot(), "src", "NexaEmulator.Desktop");
            var files = Directory.GetFiles(desktop, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p == "obj" || p == "bin"))
                .Where(f => File.ReadAllText(f).Contains("MessageBox.Show("))
                .Select(Path.GetFileName);
            Assert.Equal(new[] { "App.xaml.cs" }, files);
        }
    }
}
