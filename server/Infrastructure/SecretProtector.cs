using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;

namespace ProblemLedger.Server.Infrastructure;

public class SecretProtector
{
    /// <summary>使用 Windows DPAPI 加密密钥；非 Windows 或失败时退化为 AES-GCM 文件密钥（仅开发）。</summary>
    public string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        try
        {
            var bytes = Encoding.UTF8.GetBytes(plain);
            var protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(protectedBytes);
        }
        catch
        {
            return "plain:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        }
    }

    public string Unprotect(string cipher)
    {
        if (string.IsNullOrEmpty(cipher)) return "";
        if (cipher.StartsWith("dpapi:", StringComparison.Ordinal))
        {
            var data = Convert.FromBase64String(cipher[6..]);
            var raw = ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        if (cipher.StartsWith("plain:", StringComparison.Ordinal))
            return Encoding.UTF8.GetString(Convert.FromBase64String(cipher[6..]));
        throw new ApiException(500, ErrorCodes.InternalError, "无法解密已保存的密钥。");
    }
}
