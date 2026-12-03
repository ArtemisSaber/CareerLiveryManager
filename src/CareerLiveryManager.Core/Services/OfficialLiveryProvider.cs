using System.IO.Compression;
using CareerLiveryManager.Core.Models;

namespace CareerLiveryManager.Core.Services;

/// <summary>
/// Lets one of an aircraft's own official liveries be the source of a Career livery, the same way
/// a downloaded third-party livery is.
///
/// An official livery folder can't be used as it is: MSFS 2024 compiles its livery.cfg (and any
/// texture.cfg) into the package's .fsarchive, so the folder on disk only holds textures, a
/// thumbnail and zlib-compressed model parts (".gltf.fsc"/".bin.fsc"), and the livery merge only
/// reads loose .gltf/.bin - see CAREER_LIVERY_RESEARCH.md sections 1, 3 and 22.
/// <see cref="Stage"/> copies one into a scratch folder laid out like a downloaded livery
/// (SimObjects\Airplanes\&lt;aircraft&gt;\liveries\&lt;vendor&gt;\&lt;name&gt;, with a livery.cfg),
/// so the preview, PackageBuilder and the activity slots handle it exactly like any other livery.
/// Official content is only ever read.
/// </summary>
public sealed class OfficialLiveryProvider
{
    private static readonly EnumerationOptions CaseInsensitive = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        IgnoreInaccessible = true,
    };

    private static readonly EnumerationOptions CaseInsensitiveRecursive = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
    };

    /// <summary>
    /// The official liveries installed for <paramref name="aircraft"/>: every folder under its vendor
    /// liveries folder that holds paint (a texture folder or a model part). Folders starting with "_"
    /// are shared assets other liveries borrow from, not liveries, so they're left out.
    /// </summary>
    public IReadOnlyList<OfficialLiveryInfo> List(AircraftInfo aircraft)
    {
        if (!Directory.Exists(aircraft.VendorPath))
        {
            return Array.Empty<OfficialLiveryInfo>();
        }

        return Directory.EnumerateDirectories(aircraft.VendorPath)
            .Select(dir => (Path: dir, Name: Path.GetFileName(dir)))
            .Where(d => !d.Name.StartsWith('_') && !d.Name.StartsWith('!') && HoldsPaint(d.Path))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new OfficialLiveryInfo
            {
                FolderPath = d.Path,
                FolderName = d.Name,
                ThumbnailPath = FindThumbnail(d.Path),
            })
            .ToList();
    }

    /// <summary>
    /// Copies <paramref name="livery"/> into a new folder under <paramref name="workspaceRoot"/>, laid
    /// out like a downloaded livery, and returns that folder: hand it to
    /// <see cref="LiverySourceInspector.Inspect"/>. Every ".fsc" file is decompressed (".fsc" dropped
    /// from its name); everything else is copied as is. A livery.cfg is written when the folder has
    /// none, which is always the case for MSFS 2024's own content. Nothing is left behind on failure.
    /// </summary>
    public string Stage(OfficialLiveryInfo livery, AircraftInfo aircraft, string workspaceRoot, CancellationToken cancellationToken = default)
    {
        var root = Path.Combine(Path.GetFullPath(workspaceRoot), "official-" + Guid.NewGuid().ToString("N")[..8]);
        var dest = Path.Combine(root, "SimObjects", "Airplanes", aircraft.SimObjectName, "liveries", aircraft.VendorName, livery.FolderName);

        try
        {
            Directory.CreateDirectory(dest);

            foreach (var file in Directory.EnumerateFiles(livery.FolderPath, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var target = Path.Combine(dest, Path.GetRelativePath(livery.FolderPath, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                if (file.EndsWith(".fsc", StringComparison.OrdinalIgnoreCase) && TryDecompressZlib(file, target[..^".fsc".Length]))
                {
                    continue;
                }

                File.Copy(file, target, overwrite: true);
            }

            if (!Directory.EnumerateFiles(dest, "livery.cfg", CaseInsensitive).Any())
            {
                File.WriteAllText(Path.Combine(dest, "livery.cfg"), BuildLiveryCfg(livery.FolderName));
            }

            return root;
        }
        catch
        {
            TryDeleteFolder(root);
            throw;
        }
    }

    /// <summary>
    /// The smallest livery.cfg the game accepts. The official one's other settings (required_tags,
    /// registration colors...) live in the compiled .fsarchive and can't be read back, so the
    /// livery applies to every version of the aircraft and keeps the game's default registration.
    /// </summary>
    internal static string BuildLiveryCfg(string name) =>
        "; Written by Career Livery Manager: MSFS 2024 doesn't ship official livery.cfg files as loose files.\r\n" +
        "[VERSION]\r\n" +
        "major = 1\r\n" +
        "minor = 0\r\n" +
        "\r\n" +
        "[GENERAL]\r\n" +
        $"Name = \"{name.Replace("\"", string.Empty)}\"\r\n";

    private static bool HoldsPaint(string liveryFolder) =>
        Directory.EnumerateDirectories(liveryFolder, "*", CaseInsensitive)
            .Select(Path.GetFileName)
            .Any(n => string.Equals(n, "texture", StringComparison.OrdinalIgnoreCase) ||
                      n!.StartsWith("texture.", StringComparison.OrdinalIgnoreCase) ||
                      n.StartsWith("model.", StringComparison.OrdinalIgnoreCase));

    private static string? FindThumbnail(string liveryFolder) =>
        Directory.EnumerateFiles(liveryFolder, "thumbnail*.png", CaseInsensitiveRecursive)
            .Concat(Directory.EnumerateFiles(liveryFolder, "thumbnail*.jpg", CaseInsensitiveRecursive))
            .OrderBy(f => f.Length) // "thumbnail.png" over "thumbnail_small.png"
            .FirstOrDefault();

    /// <summary>
    /// Writes the zlib-decompressed contents of <paramref name="source"/> to <paramref name="target"/>.
    /// Returns false, leaving no file behind, when the source isn't a zlib stream after all, so the
    /// caller can copy it unchanged instead.
    /// </summary>
    private static bool TryDecompressZlib(string source, string target)
    {
        using (var probe = File.OpenRead(source))
        {
            var header = new byte[2];
            if (probe.Read(header, 0, 2) < 2 || (header[0] & 0x0F) != 8 || ((header[0] << 8) | header[1]) % 31 != 0)
            {
                return false;
            }
        }

        try
        {
            using var input = File.OpenRead(source);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = File.Create(target);
            zlib.CopyTo(output);
            return true;
        }
        catch (InvalidDataException)
        {
            File.Delete(target);
            return false;
        }
    }

    private static void TryDeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
