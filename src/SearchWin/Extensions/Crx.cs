using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SearchWin.Extensions;

public enum CrxFailure
{
    NotAnId,
    Download,
    Empty,
    NotCrx,
    BadSignature,
    Unpack,
    Theme,
    ExtensionsOff
}

/// <summary>An extension that could not be added, with a message that says why.</summary>
public sealed class CrxException : Exception
{
    public CrxFailure Failure { get; }

    public CrxException(CrxFailure failure, string message) : base(message) => Failure = failure;
}

/// <summary>
/// Chrome extensions, straight from the Chrome Web Store (upstream Crx.swift). An extension there is a .crx: a
/// zip with a signed header in front of it. It is fetched from the same public update address every Chromium
/// browser asks, the header is checked, and only then is the zip unpacked into the app's own folder.
///
/// A Chrome extension's id is not a name anybody chose: it is the first sixteen bytes of the SHA-256 of its
/// public key, written as letters a to p. So the header must carry a public key that hashes to the id that
/// was asked for, and a signature by that key over the zip that came with it. A file altered on the way, or
/// an extension passed off under another's id, fails one or the other.
/// </summary>
public static class Crx
{
    /// <summary>The Chrome version the store is told it is talking to; some extensions set a minimum.</summary>
    public const string ChromeVersion = "156.0.0.0";

    public const string UpdateBase = "https://clients2.google.com/service/update2/crx";

    private static readonly Regex IdExpression = new("(?<![a-z])([a-p]{32})(?![a-z])", RegexOptions.Compiled);
    private static readonly Regex StoreDetail = new(@"^/detail/(?:[^/]+/)?([a-p]{32})(?:/.*)?$", RegexOptions.Compiled);
    private static readonly Regex WebstoreDetail = new(@"^/webstore/detail/(?:[^/]+/)?([a-p]{32})(?:/.*)?$", RegexOptions.Compiled);

    /// <summary>Thirty-two letters from a to p, wherever they are: a bare id, a store link, an old webstore link.</summary>
    public static string? IdIn(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = IdExpression.Match(text.ToLowerInvariant());
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// The extension a store page is about: the id in its /detail/ path and nowhere else. Only on the store
    /// itself, over https, with nothing before its host.
    /// </summary>
    public static string? StoreId(Uri url)
    {
        if (!string.Equals(url.Scheme, "https", StringComparison.OrdinalIgnoreCase) || url.UserInfo.Length > 0) return null;
        var pattern = url.Host.ToLowerInvariant() switch
        {
            "chromewebstore.google.com" => StoreDetail,
            "chrome.google.com" => WebstoreDetail,
            _ => null
        };
        var m = pattern?.Match(url.AbsolutePath);
        return m is { Success: true } ? m.Groups[1].Value : null;
    }

    /// <summary>What was pasted into Settings (a store link, a bare id), as an extension id, or null.</summary>
    public static string? IdFromInput(string? text)
    {
        var trimmed = text?.Trim() ?? "";
        if (trimmed.Length == 0) return null;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return StoreId(uri);
        return Regex.IsMatch(trimmed.ToLowerInvariant(), "^[a-p]{32}$") ? trimmed.ToLowerInvariant() : null;
    }

    /// <summary>The store's public update address for one extension, with no identifier of the person in it.</summary>
    public static Uri DownloadUri(string id)
    {
        var x = Uri.EscapeDataString($"id={id}&installsource=ondemand&uc");
        return new Uri($"{UpdateBase}?response=redirect&prodversion={ChromeVersion}&acceptformat=crx3&x={x}");
    }

    /// <summary>The id's letters: each half-byte is a letter from a (0) to p (15).</summary>
    public static string Letters(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length * 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            chars[i * 2] = (char)('a' + (bytes[i] >> 4));
            chars[i * 2 + 1] = (char)('a' + (bytes[i] & 0x0f));
        }
        return new string(chars);
    }

    /// <summary>The id a public key (SubjectPublicKeyInfo DER) makes.</summary>
    public static string IdOfKey(byte[] publicKey) => Letters(SHA256.HashData(publicKey).AsSpan(0, 16));

    /// <summary>
    /// The zip inside a CRX3, once its signature has been checked against <paramref name="id"/>. Throws a
    /// <see cref="CrxException"/> and unpacks nothing when it does not hold.
    /// </summary>
    public static byte[] VerifiedZip(byte[] crx, string id)
    {
        if (crx.Length <= 12 || crx[0] != 'C' || crx[1] != 'r' || crx[2] != '2' || crx[3] != '4')
            throw new CrxException(CrxFailure.NotCrx, "What came back isn't a Chrome extension.");
        if (BitConverter.ToUInt32(crx, 4) != 3)
            throw new CrxException(CrxFailure.NotCrx, "Only the current extension format (CRX3) is supported.");

        var headerSize = (long)BitConverter.ToUInt32(crx, 8);
        if (12 + headerSize > crx.Length)
            throw new CrxException(CrxFailure.NotCrx, "What came back isn't a Chrome extension.");

        var header = crx.AsSpan(12, (int)headerSize).ToArray();
        var zip = crx.AsSpan((int)(12 + headerSize)).ToArray();

        // CrxFileHeader: 2 = sha256_with_rsa proofs, 3 = sha256_with_ecdsa proofs, 10000 = signed_header_data
        // (SignedData: 1 = crx_id).
        var fields = Protobuf(header);
        var signedHeader = fields.FirstOrDefault(f => f.Field == 10000).Bytes;
        if (signedHeader is null) throw Bad();
        var crxId = Protobuf(signedHeader).FirstOrDefault(f => f.Field == 1).Bytes;
        if (crxId is null || Letters(crxId) != id) throw Bad();

        // What is signed: a fixed prefix, the signed header, and the zip.
        var message = new MemoryStream();
        message.Write("CRX3 SignedData"u8);
        message.WriteByte(0);
        message.Write(BitConverter.GetBytes((uint)signedHeader.Length));
        message.Write(signedHeader);
        message.Write(zip);
        var signed = message.ToArray();

        // One proof whose key is the one the id is made from, and whose signature holds over the message. The
        // store adds proofs of its own; those are fine to hold too but are not the one that counts.
        foreach (var (field, bytes) in fields)
        {
            if (field is not (2 or 3)) continue;
            var proof = Protobuf(bytes);
            var key = proof.FirstOrDefault(p => p.Field == 1).Bytes;
            var signature = proof.FirstOrDefault(p => p.Field == 2).Bytes;
            if (key is null || signature is null || IdOfKey(key) != id) continue;
            if (field == 2 ? VerifyRsa(key, signature, signed) : VerifyEcdsa(key, signature, signed))
                return zip;
        }
        throw Bad();

        static CrxException Bad() => new(CrxFailure.BadSignature, "The extension's signature doesn't hold up.");
    }

    private static bool VerifyRsa(byte[] spki, byte[] signature, byte[] message)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(spki, out _);
            return rsa.VerifyData(message, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static bool VerifyEcdsa(byte[] spki, byte[] signature, byte[] message)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
            return ecdsa.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Length-delimited fields only, which is all a CRX header holds.</summary>
    private static List<(int Field, byte[] Bytes)> Protobuf(byte[] b)
    {
        var result = new List<(int, byte[])>();
        var i = 0;
        long Varint()
        {
            long value = 0;
            var shift = 0;
            while (i < b.Length)
            {
                var by = b[i++];
                value |= (long)(by & 0x7f) << shift;
                if ((by & 0x80) == 0) return value;
                shift += 7;
                if (shift > 56) return -1;
            }
            return -1;
        }

        while (i < b.Length)
        {
            var key = Varint();
            if (key < 0) break;
            var field = (int)(key >> 3);
            switch ((int)(key & 7))
            {
                case 2:
                    var length = Varint();
                    if (length < 0 || i + length > b.Length) return result;
                    result.Add((field, b.AsSpan(i, (int)length).ToArray()));
                    i += (int)length;
                    break;
                case 0: Varint(); break;
                case 1: i += 8; break;
                case 5: i += 4; break;
                default: return result;
            }
        }
        return result;
    }

    /// <summary>
    /// Unpacks a zip into <paramref name="folder"/>, which is replaced whole. An entry that would land outside
    /// it is refused, and so is anything with no manifest or a Chrome theme (which only Chrome's own window
    /// draws).
    /// </summary>
    public static void Unpack(byte[] zip, string folder)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(folder)) ?? ".";
        Directory.CreateDirectory(parent);
        var scratch = Path.Combine(parent, ".unpack-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(scratch);
            var root = Path.GetFullPath(scratch) + Path.DirectorySeparatorChar;
            using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
            {
                foreach (var entry in archive.Entries)
                {
                    var target = Path.GetFullPath(Path.Combine(scratch, entry.FullName));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new CrxException(CrxFailure.Unpack, "The extension couldn't be unpacked.");
                    if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                }
            }

            var manifest = Path.Combine(scratch, "manifest.json");
            if (!File.Exists(manifest))
                throw new CrxException(CrxFailure.Unpack, "The extension couldn't be unpacked.");
            if (IsTheme(manifest))
                throw new CrxException(CrxFailure.Theme,
                    "Chrome themes aren't supported. Color a space from its menu instead.");

            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.Move(scratch, folder);
        }
        catch (InvalidDataException)
        {
            throw new CrxException(CrxFailure.Unpack, "The extension couldn't be unpacked.");
        }
        finally
        {
            if (Directory.Exists(scratch))
            {
                try { Directory.Delete(scratch, recursive: true); } catch { }
            }
        }
    }

    private static bool IsTheme(string manifestPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("theme", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
