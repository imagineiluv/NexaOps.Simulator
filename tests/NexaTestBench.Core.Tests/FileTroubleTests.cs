using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    /// <summary>파일 오류의 사유와 할 일을 한국어로 적는다.</summary>
    public sealed class FileTroubleTests : IDisposable
    {
        private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;

        public void Dispose() => Directory.Delete(_folder, true);

        [Fact]
        public void A_file_that_is_read_only_has_no_right_to_write()
        {
            string file = Path.Combine(_folder, "읽기 전용.csv");
            File.WriteAllText(file, "a");
            File.SetAttributes(file, FileAttributes.ReadOnly);
            try
            {
                Exception error = Assert.ThrowsAny<Exception>(() => File.WriteAllText(file, "b"));
                Assert.Equal("쓰기 권한 없음. 다른 폴더 선택.", FileTrouble.Of(error, "다시 저장", elsewhere: true));
                Assert.Equal("쓰기 권한 없음. 폴더의 권한 확인.", FileTrouble.Of(error, "다시 저장"));
            }
            finally
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
        }

        [Fact]
        public void A_file_that_another_program_holds_is_told_so()
        {
            string file = Path.Combine(_folder, "열린 파일.json");
            using var held = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
            Assert.Equal("다른 프로그램이 파일 사용 중. 그 프로그램에서 닫은 뒤 다시 저장.", FileTrouble.Of(Assert.ThrowsAny<IOException>(() => File.WriteAllText(file, "b")), "다시 저장", elsewhere: true));
            Assert.Equal("파일: 읽을 수 없습니다. 다른 프로그램이 파일 사용 중. 그 프로그램에서 닫은 뒤 다시 열기.", Assert.Single(ProfileFile.Open(file).Problems));
            Assert.Equal("다른 프로그램이 파일 사용 중. 그 프로그램에서 닫은 뒤 다시 저장.", ProfileFile.Save(file, "{}"));
        }

        [Fact]
        public void A_missing_folder_a_missing_file_and_a_broken_file_are_told_apart()
        {
            Assert.Equal("폴더 없음. 다른 폴더 선택.", FileTrouble.Of(Assert.ThrowsAny<IOException>(() => File.WriteAllText(Path.Combine(_folder, "없음", "a.csv"), "b")), "다시 저장", elsewhere: true));
            Assert.Equal("파일 없음.", FileTrouble.Of(Assert.ThrowsAny<IOException>(() => File.ReadAllText(Path.Combine(_folder, "a.csv"))), "다시 열기", reading: true));
            Assert.Equal("JSON 형식이 아님(2번째 줄).", FileTrouble.Of(Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse("{\n  x")), "다시 열기", reading: true));
            Assert.Equal("경로에 쓸 수 없는 글자 있음.", FileTrouble.Of(Assert.ThrowsAny<ArgumentException>(() => File.ReadAllText(Path.Combine(_folder, "a.csv") + "|")), "다시 열기", reading: true));
            Assert.Equal("UTF-8 글자가 아님. UTF-8로 다시 저장 필요.", FileTrouble.Of(Assert.ThrowsAny<ArgumentException>(() => new UTF8Encoding(false, true).GetString(new byte[] { 0xFF })), "다시 열기", reading: true));
        }

        [Fact]
        public void A_full_disk_and_an_unknown_error_never_show_the_english_text()
        {
            Assert.Equal("디스크 공간 부족. 다른 폴더 선택.", FileTrouble.Of(new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)), "다시 저장", elsewhere: true));
            Assert.Equal("파일 오류 8007045D.", FileTrouble.Of(new IOException("The request could not be performed because of an I/O device error.", unchecked((int)0x8007045D)), "다시 저장"));
        }

        [Fact]
        public void A_reason_written_by_this_program_is_kept() =>
            Assert.Equal("원본 파일이 4 MiB 제한을 넘습니다.", FileTrouble.Of(new InvalidDataException("원본 파일이 4 MiB 제한을 넘습니다."), "다시 열기", reading: true));
    }
}
