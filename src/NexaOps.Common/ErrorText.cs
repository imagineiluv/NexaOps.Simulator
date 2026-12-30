using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;

namespace NexaOps.Common
{
    /// <summary>
    /// 예외를 화면에 보일 짧은 한국어로 바꾼다. 우리 코드의 예외는 이미 한국어라 그대로 두고,
    /// Windows와 .NET이 영어로 주는 것(포트 사용 중, 파일 없음, 권한 없음)은 뜻을 적는다. 모르는 것은 원문을 괄호에 남긴다.
    /// </summary>
    public static class ErrorText
    {
        private const int SharingViolation = unchecked((int)0x80070020);
        private const int LockViolation = unchecked((int)0x80070021);
        private const int HandleDiskFull = unchecked((int)0x80070027);
        private const int DiskFull = unchecked((int)0x80070070);

        public static string Of(Exception error)
        {
            if (error is null) throw new ArgumentNullException(nameof(error));
            if (error is SocketException socket) return OfSocket(socket);
            // 감싸기만 한 것과 흔한 파일 오류는 .NET이 한국어로 줘도 길거나 뜻이 없다.
            if ((error is AggregateException || error is TargetInvocationException || error is TypeInitializationException) && error.InnerException != null) return Of(error.InnerException);
            if (error.HResult == SharingViolation || error.HResult == LockViolation) return "다른 프로그램이 파일을 쓰는 중";
            if (error.HResult == DiskFull || error.HResult == HandleDiskFull) return "디스크에 남은 자리 없음";
            if (IsKorean(error.Message)) return error.Message;
            if (error.InnerException is SocketException inner) return OfSocket(inner);
            switch (error)
            {
                case FileNotFoundException missing:
                    return string.IsNullOrEmpty(missing.FileName) ? "파일 없음" : "파일 없음: " + missing.FileName;
                case DirectoryNotFoundException _:
                    return "폴더 없음";
                case DriveNotFoundException _:
                    return "드라이브 없음";
                case PathTooLongException _:
                    return "경로가 너무 김";
                case UnauthorizedAccessException _:
                    return "접근 권한 없음(읽기 전용이거나 다른 사용자의 파일)";
                case System.Xml.XmlException xml:
                    return "XML 형식이 틀림" + At(xml.LineNumber);
                case System.Text.Json.JsonException json:
                    return "JSON 형식이 틀림" + At((json.LineNumber ?? -1) + 1); // 0부터 센다.
                case TimeoutException _:
                    return "시간 초과";
                case OperationCanceledException _:
                    return "취소됨";
                default:
                    return "예상하지 못한 오류 (" + error.GetType().Name + ": " + error.Message.Trim() + ")";
            }
        }

        private static string At(long line) => line > 0 ? "(" + line.ToString(System.Globalization.CultureInfo.InvariantCulture) + "째 줄)" : string.Empty;

        private static string OfSocket(SocketException error)
        {
            switch (error.SocketErrorCode)
            {
                case SocketError.AddressAlreadyInUse:
                    return "다른 프로그램이 쓰는 포트";
                case SocketError.AccessDenied:
                    return "이 포트를 열 권한 없음(Windows가 막았거나 다른 프로그램이 쓰는 중)";
                case SocketError.AddressNotAvailable:
                    return "이 PC에 없는 주소";
                case SocketError.ConnectionRefused:
                    return "상대가 연결을 받지 않음(프로그램이 꺼졌거나 포트가 다름)";
                case SocketError.TimedOut:
                    return "상대가 답하지 않음";
                case SocketError.HostUnreachable:
                case SocketError.NetworkUnreachable:
                case SocketError.NetworkDown:
                case SocketError.HostDown:
                    return "상대까지 가는 네트워크 없음";
                case SocketError.HostNotFound:
                case SocketError.NoData:
                    return "주소의 이름을 찾지 못함";
                case SocketError.ConnectionReset:
                case SocketError.ConnectionAborted:
                case SocketError.Shutdown:
                    return "연결이 끊김";
                default:
                    return IsKorean(error.Message) ? error.Message : "통신 오류 " + error.ErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + " (" + error.Message.Trim() + ")";
            }
        }

        private static bool IsKorean(string text) => text.Any(c => c >= '\uAC00' && c <= '\uD7A3');
    }
}
