using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class NativeImportFileReaderTests
    {
        [Fact]
        public void Reads_explicit_local_utf8_and_removes_only_bom()
        {
            string folder = Path.Combine(Path.GetTempPath(), "tb-native-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "eq.workflow");
            File.WriteAllText(path, "{ \"name\": \"예제\" }", new UTF8Encoding(true));
            var artifact = NativeImportFileReader.Read(path, ".workflow");
            Assert.Equal("eq.workflow", artifact.Name);
            Assert.Equal("{ \"name\": \"예제\" }", artifact.Content);
            Assert.Throws<InvalidDataException>(()=> NativeImportFileReader.Read(path, ".xml"));
        }

        [Fact]
        public void Rejects_relative_nonlocal_malformed_and_oversize_inputs()
        {
            Assert.Throws<InvalidDataException>(() => NativeImportFileReader.Read("relative.workflow", ".workflow"));
            Assert.Throws<InvalidDataException>(() => NativeImportFileReader.Read(@"\\server\share\eq.workflow", ".workflow"));
            string folder = Path.Combine(Path.GetTempPath(), "tb-native-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "eq.workflow");
            File.WriteAllBytes(path, new byte[] { 0xff, 0xfe, 0x41 });
            Assert.Throws<InvalidDataException>(() => NativeImportFileReader.Read(path, ".workflow"));
            using (var file = File.Create(path)) file.SetLength(NativeImportFileReader.MaxBytes + 1);
            Assert.Throws<InvalidDataException>(() => NativeImportFileReader.Read(path, ".workflow"));
        }
    }
}
