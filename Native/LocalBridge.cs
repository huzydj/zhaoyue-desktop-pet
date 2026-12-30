using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Zhaoyue;

// Linux and WSL can supply a token explicitly. Native Windows can instead
// read the protected file in place, under the account that ran gateway init.
internal static class LocalBridge
{
    internal static string Token(Connection connection)
    {
        string? value = connection.Token;
        if (connection.TokenFile is { } path)
        {
            if (value != null || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                !Path.GetFileName(path).Equals("desktop-pet.token", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请指定本机桌宠令牌文件，勿同时填写 token。");
            try
            {
                var file = new FileInfo(path);
                if (file.Length is <= 0 or > 16384 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException();
                string source = File.ReadAllText(path).TrimEnd('\n', '\r');
                const string prefix = "dpapi:v1:";
                if (!source.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidDataException();
                byte[] clear = ProtectedData.Unprotect(Convert.FromBase64String(source[prefix.Length..]),
                    null, DataProtectionScope.CurrentUser);
                try { value = Encoding.UTF8.GetString(clear); }
                finally { CryptographicOperations.ZeroMemory(clear); }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                                                 FormatException or CryptographicException)
            {
                throw new InvalidDataException("无法读取本机桌宠令牌，请使用运行初始化的 Windows 账号。");
            }
        }
        if (!Regex.IsMatch(value ?? "", @"\A[0-9a-f]{64}\z"))
            throw new InvalidDataException("本地连接需要桌宠网关生成的 64 位十六进制令牌。");
        return value!;
    }
}
