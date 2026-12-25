using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ProblemLedger.Server.Domain;
using SkiaSharp;

namespace ProblemLedger.Server.Infrastructure;

public class AppPaths
{
    public string Root { get; }
    public string DataDir { get; }
    public string PhotosDir { get; }
    public string ThumbsDir { get; }
    public string BackupsDir { get; }
    public string LogsDir { get; }
    public string CertsDir { get; }
    public string TempDir { get; }

    public AppPaths(string dataDir)
    {
        DataDir = Path.GetFullPath(dataDir);
        Root = Path.GetDirectoryName(DataDir) ?? DataDir;
        PhotosDir = Path.Combine(DataDir, "photos");
        ThumbsDir = Path.Combine(PhotosDir, "thumbs");
        BackupsDir = Path.Combine(DataDir, "backups");
        LogsDir = Path.Combine(DataDir, "logs");
        CertsDir = Path.Combine(DataDir, "certs");
        TempDir = Path.Combine(DataDir, "tmp");
        foreach (var dir in new[] { DataDir, PhotosDir, ThumbsDir, BackupsDir, LogsDir, CertsDir, TempDir })
            Directory.CreateDirectory(dir);
    }
}

public class PhotoStore
{
    private readonly AppPaths _paths;
    private readonly int _maxBytes;

    public PhotoStore(AppPaths paths, int maxPhotoMb = 20)
    {
        _paths = paths;
        _maxBytes = maxPhotoMb * 1024 * 1024;
    }

    public int MaxBytes => _maxBytes;

    public string PhotoPath(string sha256, string ext)
    {
        ValidateSha(sha256);
        return Path.Combine(_paths.PhotosDir, sha256[..2], $"{sha256}.{ext}");
    }

    public string ThumbPath(string sha256)
    {
        ValidateSha(sha256);
        return Path.Combine(_paths.ThumbsDir, $"{sha256}.jpg");
    }

    private static void ValidateSha(string sha256)
    {
        if (sha256.Length != 64 || !sha256.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            throw new ProblemLedger.Server.Domain.ApiException(400, ProblemLedger.Server.Domain.ErrorCodes.ValidationError, "SHA-256 非法");
    }

    /// <summary>保存照片（内容寻址、幂等）：先写临时文件、校验、原子改名。</summary>
    public PhotoFileInfo Save(byte[] content, string expectedSha256)
    {
        if (content.Length == 0) throw new ProblemLedger.Server.Domain.ApiException(400, "PHOTO_INVALID", "照片内容为空。");
        if (content.Length > _maxBytes)
            throw new ProblemLedger.Server.Domain.ApiException(413, ProblemLedger.Server.Domain.ErrorCodes.PhotoTooLarge, $"照片超过大小上限 {_maxBytes / (1024 * 1024)} MB。");

        var actualSha = Db.Sha256Hex(content);
        expectedSha256 = expectedSha256.ToLowerInvariant();
        if (!string.Equals(actualSha, expectedSha256, StringComparison.Ordinal))
            throw new ProblemLedger.Server.Domain.ApiException(400, ProblemLedger.Server.Domain.ErrorCodes.PhotoHashMismatch,
                "上传内容与声明的 SHA-256 不符。", new() { ["expected"] = expectedSha256, ["actual"] = actualSha });

        var (mime, ext) = SniffMime(content);
        if (mime == null)
            throw new ProblemLedger.Server.Domain.ApiException(400, ProblemLedger.Server.Domain.ErrorCodes.PhotoInvalid, "文件不是受支持的图片格式（JPEG/PNG/WebP/HEIC）。");

        int width = 0, height = 0;
        using (var bmp = SKBitmap.Decode(content))
        {
            if (bmp == null)
                throw new ProblemLedger.Server.Domain.ApiException(400, ProblemLedger.Server.Domain.ErrorCodes.PhotoInvalid, "图片解码失败，文件可能已损坏。");
            width = bmp.Width;
            height = bmp.Height;
            if (width <= 0 || height <= 0 || (long)width * height > 100_000_000L)
                throw new ProblemLedger.Server.Domain.ApiException(400, ProblemLedger.Server.Domain.ErrorCodes.PhotoInvalid, "图片像素尺寸异常。");
        }

        var target = PhotoPath(actualSha, ext);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (!File.Exists(target))
        {
            var tmp = Path.Combine(_paths.TempDir, $"{actualSha}.{Guid.NewGuid():N}.part");
            try
            {
                File.WriteAllBytes(tmp, content);
                var verify = Db.Sha256Hex(File.ReadAllBytes(tmp));
                if (verify != actualSha) throw new ProblemLedger.Server.Domain.ApiException(500, "INTERNAL_ERROR", "临时文件校验失败");
                File.Move(tmp, target, overwrite: false);
            }
            finally
            {
                if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { /* ignore */ } }
            }
        }

        EnsureThumbnail(content, actualSha);

        return new PhotoFileInfo { Sha256 = actualSha, SizeBytes = content.Length, Width = width, Height = height, Mime = mime, Ext = ext };
    }

    private void EnsureThumbnail(byte[] content, string sha256)
    {
        var thumbPath = ThumbPath(sha256);
        if (File.Exists(thumbPath)) return;
        try
        {
            using var bmp = SKBitmap.Decode(content);
            if (bmp == null) return;
            var scale = Math.Min(1.0, 320.0 / Math.Max(bmp.Width, bmp.Height));
            var w = Math.Max(1, (int)Math.Round(bmp.Width * scale));
            var h = Math.Max(1, (int)Math.Round(bmp.Height * scale));
            using var resized = bmp.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
            if (resized == null) return;
            using var image = SKImage.FromBitmap(resized);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 80);
            var tmp = thumbPath + ".part";
            using (var fs = File.Open(tmp, FileMode.Create, FileAccess.Write))
                data.SaveTo(fs);
            File.Move(tmp, thumbPath, overwrite: true);
        }
        catch
        {
            // 缩略图失败不影响原图保存
        }
    }

    public (string? Mime, string Ext) SniffMime(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ("image/jpeg", "jpg");
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return ("image/png", "png");
        if (b.Length >= 12 && b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F'
            && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') return ("image/webp", "webp");
        if (b.Length >= 12 && b[4] == (byte)'f' && b[5] == (byte)'t' && b[6] == (byte)'y' && b[7] == (byte)'p'
            && ((b[8] == (byte)'h' && b[9] == (byte)'e' && b[10] == (byte)'i') || (b[8] == (byte)'m' && b[9] == (byte)'i' && b[10] == (byte)'f')))
            return ("image/heic", "heic");
        return (null, "bin");
    }

    public string? FindExistingPath(string sha256, out string? mime)
    {
        foreach (var ext in new[] { "jpg", "png", "webp", "heic" })
        {
            var p = PhotoPathProvider(sha256, ext);
            if (File.Exists(p))
            {
                mime = MimeFromExt(ext);
                return p;
            }
        }
        mime = null;
        return null;
    }

    private string PhotoPathProvider(string sha256, string ext) => PhotoPath(sha256, ext);

    private static string MimeFromExt(string ext) => ext switch
    {
        "jpg" => "image/jpeg",
        "png" => "image/png",
        "webp" => "image/webp",
        "heic" => "image/heic",
        _ => "application/octet-stream"
    };

}

public class CertificateStore
{
    private readonly AppPaths _paths;
    private readonly string _serverId;

    public CertificateStore(AppPaths paths, string serverId)
    {
        _paths = paths;
        _serverId = serverId;
    }

    private string PfxPath => Path.Combine(_paths.CertsDir, "server.pfx");
    private string FingerprintPath => Path.Combine(_paths.CertsDir, "fingerprint.txt");

    public X509Certificate2 GetOrCreate()
    {
        if (File.Exists(PfxPath) && File.Exists(FingerprintPath))
        {
            try
            {
                var cert = X509CertificateLoader.LoadPkcs12(File.ReadAllBytes(PfxPath), null,
                    X509KeyStorageFlags.Exportable);
                if (cert.NotAfter > DateTime.Now.AddDays(30)) return cert;
            }
            catch
            {
                // 证书损坏时重新生成，手机需重新配对
            }
        }
        var created = CreateSelfSigned();
        var pfxBytes = created.Export(X509ContentType.Pfx);
        var tmp = PfxPath + ".tmp";
        File.WriteAllBytes(tmp, pfxBytes);
        File.Move(tmp, PfxPath, overwrite: true);
        File.WriteAllText(FingerprintPath, Fingerprint(created));
        return created;
    }

    private X509Certificate2 CreateSelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN=ProblemLedger-{_serverId}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.Any);
        try
        {
            foreach (var ip in NetworkUtil.GetLanIPv4Addresses())
                san.AddIpAddress(ip);
        }
        catch { /* ignore */ }
        req.CertificateExtensions.Add(san.Build());
        var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    public static string Fingerprint(X509Certificate2 cert)
    {
        var hash = SHA256.HashData(cert.RawData);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

public static class NetworkUtil
{
    public static List<IPAddress> GetLanIPv4Addresses()
    {
        var result = new List<IPAddress>();
        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                    var bytes = ua.Address.GetAddressBytes();
                    // 跳过 APIPA 链路本地地址（169.254.x.x），它们无法被手机访问
                    if (bytes[0] == 169 && bytes[1] == 254) continue;
                    result.Add(ua.Address);
                }
            }
        }
        catch { /* ignore */ }
        if (result.Count == 0) result.Add(IPAddress.Loopback);
        return result.Distinct().ToList();
    }

    /// <summary>是否为回环来源（127.0.0.0/8、::1 及 IPv4 映射地址）；null 视为进程内调用。</summary>
    public static bool IsLoopback(IPAddress? address)
    {
        if (address == null) return true;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return IPAddress.IsLoopback(address);
    }

    /// <summary>把 IPv4 映射的 IPv6 地址（::ffff:192.168.0.20）规整为纯 IPv4 文本，便于界面显示与阅读。</summary>
    public static string? NormalizeIp(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return ip;
        return IPAddress.TryParse(ip, out var addr) && addr.IsIPv4MappedToIPv6 ? addr.MapToIPv4().ToString() : ip;
    }
}
