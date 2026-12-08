namespace CareerLiveryManager.Core.Models;

/// <summary>
/// One of an aircraft's own official liveries, as installed in the Official folder
/// (<c>...\simobjects\airplanes\&lt;aircraft&gt;\liveries\&lt;vendor&gt;\&lt;folder&gt;</c>).
/// </summary>
public sealed class OfficialLiveryInfo
{
    public required string FolderPath { get; init; }
    public required string FolderName { get; init; }
    public string? ThumbnailPath { get; init; }

    /// <summary>The "liveries\&lt;vendor&gt;" folder the livery is in. Not always the aircraft's
    /// <see cref="AircraftInfo.VendorPath"/>: the TFDi MD-11's are in painters' folders.</summary>
    public string VendorPath => Path.GetDirectoryName(FolderPath)!;

    /// <summary>The required_tags of its livery.cfg [Selection], e.g. "PAX,GE"; null when it has none
    /// or the file can't be read.</summary>
    public string? RequiredTags { get; init; }

    /// <summary>The name shown under its thumbnail: the folder name, prefixed with its vendor folder
    /// when the aircraft's official liveries are spread over several ("hues_ge/oh-lga").</summary>
    public string DisplayName { get; init; } = string.Empty;
}
