using System.Text;

namespace CareerLiveryManager.Core.Services;

/// <summary>The package's readable .fsarchive files (top level of the package folder), read as one.
/// Encrypted archives are skipped (<see cref="FsArchive.TryOpen"/>).</summary>
internal sealed class CompiledFiles
{
    private static readonly EnumerationOptions CaseInsensitive = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        IgnoreInaccessible = true,
    };

    private readonly List<FsArchive> _archives;

    private CompiledFiles(List<FsArchive> archives) => _archives = archives;

    public static CompiledFiles Load(string packageFolder) => new(
        Directory.Exists(packageFolder)
            ? Directory.EnumerateFiles(packageFolder, "*.fsarchive", CaseInsensitive)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(FsArchive.TryOpen)
                .OfType<FsArchive>()
                .ToList()
            : new List<FsArchive>());

    public IEnumerable<string> Paths => _archives.SelectMany(a => a.Paths).Distinct();

    public byte[]? Read(string packageRelativePath) =>
        _archives.Select(a => a.Read(packageRelativePath)).FirstOrDefault(b => b is not null);

    public string? ReadText(string packageRelativePath)
    {
        var bytes = Read(packageRelativePath);
        if (bytes is null)
        {
            return null;
        }

        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// The livery.cfg of the livery in <paramref name="liveryFolder"/>: the loose file when there is
    /// one, else the copy compiled into the package's archives (official liveries). Null when neither
    /// exists or the archive is encrypted.
    /// </summary>
    public string? ReadLiveryCfg(string packageFolder, string liveryFolder)
    {
        var loose = Directory.Exists(liveryFolder)
            ? Directory.EnumerateFiles(liveryFolder, "livery.cfg", CaseInsensitive).FirstOrDefault()
            : null;
        if (loose is not null)
        {
            try
            {
                return File.ReadAllText(loose);
            }
            catch (IOException)
            {
                return null;
            }
        }

        return ReadText(Path.Combine(Path.GetRelativePath(packageFolder, liveryFolder), "livery.cfg"));
    }
}
