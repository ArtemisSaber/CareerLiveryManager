using System.Text;
using System.Text.Json;

namespace CareerLiveryManager.Core.Tests.Support;

/// <summary>
/// Builds an MSFS 2024 ".fsarchive" laid out like a real one (see <c>FsArchive</c>): "RASA", version,
/// flags and index length, zero padding to 0x20, the JSON index with its trailing NUL, then the data.
/// Text files are stored as is, as the real archives store small .cfg files; <c>compress</c> stores an
/// entry zlib-compressed instead.
/// </summary>
internal static class FsArchiveWriter
{
    public static byte[] Build(IEnumerable<(string Path, string Content)> files, string scheme = "notEncrypted", bool compress = false) =>
        Build(files.Select(f => (f.Path, Encoding.UTF8.GetBytes(f.Content))), scheme, compress);

    public static byte[] Build(IEnumerable<(string Path, byte[] Content)> files, string scheme = "notEncrypted", bool compress = false)
    {
        using var data = new MemoryStream();
        var index = new List<object>();
        foreach (var (path, content) in files)
        {
            var stored = compress ? TestTree.ZlibCompress(content) : content;
            index.Add(new { path, byteOffset = data.Length, byteSize = stored.Length, uncompressed_size = content.Length, hash = 0 });
            data.Write(stored);
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(new { encryptionSetup = new { scheme, version = 0 }, fileInfoList = index });

        using var archive = new MemoryStream();
        archive.Write("RASA"u8);
        archive.Write(BitConverter.GetBytes(2u));
        archive.Write(BitConverter.GetBytes(1u));
        archive.Write(BitConverter.GetBytes((uint)json.Length + 1));
        archive.Write(new byte[0x20 - 16]);
        archive.Write(json);
        archive.WriteByte(0);
        data.Position = 0;
        data.CopyTo(archive);
        return archive.ToArray();
    }
}
