using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace CareerLiveryManager.Core.Services;

/// <summary>
/// Reads files out of an MSFS 2024 ".fsarchive", the "RASA" container official packages compile
/// their .cfg files into (CAREER_LIVERY_RESEARCH.md appendix B).
///
/// Layout: "RASA", then three little-endian uint32 (version, flags, index length), zero padding up
/// to 0x20, then a JSON index of that length:
/// <c>{"encryptionSetup":{"scheme":"notEncrypted",...},"fileInfoList":[{"path","byteOffset","byteSize","uncompressed_size","hash"},...]}</c>.
/// File data follows the index, with offsets counted from its end. An entry whose byteSize equals
/// its uncompressed_size is stored as is, otherwise it's zlib-compressed. Encrypted archives, or
/// anything that doesn't match this layout, aren't read: <see cref="TryOpen"/> returns null.
/// </summary>
internal sealed class FsArchive
{
    private const int IndexStart = 0x20;
    private const int MaxIndexLength = 64 * 1024 * 1024;

    private readonly string _archivePath;
    private readonly long _dataStart;
    private readonly Dictionary<string, Entry> _entries;

    private sealed record Entry(long Offset, long Size, long UncompressedSize);

    private FsArchive(string archivePath, long dataStart, Dictionary<string, Entry> entries)
    {
        _archivePath = archivePath;
        _dataStart = dataStart;
        _entries = entries;
    }

    /// <summary>Every file in the archive, as a <see cref="NormalizePath">normalized</see> package-relative path.</summary>
    public IEnumerable<string> Paths => _entries.Keys;

    /// <summary>"SimObjects\Airplanes\x" and "simobjects/airplanes/x/" both become "simobjects/airplanes/x".</summary>
    public static string NormalizePath(string packageRelativePath) =>
        packageRelativePath.Replace('\\', '/').Trim('/').ToLowerInvariant();

    public static FsArchive? TryOpen(string archivePath)
    {
        try
        {
            using var stream = File.OpenRead(archivePath);
            var header = new byte[16];
            if (stream.Read(header, 0, header.Length) != header.Length || Encoding.ASCII.GetString(header, 0, 4) != "RASA")
            {
                return null;
            }

            var indexLength = BitConverter.ToUInt32(header, 12);
            if (indexLength == 0 || indexLength > MaxIndexLength || IndexStart + indexLength > stream.Length)
            {
                return null;
            }

            var index = new byte[indexLength];
            stream.Seek(IndexStart, SeekOrigin.Begin);
            stream.ReadExactly(index);

            using var json = JsonDocument.Parse(index.AsMemory().TrimEnd((byte)0));
            var root = json.RootElement;
            if (root.TryGetProperty("encryptionSetup", out var encryption) &&
                encryption.TryGetProperty("scheme", out var scheme) &&
                !string.Equals(scheme.GetString(), "notEncrypted", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var entries = new Dictionary<string, Entry>();
            foreach (var file in root.GetProperty("fileInfoList").EnumerateArray())
            {
                entries.TryAdd(
                    NormalizePath(file.GetProperty("path").GetString() ?? string.Empty),
                    new Entry(file.GetProperty("byteOffset").GetInt64(), file.GetProperty("byteSize").GetInt64(), file.GetProperty("uncompressed_size").GetInt64()));
            }

            return new FsArchive(archivePath, IndexStart + indexLength, entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The bytes of one file, or null when the archive has no such file or it can't be read.</summary>
    public byte[]? Read(string packageRelativePath)
    {
        if (!_entries.TryGetValue(NormalizePath(packageRelativePath), out var entry))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(_archivePath);
            if (entry.Offset < 0 || entry.Size < 0 || _dataStart + entry.Offset + entry.Size > stream.Length)
            {
                return null;
            }

            var raw = new byte[entry.Size];
            stream.Seek(_dataStart + entry.Offset, SeekOrigin.Begin);
            stream.ReadExactly(raw);
            if (entry.Size == entry.UncompressedSize)
            {
                return raw;
            }

            using var zlib = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            zlib.CopyTo(plain);
            return plain.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }
}
