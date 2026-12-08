using CareerLiveryManager.Core.Models;

namespace CareerLiveryManager.Core.Services;

/// <summary>
/// Finds an aircraft's versions from its official liveries: each distinct [Selection]
/// required_tags set is one version ("PAX,GE", "F,GE"... on the TFDi MD-11; "a330_300_exterior,
/// a330_eng_ge"... on the A330). The official livery.cfg files are compiled into the package's
/// .fsarchive; they're read from the archives that aren't encrypted. Aircraft whose official
/// liveries all share one tag set (the A320neo's "a20n_eng_leap"), or have none, have no versions
/// to choose from.
/// </summary>
public sealed class AircraftVariantDetector
{
    /// <summary>Its standard and winglets versions are always installed together
    /// (PackageBuilder's Citation X family recipe), so it isn't offered a livery per version.</summary>
    private const string CitationXSimObjectName = "c750";

    private const string AllVersionsName = "All versions";

    public IReadOnlyList<AircraftVariantInfo> Detect(string packageFolder, IEnumerable<string> officialLiveryVendorPaths, string simObjectName)
    {
        if (string.Equals(simObjectName, CitationXSimObjectName, StringComparison.OrdinalIgnoreCase))
        {
            return Array.Empty<AircraftVariantInfo>();
        }

        var liveryFolders = officialLiveryVendorPaths
            .Where(Directory.Exists)
            .SelectMany(Directory.EnumerateDirectories)
            .Where(d => !Path.GetFileName(d).StartsWith('_') && !Path.GetFileName(d).StartsWith('!'))
            .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (liveryFolders.Count == 0)
        {
            return Array.Empty<AircraftVariantInfo>();
        }

        var compiled = CompiledFiles.Load(packageFolder);
        var groups = new Dictionary<string, (string Tags, List<string> Folders)>(StringComparer.Ordinal);
        foreach (var folder in liveryFolders)
        {
            var tags = LiveryCfgEditor.ParseRequiredTags(compiled.ReadLiveryCfg(packageFolder, folder));
            var key = AircraftVariantInfo.KeyOf(tags);
            if (key.Length == 0)
            {
                continue; // fits every version: says nothing about which versions exist
            }

            if (!groups.TryGetValue(key, out var group))
            {
                groups[key] = group = (tags!, new List<string>());
            }

            group.Folders.Add(folder);
        }

        if (groups.Count < 2)
        {
            return Array.Empty<AircraftVariantInfo>();
        }

        var names = DisplayNames(groups.Values.Select(g => g.Tags).ToList());
        var variants = groups
            .Select(g => new AircraftVariantInfo
            {
                Key = g.Key,
                DisplayName = names[g.Value.Tags],
                RequiredTags = g.Value.Tags,
                OfficialLiveryCount = g.Value.Folders.Count,
                DefaultThumbnailPath = g.Value.Folders.Select(FindThumbnail).FirstOrDefault(t => t is not null),
            })
            .OrderBy(v => v.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        variants.Insert(0, new AircraftVariantInfo
        {
            Key = AircraftVariantInfo.AllVersionsKey,
            DisplayName = AllVersionsName,
            DefaultThumbnailPath = variants.Select(v => v.DefaultThumbnailPath).FirstOrDefault(t => t is not null),
        });

        return variants;
    }

    /// <summary>
    /// A readable name per tag set, keeping the official order: "PAX,GE" becomes "PAX · GE". A prefix
    /// every tag shares up to an underscore is dropped, as are "_exterior" endings, so the A330's
    /// "a330_300_exterior, a330_eng_ge" becomes "300 · ENG GE".
    /// </summary>
    internal static Dictionary<string, string> DisplayNames(IReadOnlyList<string> tagSets)
    {
        var split = tagSets.ToDictionary(
            t => t,
            t => t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                  .Select(x => x.Trim('"'))
                  .Where(x => x.Length > 0)
                  .Distinct(StringComparer.OrdinalIgnoreCase)
                  .ToList(),
            StringComparer.Ordinal);

        var all = split.Values.SelectMany(x => x).ToList();
        var prefix = CommonPrefix(all);
        var cut = prefix.LastIndexOf('_') + 1;

        string Pretty(string tag)
        {
            var t = cut > 0 && tag.Length > cut ? tag[cut..] : tag;
            if (t.EndsWith("_exterior", StringComparison.OrdinalIgnoreCase) && t.Length > "_exterior".Length)
            {
                t = t[..^"_exterior".Length];
            }

            return t.Replace('_', ' ').ToUpperInvariant();
        }

        return split.ToDictionary(kv => kv.Key, kv => string.Join(" · ", kv.Value.Select(Pretty)), StringComparer.Ordinal);
    }

    private static string CommonPrefix(IReadOnlyList<string> values)
    {
        if (values.Count < 2)
        {
            return string.Empty;
        }

        var prefix = values[0];
        foreach (var v in values.Skip(1))
        {
            var n = 0;
            while (n < prefix.Length && n < v.Length && char.ToLowerInvariant(prefix[n]) == char.ToLowerInvariant(v[n]))
            {
                n++;
            }

            prefix = prefix[..n];
        }

        return prefix;
    }

    private static string? FindThumbnail(string liveryFolder) =>
        Directory.EnumerateFiles(liveryFolder, "thumbnail*.*", new EnumerationOptions
            {
                MatchCasing = MatchCasing.CaseInsensitive,
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
            })
            .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Length) // "thumbnail.png" over "thumbnail_small.png"
            .FirstOrDefault();
}
