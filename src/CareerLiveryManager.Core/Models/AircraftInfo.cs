namespace CareerLiveryManager.Core.Models;

/// <summary>
/// Represents an aircraft detected in the Official content folder.
/// </summary>
public sealed class AircraftInfo
{
    public required string Title { get; init; }
    public required string PackageFolder { get; init; }
    public required string ManifestPath { get; init; }
    public required string SimObjectName { get; init; }
    /// <summary>
    /// The "liveries\&lt;vendor&gt;" folder Career draws its livery from, where a Career livery is
    /// installed. Usually the folder the official liveries are in. When none of them is in the
    /// vendor folder the aircraft's versions (presets) are under, as on the TFDi MD-11 (presets in
    /// "tfdi-design", liveries in painters' folders such as "hues_ge"), it's that vendor's folder,
    /// which then doesn't exist in Official; <see cref="OfficialLiveryVendorPaths"/> lists where the
    /// official liveries are instead.
    /// </summary>
    public required string VendorPath { get; init; }
    public required string VendorName { get; init; }

    /// <summary>The "liveries\&lt;folder&gt;" folders holding the aircraft's official liveries. Empty
    /// means <see cref="VendorPath"/> alone.</summary>
    public IReadOnlyList<string> OfficialLiveryVendorPaths { get; init; } = Array.Empty<string>();

    /// <summary><see cref="OfficialLiveryVendorPaths"/>, or <see cref="VendorPath"/> when that's empty.</summary>
    public IReadOnlyList<string> OfficialLiveryFolders =>
        OfficialLiveryVendorPaths.Count > 0 ? OfficialLiveryVendorPaths : new[] { VendorPath };

    public bool IsSupported { get; init; }
    public string? ThumbnailPath { get; init; }

    /// <summary>
    /// Freelance Career activities detected for this aircraft (Cargo Transport, Flightseeing, etc.),
    /// plus the generic "official_static" slot when present. Empty for single-livery aircraft
    /// (Longitude, CJ4, A321...), which keep using the original apply-livery flow untouched.
    /// </summary>
    public IReadOnlyList<AircraftActivityInfo> Activities { get; init; } = Array.Empty<AircraftActivityInfo>();

    public bool HasActivities => Activities.Count > 0;

    /// <summary>How many Career jobs (Cargo, Flightseeing...) can get their own livery. The generic
    /// "Default" slot isn't a job, so it isn't counted.</summary>
    public int ActivityCount => Activities.Count(a => !a.IsGenericSlot);

    /// <summary>
    /// The aircraft's versions, for a livery per version: "All versions" first, then one per
    /// distinct required_tags set of its official liveries. Empty when it has fewer than two such
    /// sets, has <see cref="Activities"/>, or is the Citation X, whose versions are always installed
    /// together.
    /// </summary>
    public IReadOnlyList<AircraftVariantInfo> Variants { get; init; } = Array.Empty<AircraftVariantInfo>();

    public bool HasVariants => Variants.Count > 0;

    /// <summary>How many versions can get their own livery ("All versions" isn't one).</summary>
    public int VariantCount => Variants.Count(v => !v.IsAllVersions);

    /// <summary>"3 activities" / "1 activity", or empty when the aircraft has none.</summary>
    public string ActivityBadgeText => (ActivityCount, VariantCount) switch
    {
        (0, 0) => string.Empty,
        (0, var v) => $"{v} versions",
        (1, _) => "1 activity",
        (var n, _) => $"{n} activities",
    };

    /// <summary>Activities or versions: how many badge-worthy slots the aircraft has. Drives the badge.</summary>
    public int SlotBadgeCount => ActivityCount > 0 ? ActivityCount : VariantCount;

    /// <summary>Set by the ViewModel after construction when a Career Livery Manager
    /// package is already installed for this aircraft; overrides <see cref="ThumbnailPath"/> in the UI.</summary>
    public string? InstalledLiveryThumbnailPath { get; set; }

    public bool IsInstalled { get; set; }

    /// <summary>How many Career Livery Manager packages are installed for this aircraft
    /// (e.g. 3 if it has separate custom liveries for Cargo, Flightseeing, and VIP).</summary>
    public int InstalledCount { get; set; }

    public string? DisplayThumbnailPath => InstalledLiveryThumbnailPath ?? ThumbnailPath;
}
