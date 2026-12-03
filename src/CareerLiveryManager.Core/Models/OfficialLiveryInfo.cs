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
}
