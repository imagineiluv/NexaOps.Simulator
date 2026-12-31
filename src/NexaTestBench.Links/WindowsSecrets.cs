using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>지금 Windows 사용자만 풀 수 있게 암호화한다(DPAPI). 파일을 다른 PC나 다른 사용자에게 옮기면 풀지 못한다.</summary>
    [SupportedOSPlatform("windows")]
    public sealed class WindowsSecrets : ISecretKeeper
    {
        public string? Seal(string secret)
        {
            try
            {
                return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), optionalEntropy: null, DataProtectionScope.CurrentUser));
            }
            catch (CryptographicException)
            {
                return null;
            }
        }

        public string? Open(string hidden)
        {
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(hidden), optionalEntropy: null, DataProtectionScope.CurrentUser));
            }
            catch (Exception error) when (error is CryptographicException or FormatException)
            {
                return null;
            }
        }
    }
}
