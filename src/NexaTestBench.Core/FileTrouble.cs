using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>파일을 읽거나 쓰지 못한 사유와 할 일. .NET의 영어 오류 문구를 화면에 그대로 보이지 않는다.</summary>
    public static class FileTrouble
    {
        // Windows 오류 번호. IOException은 이 번호로만 사유를 가릴 수 있다.
        private const int Shared = 32, Locked = 33, HandleFull = 39, Full = 112;

        /// <param name="error">파일을 읽거나 쓰다가 난 오류.</param>
        /// <param name="again">사유를 해결한 뒤에 다시 할 일.</param>
        /// <param name="reading">읽다가 난 오류인지 정한다.</param>
        /// <param name="elsewhere">저장할 폴더를 사람이 고르는 때인지 정한다.</param>
        public static string Of(Exception error, string again, bool reading = false, bool elsewhere = false)
        {
            string other = elsewhere ? " 다른 폴더 선택." : string.Empty;
            return error switch
            {
                UnauthorizedAccessException => (reading ? "읽기" : "쓰기") + " 권한 없음." + (elsewhere ? other : " 폴더의 권한 확인."),
                DirectoryNotFoundException or DriveNotFoundException => "폴더 없음." + other,
                FileNotFoundException => "파일 없음.",
                PathTooLongException => "경로가 너무 김." + other,
                OperationCanceledException => "취소됨.",
                JsonException json => json.LineNumber is long line ? $"JSON 형식이 아님({line + 1}번째 줄)." : "JSON 형식이 아님.",
                DecoderFallbackException => "UTF-8 글자가 아님. UTF-8로 다시 저장 필요.",
                // 이 프로그램이 한국어로 적어 던진 사유는 그대로 보인다.
                InvalidDataException or InvalidOperationException => error.Message,
                ArgumentException or NotSupportedException => "경로에 쓸 수 없는 글자 있음.",
                _ => (error.HResult & 0xFFFF) switch
                {
                    Shared or Locked => $"다른 프로그램이 파일 사용 중. 그 프로그램에서 닫은 뒤 {again}.",
                    HandleFull or Full => "디스크 공간 부족." + (elsewhere ? other : $" 공간을 비운 뒤 {again}."),
                    _ => $"파일 오류 {error.HResult:X8}." + other,
                },
            };
        }
    }
}
