using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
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
/// (SimObjects\Airplanes\&lt;aircraft&gt;\liveries\&lt;vendor&gt;\&lt;name&gt;), with the livery.cfg and
/// texture.cfg files read back out of the .fsarchive (<see cref="FsArchive"/>), so the preview,
/// PackageBuilder and the activity slots handle it exactly like any other livery.
///
/// The texture.cfg matters most. An official livery often holds only the textures that differ
/// (the Citation X's hold three 64x64 stripe colours) and gets everything else - the fuselage base
/// paint, the stripe masks - from the aircraft's own texture folders, without a texture.cfg of its
/// own: its compiled package resolves that. A copy in a Community package has no such help and
/// rendered all white in-game, so every texture folder without one gets a texture.cfg whose
/// fallbacks reach those folders (<see cref="BaseTextureChain"/>).
/// Official content is only ever read.
/// </summary>
public sealed partial class OfficialLiveryProvider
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
    /// The official liveries installed for <paramref name="aircraft"/>: every folder that holds paint
    /// (a texture folder or a model part) under its official liveries folders
    /// (<see cref="AircraftInfo.OfficialLiveryFolders"/>: usually just its vendor folder, several
    /// painters' folders on the TFDi MD-11). Folders starting with "_" are shared assets other liveries
    /// borrow from, not liveries, so they're left out. Each one's required_tags is read from the
    /// package's readable archives, for picking the liveries that fit one aircraft version.
    /// </summary>
    public IReadOnlyList<OfficialLiveryInfo> List(AircraftInfo aircraft)
    {
        var vendorDirs = aircraft.OfficialLiveryFolders.Where(Directory.Exists).ToList();
        if (vendorDirs.Count == 0)
        {
            return Array.Empty<OfficialLiveryInfo>();
        }

        var showVendor = vendorDirs.Count > 1;
        var compiled = new Lazy<CompiledFiles>(() => CompiledFiles.Load(aircraft.PackageFolder));
        return vendorDirs
            .SelectMany(Directory.EnumerateDirectories)
            .Select(dir => (Path: dir, Name: Path.GetFileName(dir), Vendor: Path.GetFileName(Path.GetDirectoryName(dir))))
            .Where(d => !d.Name.StartsWith('_') && !d.Name.StartsWith('!') && HoldsPaint(d.Path))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.Vendor, StringComparer.OrdinalIgnoreCase)
            .Select(d => new OfficialLiveryInfo
            {
                FolderPath = d.Path,
                FolderName = d.Name,
                DisplayName = showVendor ? $"{d.Vendor}/{d.Name}" : d.Name,
                ThumbnailPath = FindThumbnail(d.Path),
                RequiredTags = LiveryCfgEditor.ParseRequiredTags(compiled.Value.ReadLiveryCfg(aircraft.PackageFolder, d.Path)),
            })
            .ToList();
    }

    /// <summary>
    /// Copies <paramref name="livery"/> into a new folder under <paramref name="workspaceRoot"/>, laid
    /// out like a downloaded livery, and returns that folder: hand it to
    /// <see cref="LiverySourceInspector.Inspect"/>. Every ".fsc" file is decompressed (".fsc" dropped
    /// from its name); everything else is copied as is. A livery.cfg is written when the folder has
    /// none, which is always the case for MSFS 2024's own content. A livery that paints with another
    /// livery's 3D model gets a copy of that model (<see cref="FindModelDonor"/>), one whose models
    /// are only in the encrypted .fsarchive points at them (<see cref="PointAtArchivedModels"/>), and each model
    /// folder gets the livery.xml the game needs to merge it (<see cref="WriteMissingLiveryXmls"/>).
    /// What was inferred along the way is added to <paramref name="notes"/>. Nothing is left behind
    /// on failure.
    /// </summary>
    public string Stage(OfficialLiveryInfo livery, AircraftInfo aircraft, string workspaceRoot, ICollection<string>? notes = null, CancellationToken cancellationToken = default)
    {
        var root = Path.Combine(Path.GetFullPath(workspaceRoot), "official-" + Guid.NewGuid().ToString("N")[..8]);
        var dest = Path.Combine(root, "SimObjects", "Airplanes", aircraft.SimObjectName, "liveries", aircraft.VendorName, livery.FolderName);

        try
        {
            Directory.CreateDirectory(dest);
            CopyDecompressingFsc(livery.FolderPath, dest, cancellationToken);

            var compiled = CompiledFiles.Load(aircraft.PackageFolder);
            var liveryRelative = Path.GetRelativePath(aircraft.PackageFolder, livery.FolderPath);
            WriteMissingCompiledFiles(dest, liveryRelative, compiled);
            PointAtArchivedModels(livery, aircraft, liveryRelative, dest, notes);

            if (!ModelFolders(dest).Any())
            {
                var donor = FindModelDonor(livery, aircraft);
                if (donor is not null)
                {
                    foreach (var modelFolder in ModelFolders(donor))
                    {
                        CopyDecompressingFsc(modelFolder, Path.Combine(dest, Path.GetFileName(modelFolder)), cancellationToken);
                    }

                    notes?.Add($"'{livery.FolderName}' has no 3D paint model of its own; using the one from '{Path.GetFileName(donor)}', the official livery that shares the most of its colour files.");
                }
                else if (Directory.EnumerateDirectories(livery.VendorPath).Any(d => !PathsEqual(d, livery.FolderPath) && ModelFolders(d).Any()))
                {
                    notes?.Add($"'{livery.FolderName}' has no 3D paint model of its own and it's unclear which other livery's it uses, so none was added: in-game it may show without its stripes or decals.");
                }
            }

            if (!Directory.EnumerateFiles(dest, "livery.cfg", CaseInsensitive).Any())
            {
                var officialCfg = compiled.ReadText(Path.Combine(liveryRelative, "livery.cfg"));
                File.WriteAllText(
                    Path.Combine(dest, "livery.cfg"),
                    officialCfg is null ? BuildLiveryCfg(livery.FolderName) : WithoutSelectionSection(officialCfg));
            }

            WriteMissingTextureCfgs(dest, liveryRelative, livery, aircraft, compiled);
            WriteMissingLiveryXmls(dest, aircraft, notes);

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

    /// <summary>
    /// The official livery.cfg minus its [Selection] section. required_tags there ties a livery to
    /// one version of the aircraft (the Citation X's "standard" or "winglets"), and Career may fly
    /// either, so the copy applies to every version, like a livery.cfg written from scratch.
    /// Everything else, e.g. the registration colour in [Panel_DynamicParameters], is kept.
    /// </summary>
    internal static string WithoutSelectionSection(string officialLiveryCfg)
    {
        var lines = new List<string>
        {
            "; Official livery.cfg (compiled into the aircraft's .fsarchive), copied by Career Livery Manager minus its Selection section (required_tags), so it applies to every version of the aircraft unless a Selection section below names one.",
        };

        var inSelection = false;
        foreach (var line in officialLiveryCfg.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('['))
            {
                inSelection = trimmed.StartsWith("[Selection]", StringComparison.OrdinalIgnoreCase);
            }

            if (!inSelection)
            {
                lines.Add(line);
            }
        }

        return string.Join("\r\n", lines).TrimEnd() + "\r\n";
    }

    internal static string BuildTextureCfg(IEnumerable<string> fallbacks) =>
        "; Written by Career Livery Manager: lets this copy of an official livery find the aircraft's base textures (the official livery gets them from its compiled package).\r\n" +
        "[fltsim]\r\n" +
        string.Concat(fallbacks.Select((f, i) => $"fallback.{i + 1}={f}\r\n"));

    /// <summary>
    /// Gives every texture folder of the staged livery a texture.cfg: the official one when the
    /// .fsarchive has it (also creating folders that exist only there, like the Citation X's winglets
    /// liveries, which hold nothing but a texture.cfg pointing at their standard twin), else one built
    /// from <see cref="BaseTextureChain"/>. A folder that already has one keeps it.
    /// </summary>
    private static void WriteMissingTextureCfgs(string dest, string liveryRelative, OfficialLiveryInfo livery, AircraftInfo aircraft, CompiledFiles compiled)
    {
        var liveryPrefix = FsArchive.NormalizePath(liveryRelative) + "/";
        var compiledFolders = compiled.Paths
            .Where(p => p.StartsWith(liveryPrefix, StringComparison.Ordinal) && p.EndsWith("/texture.cfg", StringComparison.Ordinal))
            .Select(p => p[liveryPrefix.Length..^"/texture.cfg".Length])
            .Where(IsTextureFolderName);
        var looseFolders = Directory.EnumerateDirectories(dest, "texture*", CaseInsensitive)
            .Select(d => Path.GetFileName(d)!)
            .Where(IsTextureFolderName);

        foreach (var folderName in looseFolders.Concat(compiledFolders).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var folder = Directory.EnumerateDirectories(dest, folderName, CaseInsensitive).FirstOrDefault() ?? Path.Combine(dest, folderName);
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "texture.cfg", CaseInsensitive).Any())
            {
                continue;
            }

            var official = compiled.Read(Path.Combine(liveryRelative, folderName, "texture.cfg"));
            if (official is not null)
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, "texture.cfg"), official);
                continue;
            }

            var chain = BaseTextureChain(folderName, livery, aircraft, compiled);
            if (chain.Count > 0)
            {
                File.WriteAllText(Path.Combine(folder, "texture.cfg"), BuildTextureCfg(chain));
            }
        }
    }

    /// <summary>
    /// Where a livery texture folder should look for what it doesn't hold. Taken, in this order of
    /// preference, from the compiled texture.cfg files of the aircraft's other official liveries (same
    /// folder name first), of its attachments' "texture" folders, or else the SimObject's
    /// common\texture folder if it exists on disk. Only fallbacks that climb exactly four levels, out of
    /// the livery to the SimObject folder (the Citation X's "..\..\..\..\common\texture"), are
    /// borrowed: those resolve the same from any livery, unlike "..\..\&lt;other livery&gt;\texture".
    /// Empty when there's nothing to go on.
    /// </summary>
    private static IReadOnlyList<string> BaseTextureChain(string textureFolderName, OfficialLiveryInfo livery, AircraftInfo aircraft, CompiledFiles compiled)
    {
        var simObjectFolder = Path.GetDirectoryName(Path.GetDirectoryName(livery.VendorPath))!;
        var vendor = Regex.Escape(FsArchive.NormalizePath(Path.GetRelativePath(aircraft.PackageFolder, livery.VendorPath)));
        var simObject = Regex.Escape(FsArchive.NormalizePath(Path.GetRelativePath(aircraft.PackageFolder, simObjectFolder)));
        var sameFolder = Regex.Escape(textureFolderName.ToLowerInvariant());

        var sources = new[]
        {
            new Regex($"^{vendor}/[^/]+/{sameFolder}/texture\\.cfg$"),
            new Regex($"^{vendor}/[^/]+/texture(\\.[^/]*)?/texture\\.cfg$"),
            new Regex($"^{simObject}/attachments/[^/]+/[^/]+/texture/texture\\.cfg$"),
        };

        var paths = compiled.Paths.Order(StringComparer.Ordinal).ToList();
        foreach (var source in sources)
        {
            foreach (var path in paths.Where(p => source.IsMatch(p)))
            {
                var chain = FallbacksToTheSimObjectFolder(compiled.ReadText(path));
                if (chain.Count > 0)
                {
                    return chain;
                }
            }
        }

        return Directory.Exists(Path.Combine(simObjectFolder, "common", "texture"))
            ? new[] { @"..\..\..\..\common\texture" }
            : Array.Empty<string>();
    }

    private static List<string> FallbacksToTheSimObjectFolder(string? textureCfg) =>
        textureCfg is null
            ? new List<string>()
            : FallbackLine().Matches(textureCfg)
                .Select(m => m.Groups["value"].Value.Trim())
                .Where(v => v.Split('\\', '/').TakeWhile(s => s == "..").Count() == 4)
                .ToList();

    private static bool IsTextureFolderName(string name) =>
        string.Equals(name, "texture", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("texture.", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\s*fallback\.\d+\s*=\s*(?<value>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex FallbackLine();

    /// <summary>
    /// The official livery whose 3D paint model <paramref name="livery"/> uses, when it has none of its
    /// own. On the Citation X, liveries 04, 06 and 07 only recolour another livery's stripe geometry
    /// (MSFS loads livery05's model.fuselage/livery_5.gltf for livery06), and copied without it the
    /// plane rendered plain white. That link sits in the package's encrypted .fsarchive, so it's
    /// inferred: the sibling with a model.* folder that has the most texture files byte-identical to
    /// this livery's at the same path (a family of liveries shares its accent colours). Null when the
    /// livery has a model of its own, no sibling has one, or no single sibling matches best.
    /// </summary>
    internal static string? FindModelDonor(OfficialLiveryInfo livery, AircraftInfo aircraft)
    {
        if (ModelFolders(livery.FolderPath).Any() || !Directory.Exists(livery.VendorPath))
        {
            return null;
        }

        var own = TextureFiles(livery.FolderPath);
        var ranked = Directory.EnumerateDirectories(livery.VendorPath)
            .Where(d => !PathsEqual(d, livery.FolderPath))
            .Where(d => !Path.GetFileName(d).StartsWith('_') && !Path.GetFileName(d).StartsWith('!'))
            .Where(d => ModelFolders(d).Any())
            .Select(d =>
            {
                var theirs = TextureFiles(d);
                var shared = own.Count(f => theirs.TryGetValue(f.Key, out var other) && SameContent(f.Value, other));
                return (Folder: d, Shared: shared);
            })
            .OrderByDescending(c => c.Shared)
            .ThenBy(c => c.Folder, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (ranked.Count == 0 || ranked[0].Shared == 0 || (ranked.Count > 1 && ranked[1].Shared == ranked[0].Shared))
        {
            return null;
        }

        return ranked[0].Folder;
    }

    /// <summary>
    /// The game merges a livery's model.&lt;part&gt; glTF into the aircraft only when it's named
    /// "&lt;anything&gt;_LOD&lt;n&gt;.gltf" or a livery.xml beside it lists it (SDK, "Modular SimObject
    /// Merging"). Official models are named otherwise (the Citation X's "livery_5.gltf") and their
    /// livery.xml is in the encrypted .fsarchive: copied without one, the game lists the folder,
    /// loads nothing from it, and the plane shows unpainted. This writes one per model folder that
    /// needs it, using the folder's only glTF for every LOD the aircraft's own models have.
    /// </summary>
    private static void WriteMissingLiveryXmls(string dest, AircraftInfo aircraft, ICollection<string>? notes)
    {
        var lodCount = (int?)null;
        foreach (var modelFolder in ModelFolders(dest))
        {
            if (Directory.EnumerateFiles(modelFolder, "livery.xml", CaseInsensitive).Any())
            {
                continue;
            }

            var gltfs = Directory.EnumerateFiles(modelFolder, "*.gltf", CaseInsensitive).ToList();
            if (gltfs.Count == 0 || gltfs.Any(g => LodFileName().IsMatch(Path.GetFileName(g))))
            {
                continue;
            }

            if (gltfs.Count > 1)
            {
                notes?.Add($"'{Path.GetFileName(modelFolder)}' has {gltfs.Count} models and no livery.xml saying how they're used, so none was written: in-game that part may show unpainted.");
                continue;
            }

            lodCount ??= AircraftLodCount(aircraft);
            File.WriteAllText(Path.Combine(modelFolder, "livery.xml"), BuildLiveryXml(Path.GetFileName(gltfs[0]), lodCount.Value));
        }
    }

    internal static string BuildLiveryXml(string modelFile, int lodCount) =>
        BuildLiveryXml(Enumerable.Repeat(modelFile, lodCount).ToList());

    /// <summary>A livery.xml whose LOD n uses <paramref name="modelFilePerLod"/>[n].</summary>
    internal static string BuildLiveryXml(IReadOnlyList<string> modelFilePerLod)
    {
        var lodCount = modelFilePerLod.Count;
        var xml = new StringBuilder()
            .Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n")
            .Append("<!-- Written by Career Livery Manager: the official livery.xml is in the aircraft's encrypted package. -->\r\n")
            .Append("<ModelInfo version=\"1.1\">\r\n")
            .Append("\t<LODS>\r\n");
        for (var lod = 0; lod < lodCount; lod++)
        {
            var minSize = lod == lodCount - 1 ? 0 : 100 >> lod;
            xml.Append($"\t\t<LOD minSize=\"{minSize}\" ModelFile=\"{System.Security.SecurityElement.Escape(modelFilePerLod[lod])}\"/>\r\n");
        }

        return xml.Append("\t</LODS>\r\n</ModelInfo>\r\n").ToString();
    }

    /// <summary>The most LODs any one of the aircraft's own models has ("x_lod00" to "x_lod05" is 6),
    /// counting the loose model files under its attachments and common folders; 1 if none are found.</summary>
    private static int AircraftLodCount(AircraftInfo aircraft)
    {
        var simObjectFolder = Path.GetDirectoryName(Path.GetDirectoryName(aircraft.VendorPath))!;
        var most = new[] { "attachments", "common" }
            .Select(f => Path.Combine(simObjectFolder, f))
            .Where(Directory.Exists)
            .SelectMany(f => Directory.EnumerateFiles(f, "*", CaseInsensitiveRecursive))
            .Select(f => (Folder: Path.GetDirectoryName(f)!, Match: LodFileName().Match(Path.GetFileName(f))))
            .Where(x => x.Match.Success)
            .GroupBy(x => (x.Folder, Base: x.Match.Groups["base"].Value.ToLowerInvariant()))
            .Select(g => g.Select(x => int.Parse(x.Match.Groups["lod"].Value)).Distinct().Count())
            .DefaultIfEmpty(1)
            .Max();
        return Math.Clamp(most, 1, 10);
    }

    [GeneratedRegex(@"^(?<base>.+)_lod(?<lod>\d+)\.gltf(\.fsc)?$", RegexOptions.IgnoreCase)]
    private static partial Regex LodFileName();

    /// <summary>
    /// Some official liveries paint with 3D models that exist only inside the package's encrypted
    /// .fsarchive: each painted 707 livery's airline markings are "model.airframe/
    /// livery_airframe_lod00.gltf", "model.tail/tail_lod00.gltf"... in its own folder (copied without
    /// them the plane showed its bare white base paint), and the CJ4's loose model folders hold LODs
    /// 1 to 7 but not LOD 0. They can't be copied, but the package's _model_stats.json names every
    /// model it has, and the game resolves a path into another package like any other: each such
    /// model folder gets a livery.xml listing its LODs in order, the copied file where there is one
    /// and the original ("..\..\panam\model.airframe\livery_airframe_lod00.gltf") where there isn't.
    /// </summary>
    private static void PointAtArchivedModels(OfficialLiveryInfo livery, AircraftInfo aircraft, string liveryRelative, string dest, ICollection<string>? notes)
    {
        var prefix = FsArchive.NormalizePath(liveryRelative) + "/";
        var folders = ModelStatsPaths(aircraft.PackageFolder)
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal))
            .Select(p => p[prefix.Length..].Split('/'))
            .Where(parts => parts.Length == 2 &&
                            parts[0].StartsWith("model.", StringComparison.Ordinal) &&
                            parts[1].EndsWith(".gltf", StringComparison.Ordinal) &&
                            !LooseFileExists(Path.Combine(livery.FolderPath, parts[0]), parts[1]))
            .GroupBy(parts => parts[0], parts => parts[1])
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

        var pointed = new List<string>();
        foreach (var folder in folders)
        {
            var target = Path.Combine(dest, folder.Key);
            if (LooseFileExists(target, "livery.xml"))
            {
                continue;
            }

            var copied = Directory.Exists(target)
                ? Directory.EnumerateFiles(target, "*.gltf", CaseInsensitive).Select(f => Path.GetFileName(f)!).ToList()
                : new List<string>();
            var models = copied.Select(f => (Lod: LodOf(f), File: f))
                .Concat(folder.Select(f => (Lod: LodOf(f), File: $@"{OriginalLiveryFromCopy(livery, aircraft)}\{folder.Key}\{f}")))
                .ToList();
            if (models.Any(m => m.Lod is not null))
            {
                // Matching by name only ever used the "_LOD<n>" files (the CJ4 keeps a helper.gltf beside them).
                models = models.Where(m => m.Lod is not null).ToList();
            }

            var byLod = models.GroupBy(m => m.Lod ?? 0).ToDictionary(g => g.Key, g => g.Select(m => m.File).ToList());
            if ((models.Count > 1 && models.Any(m => m.Lod is null)) || byLod.Values.Any(files => files.Count > 1))
            {
                notes?.Add($"'{folder.Key}' of '{livery.FolderName}' has models in the aircraft's encrypted package that couldn't be put in LOD order, so none were added: in-game that part may show unpainted.");
                continue;
            }

            // One entry per LOD from 0 up; a missing LOD repeats the nearest one below it (or above, for 0).
            var perLod = new List<string>();
            for (var lod = 0; lod <= byLod.Keys.Max(); lod++)
            {
                perLod.Add(byLod.TryGetValue(lod, out var files) ? files[0] : perLod.LastOrDefault() ?? byLod[byLod.Keys.Min()][0]);
            }

            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "livery.xml"), BuildLiveryXml(perLod));
            pointed.Add(folder.Key);
        }

        if (pointed.Count > 0)
        {
            notes?.Add($"'{livery.FolderName}' paints with 3D models that are only in the aircraft's encrypted package ({string.Join(", ", pointed)}); the copy points at those instead of copying them.");
        }
    }

    /// <summary>
    /// The official livery's folder as seen from a model folder of its copy, which is installed in
    /// the aircraft's vendor folder: "..\..\panam" when that's where the official one is too, and
    /// "..\..\..\hues_ge\oh-lga" when it's in another (the TFDi MD-11's painters' folders).
    /// </summary>
    internal static string OriginalLiveryFromCopy(OfficialLiveryInfo livery, AircraftInfo aircraft)
    {
        var officialVendor = Path.GetFileName(livery.VendorPath);
        return string.Equals(officialVendor, aircraft.VendorName, StringComparison.OrdinalIgnoreCase)
            ? $@"..\..\{livery.FolderName}"
            : $@"..\..\..\{officialVendor}\{livery.FolderName}";
    }

    private static int? LodOf(string fileName) =>
        LodFileName().Match(fileName) is { Success: true } m ? int.Parse(m.Groups["lod"].Value) : null;

    /// <summary>True if <paramref name="folder"/> holds <paramref name="fileName"/>, or its ".fsc",
    /// whatever the case.</summary>
    private static bool LooseFileExists(string folder, string fileName) =>
        Directory.Exists(folder) &&
        Directory.EnumerateFiles(folder, fileName + "*", CaseInsensitive)
            .Select(Path.GetFileName)
            .Any(f => string.Equals(f, fileName, StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(f, fileName + ".fsc", StringComparison.OrdinalIgnoreCase));

    /// <summary>The package-relative paths (lower case, '/') of every model the package's
    /// _model_stats.json(.fsc) lists, compiled into an archive or not; empty if there's none.</summary>
    private static IEnumerable<string> ModelStatsPaths(string packageFolder)
    {
        var file = Directory.Exists(packageFolder)
            ? Directory.EnumerateFiles(packageFolder, "_model_stats.json*", CaseInsensitive)
                .FirstOrDefault(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".json.fsc", StringComparison.OrdinalIgnoreCase))
            : null;
        if (file is null)
        {
            return Array.Empty<string>();
        }

        try
        {
            using var stream = File.OpenRead(file);
            using var json = file.EndsWith(".fsc", StringComparison.OrdinalIgnoreCase)
                ? System.Text.Json.JsonDocument.Parse(new ZLibStream(stream, CompressionMode.Decompress))
                : System.Text.Json.JsonDocument.Parse(stream);
            return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                ? json.RootElement.EnumerateObject()
                    .Where(p => p.Value.ValueKind == System.Text.Json.JsonValueKind.Object)
                    .Select(p => FsArchive.NormalizePath(p.Name))
                    .ToList()
                : Array.Empty<string>();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            return Array.Empty<string>(); // unreadable stats: nothing to point at, same as before
        }
    }

    /// <summary>
    /// Writes the official livery's other compiled files where the copy has none, such as the 707's
    /// panel\panel.cfg, which paints the registration. livery.cfg (rewritten) and texture.cfg
    /// (<see cref="WriteMissingTextureCfgs"/>) are handled on their own.
    /// </summary>
    private static void WriteMissingCompiledFiles(string dest, string liveryRelative, CompiledFiles compiled)
    {
        var prefix = FsArchive.NormalizePath(liveryRelative) + "/";
        foreach (var path in compiled.Paths.Where(p => p.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            var parts = path[prefix.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 ||
                (parts.Length == 1 && parts[0] == "livery.cfg") ||
                parts[^1] == "texture.cfg")
            {
                continue;
            }

            var target = Path.Combine(new[] { dest }.Concat(parts).ToArray());
            var folder = Path.GetDirectoryName(target)!;
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, parts[^1], CaseInsensitive).Any())
            {
                continue;
            }

            var bytes = compiled.Read(path);
            if (bytes is not null)
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(target, bytes);
            }
        }
    }

    private static IEnumerable<string> ModelFolders(string liveryFolder) =>
        Directory.EnumerateDirectories(liveryFolder, "model.*", CaseInsensitive);

    /// <summary>The paint files of a livery (its texture folders, without .json sidecars or texture.cfg),
    /// keyed by their path inside the livery folder.</summary>
    private static Dictionary<string, string> TextureFiles(string liveryFolder) =>
        Directory.EnumerateDirectories(liveryFolder, "texture*", CaseInsensitive)
            .Where(d => IsTextureFolderName(Path.GetFileName(d)!))
            .SelectMany(d => Directory.EnumerateFiles(d, "*", CaseInsensitiveRecursive))
            .Where(f => !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(Path.GetFileName(f), "texture.cfg", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => Path.GetRelativePath(liveryFolder, f), f => f, StringComparer.OrdinalIgnoreCase);

    private static bool SameContent(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length)
        {
            return false;
        }

        using var first = File.OpenRead(a);
        using var second = File.OpenRead(b);
        var bufferA = new byte[81920];
        var bufferB = new byte[81920];
        int read;
        while ((read = first.Read(bufferA, 0, bufferA.Length)) > 0)
        {
            second.ReadExactly(bufferB, 0, read);
            if (!bufferA.AsSpan(0, read).SequenceEqual(bufferB.AsSpan(0, read)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    /// <summary>Copies a folder, decompressing every zlib ".fsc" file (".fsc" dropped from its name).</summary>
    private static void CopyDecompressingFsc(string sourceFolder, string destFolder, CancellationToken cancellationToken)
    {
        foreach (var file in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var target = Path.Combine(destFolder, Path.GetRelativePath(sourceFolder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            if (file.EndsWith(".fsc", StringComparison.OrdinalIgnoreCase) && TryDecompressZlib(file, target[..^".fsc".Length]))
            {
                continue;
            }

            File.Copy(file, target, overwrite: true);
        }
    }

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
