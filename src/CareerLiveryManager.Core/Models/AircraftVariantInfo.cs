namespace CareerLiveryManager.Core.Models;

/// <summary>
/// One version of an aircraft that ships in several (the MD-11's passenger and freighter, GE and
/// PW engines; the A330's -200, -300 and P2F), told apart the way the game tells them apart: by
/// the "required_tags" its official liveries carry in livery.cfg [Selection]. A livery is offered
/// on a version only when every one of its required tags is one of that version's tags, so a
/// Career livery written with a version's tags shows on that version and nowhere else.
/// Plus one "All versions" entry (<see cref="IsAllVersions"/>), the plain recipe that ignores
/// versions, as aircraft without versions use.
/// </summary>
public sealed class AircraftVariantInfo
{
    public const string AllVersionsKey = "";

    /// <summary>The tags, lower case, sorted and joined with ",": "f,ge". Empty for "All versions".
    /// Saved in the package manifest to know which version a package is for.</summary>
    public required string Key { get; init; }

    /// <summary>For the UI: "PAX · GE", or "All versions".</summary>
    public required string DisplayName { get; init; }

    /// <summary>The value to write as required_tags, exactly as the official liveries spell it
    /// ("PAX,GE"). Empty for "All versions".</summary>
    public string RequiredTags { get; init; } = string.Empty;

    /// <summary>How many of the aircraft's official liveries are for this version.</summary>
    public int OfficialLiveryCount { get; init; }

    public bool IsAllVersions => Key.Length == 0;

    /// <summary>A line under the name: what the entry covers.</summary>
    public string Description => IsAllVersions
        ? "Every version without its own livery here"
        : OfficialLiveryCount == 1 ? "1 official livery" : $"{OfficialLiveryCount} official liveries";

    /// <summary>The thumbnail of one of this version's official liveries.</summary>
    public string? DefaultThumbnailPath { get; init; }

    /// <summary>Set by the ViewModel when a Career Livery Manager package already targets this version.</summary>
    public string? InstalledThumbnailPath { get; set; }

    public bool IsInstalled { get; set; }

    public string? DisplayThumbnailPath => InstalledThumbnailPath ?? DefaultThumbnailPath;

    /// <summary>The individual tags of <paramref name="requiredTags"/>, lower case, without blanks or repeats.</summary>
    public static IReadOnlyList<string> SplitTags(string? requiredTags) =>
        (requiredTags ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.Trim('"').ToLowerInvariant())
            .Where(t => t.Length > 0)
            .Distinct()
            .ToList();

    /// <summary>The <see cref="Key"/> for <paramref name="requiredTags"/>.</summary>
    public static string KeyOf(string? requiredTags) =>
        string.Join(",", SplitTags(requiredTags).Order(StringComparer.Ordinal));

    /// <summary>True when a livery requiring <paramref name="liveryRequiredTags"/> is offered on this
    /// version: every tag it requires is one of this version's. A livery with no required tags fits
    /// every version, and every livery fits "All versions".</summary>
    public bool Accepts(string? liveryRequiredTags)
    {
        if (IsAllVersions)
        {
            return true;
        }

        var mine = Key.Split(',').ToHashSet(StringComparer.Ordinal);
        return SplitTags(liveryRequiredTags).All(mine.Contains);
    }
}
