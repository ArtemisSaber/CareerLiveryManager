using System.Text;
using CareerLiveryManager.Core.Services;
using CareerLiveryManager.Core.Tests.Support;

namespace CareerLiveryManager.Core.Tests;

/// <summary>
/// Using one of the aircraft's own official liveries as the source: listing them, turning one into a
/// downloaded-livery-shaped folder (decompressed model parts, a written livery.cfg), and applying it
/// through the unchanged PackageBuilder recipes.
/// </summary>
public sealed class OfficialLiveryProviderTests : IDisposable
{
    private const string SimObject = "asobo_longitude";
    private readonly ApplyScenario _s = new(SimObject);
    private readonly OfficialLiveryProvider _provider = new();
    private readonly LiveryCfgEditor _cfg = new();

    public void Dispose() => _s.Dispose();

    private string Workspace => _s.Tree.At("Workspace");

    private string Official(string folder, params string[] relative) =>
        Path.Combine(new[] { _s.VendorPath, folder }.Concat(relative).ToArray());

    /// <summary>An official livery the way MSFS 2024 installs it: textures, a thumbnail and
    /// zlib-compressed model parts, and no livery.cfg or texture.cfg (those are compiled away).</summary>
    private void AddOfficialLivery(string folder)
    {
        _s.Tree.Write(Official(folder, "texture", "body_albd.png.ktx2"), "paint-" + folder);
        _s.Tree.Write(Official(folder, "texture", "body_albd.png.ktx2.json"), "{}");
        _s.Tree.Write(Official(folder, "thumbnail", "thumbnail.png"), "thumb-" + folder);
        _s.Tree.WriteFsc(Official(folder, "model.airframe", "airframe_lod01.gltf.fsc"), Gltf.Make(Gltf.Material("paint_" + folder)));
        _s.Tree.WriteFsc(Official(folder, "model.airframe", "airframe_lod01.bin.fsc"), new byte[] { 1, 2, 3, 4 });
    }

    private string LiveryIn(string stagedRoot, string folder) =>
        Path.Combine(stagedRoot, "SimObjects", "Airplanes", SimObject, "liveries", ApplyScenario.VendorName, folder);

    [Fact]
    public void List_ReturnsFoldersWithPaint_SkipsSharedAndEmptyFolders()
    {
        AddOfficialLivery("global");
        AddOfficialLivery("01");
        _s.Tree.Write(Official("_common", "texture", "shared.ktx2"), "shared");
        _s.Tree.Write(Official("no_paint", "thumbnail", "thumbnail.png"), "t");
        _s.Tree.WriteFsc(Official("parts_only", "model.tail", "tail_lod01.gltf.fsc"), Gltf.Make());

        var liveries = _provider.List(_s.Aircraft);

        Assert.Equal(new[] { "01", "global", "parts_only" }, liveries.Select(l => l.FolderName).ToArray());
        Assert.Equal(Official("01", "thumbnail", "thumbnail.png"), liveries[0].ThumbnailPath);
        Assert.Null(liveries[2].ThumbnailPath);
    }

    [Fact]
    public void List_MissingVendorFolder_IsEmpty()
    {
        Directory.Delete(_s.VendorPath, recursive: true);

        Assert.Empty(_provider.List(_s.Aircraft));
    }

    [Fact]
    public void Stage_DecompressesModelParts_CopiesTextures_AndWritesALiveryCfg()
    {
        AddOfficialLivery("01");
        var livery = _provider.List(_s.Aircraft).Single();

        var staged = _provider.Stage(livery, _s.Aircraft, Workspace);

        var dest = LiveryIn(staged, "01");
        Assert.Equal(Gltf.Make(Gltf.Material("paint_01")), File.ReadAllText(Path.Combine(dest, "model.airframe", "airframe_lod01.gltf")));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Path.Combine(dest, "model.airframe", "airframe_lod01.bin")));
        Assert.Empty(Directory.EnumerateFiles(dest, "*.fsc", SearchOption.AllDirectories));
        Assert.Equal("paint-01", File.ReadAllText(Path.Combine(dest, "texture", "body_albd.png.ktx2")));
        Assert.True(File.Exists(Path.Combine(dest, "texture", "body_albd.png.ktx2.json")));
        Assert.True(File.Exists(Path.Combine(dest, "thumbnail", "thumbnail.png")));
        Assert.Equal("01", _cfg.ReadLiveryName(Path.Combine(dest, "livery.cfg")));
        Assert.StartsWith(Path.GetFullPath(Workspace), staged);
    }

    [Fact]
    public void Stage_NeverModifiesOfficialContent()
    {
        AddOfficialLivery("01");
        var before = TestTree.Snapshot(_s.OfficialRoot);

        _provider.Stage(_provider.List(_s.Aircraft).Single(), _s.Aircraft, Workspace);

        Assert.Equal(before, TestTree.Snapshot(_s.OfficialRoot));
    }

    [Fact]
    public void Stage_AnFscThatIsNotZlib_IsCopiedUnchanged()
    {
        AddOfficialLivery("01");
        var raw = Encoding.ASCII.GetBytes("RASA-not-zlib");
        _s.Tree.WriteBytes(Official("01", "model.airframe", "odd.xml.fsc"), raw);

        var staged = _provider.Stage(_provider.List(_s.Aircraft).Single(), _s.Aircraft, Workspace);

        Assert.Equal(raw, File.ReadAllBytes(Path.Combine(LiveryIn(staged, "01"), "model.airframe", "odd.xml.fsc")));
    }

    [Fact]
    public void Stage_KeepsALiveryCfgTheFolderAlreadyHas()
    {
        AddOfficialLivery("01");
        _s.Tree.Write(Official("01", "livery.cfg"), "[GENERAL]\r\nName=\"Real official name\"\r\n");

        var staged = _provider.Stage(_provider.List(_s.Aircraft).Single(), _s.Aircraft, Workspace);

        Assert.Equal("Real official name", _cfg.ReadLiveryName(Path.Combine(LiveryIn(staged, "01"), "livery.cfg")));
    }

    [Fact]
    public void Staged_IsFoundByTheInspector_AsALiveryForThisAircraft()
    {
        AddOfficialLivery("01");

        var staged = _provider.Stage(_provider.List(_s.Aircraft).Single(), _s.Aircraft, Workspace);
        var source = new LiverySourceInspector().Inspect(staged).Single();

        Assert.Equal("01", source.BaseFolderName);
        Assert.Equal(SimObject, source.DetectedSimObjectName);
        Assert.False(source.HasDr);
        Assert.Null(LiverySourceInspector.DescribeAircraftMismatch(source.DetectedSimObjectName, SimObject));
    }

    [Fact]
    public void Apply_SingleLiveryRecipe_InstallsTheOfficialPaintAsTheBangPrefixedWinner()
    {
        AddOfficialLivery("01");
        AddOfficialLivery("global");
        var livery = _provider.List(_s.Aircraft).Single(l => l.FolderName == "global");
        var staged = _provider.Stage(livery, _s.Aircraft, Workspace);
        var source = new LiverySourceInspector().Inspect(staged).Single();

        new PackageBuilder().Apply(new()
        {
            Aircraft = _s.Aircraft,
            Source = source,
            PackageName = "career-livery-official-global",
        }, _s.Community);

        var vendor = _s.DestVendor("career-livery-official-global");
        Assert.Equal(new[] { "!global" }, Directory.EnumerateDirectories(vendor).Select(Path.GetFileName).ToArray());
        Assert.Equal("!global", _cfg.ReadLiveryName(Path.Combine(vendor, "!global", "livery.cfg")));
        Assert.True(File.Exists(Path.Combine(vendor, "!global", "model.airframe", "airframe_lod01.gltf")));
        Assert.Equal("paint-global", File.ReadAllText(Path.Combine(vendor, "!global", "texture", "body_albd.png.ktx2")));

        var layout = File.ReadAllText(Path.Combine(_s.PackageFolder("career-livery-official-global"), "layout.json"));
        Assert.Contains("liveries/asobo/!global/model.airframe/airframe_lod01.gltf", layout);
        Assert.DoesNotContain(".fsc", layout);
    }

    [Fact]
    public void Apply_ActivitySlot_InstallsTheOfficialPaintInTheSlot_WithCareerTags()
    {
        using var s = new ApplyScenario("asobo_c172sp");
        s.Tree.Write(Path.Combine(s.VendorPath, "cargo_freelance_01", "thumbnail", "thumbnail.png"), "t");
        s.Tree.Write(Path.Combine(s.VendorPath, "official_static_02", "texture", "body_albd.png.ktx2"), "paint-static-02");
        var livery = _provider.List(s.Aircraft).Single(l => l.FolderName == "official_static_02");
        var staged = _provider.Stage(livery, s.Aircraft, s.Tree.At("Workspace"));

        new PackageBuilder().Apply(new()
        {
            Aircraft = s.Aircraft,
            Source = new LiverySourceInspector().Inspect(staged).Single(),
            PackageName = "career-livery-official-cargo",
            Activity = s.Activity("cargo"),
        }, s.Community);

        var slot = Path.Combine(s.DestVendor("career-livery-official-cargo"), "cargo_freelance_01");
        Assert.Equal("paint-static-02", File.ReadAllText(Path.Combine(slot, "texture", "body_albd.png.ktx2")));
        var cfg = File.ReadAllText(Path.Combine(slot, "livery.cfg"));
        Assert.Contains("[Tags]", cfg);
        Assert.Contains("tag.0 = \"Freelance\"", cfg);
    }
}
