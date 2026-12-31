using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Desktop
{
    /// <summary>Only reads an explicitly selected local source artifact; does not follow references inside it.</summary>
    internal static class NativeImportFileReader
    {
        internal const int MaxBytes = 4 * 1024 * 1024;
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        internal static (string Name, string Content) Read(string path, params string[] extensions)
        {
            string name=Path.GetFileName(path);byte[] bytes=ReadRaw(path,extensions);
            int start = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
            try { return (name, StrictUtf8.GetString(bytes, start, bytes.Length - start)); }
            catch (DecoderFallbackException error)
            {
                throw new InvalidDataException("UTF-8 원본 파일이 필요합니다. 인코딩을 확인하세요.", error);
            }
        }
        internal static byte[] ReadRaw(string path,params string[] extensions)
        {
            if (SimulatorWorkspace.LocalFile(path, null) is string problem)
                throw new InvalidDataException(problem);
            string name = Path.GetFileName(path);
            if (!extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("선택한 파일의 확장자가 지정한 원본 형식과 다릅니다.");

            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > MaxBytes)
                throw new InvalidDataException("원본 파일이 4 MiB 제한을 넘습니다.");
            if (SimulatorWorkspace.LocalFile(path, null) is string afterOpen)
                throw new InvalidDataException(afterOpen);

            byte[] bytes = new byte[checked((int)file.Length)];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1)
                throw new InvalidDataException("파일을 읽는 중 원본 크기가 변경되었습니다.");
            return bytes;
        }
    }
}
