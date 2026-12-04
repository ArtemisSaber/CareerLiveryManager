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

    // ---- the compiled livery.cfg / texture.cfg, laid out like the Citation X's own liveries ----------

    private const string OfficialLiveryCfg =
        "[Version]\r\nmajor = 1\r\nminor = 0\r\n\r\n" +
        "[Panel_DynamicParameters]\r\nparam.0 = \"exterior_registration_number_color,black\"\r\n\r\n" +
        "[GENERAL]\r\nName = Livery 6\r\n\r\n" +
        "[Selection]\r\nrequired_tags = \"standard\"\r\n";

    private const string SiblingTextureCfg = "[fltsim]\r\nfallback.1=..\\..\\livery06\\texture.fuselage\r\nfallback.2=..\\..\\..\\..\\common\\texture\r\n";

    private static string Compiled(params string[] relative) =>
        string.Join('\\', new[] { "simobjects", "airplanes", SimObject }.Concat(relative));

    private static string CompiledLivery(string folder, params string[] relative) =>
        Compiled(new[] { "liveries", ApplyScenario.VendorName, folder }.Concat(relative).ToArray());

    private void WriteArchive(params (string Path, string Content)[] files) =>
        _s.Tree.WriteBytes(Path.Combine(_s.OfficialPackage, "minimal.fsarchive"), FsArchiveWriter.Build(files));

    /// <summary>livery06 holds only a stripe colour (the base paint lives in the aircraft's common
    /// textures) and has no texture.cfg, compiled or loose; livery06w is its winglets twin, nothing on
    /// disk but thumbnails, its paint borrowed from livery06 through a compiled texture.cfg.</summary>
    private void AddCitationStyleLiveries()
    {
        _s.Tree.Write(Official("livery06", "texture.fuselage", "livery_stripes_color_1_albd.png.ktx2"), "blue");
        _s.Tree.Write(Official("livery06", "thumbnail", "thumbnail.png"), "t");
        _s.Tree.Write(Official("livery06w", "thumbnail", "thumbnail.png"), "t");
        WriteArchive(
            (CompiledLivery("livery06", "livery.cfg"), OfficialLiveryCfg),
            (CompiledLivery("livery06w", "livery.cfg"), OfficialLiveryCfg.Replace("standard", "winglets")),
            (CompiledLivery("livery06w", "texture.fuselage", "texture.cfg"), SiblingTextureCfg),
            (Compiled("attachments", "asobo", "function_exterior", "texture", "texture.cfg"), "[fltsim]\r\nfallback.1=..\\..\\..\\..\\attachment_chain\\texture\r\n"));
    }

    private string StageOfficial(string folder) =>
        LiveryIn(_provider.Stage(_provider.List(_s.Aircraft).Single(l => l.FolderName == folder), _s.Aircraft, Workspace), folder);

    [Fact]
    public void Stage_UsesTheOfficialLiveryCfgFromTheArchive_WithoutItsSelection()
    {
        AddCitationStyleLiveries();

        var cfg = Path.Combine(StageOfficial("livery06"), "livery.cfg");

        Assert.Equal("Livery 6", _cfg.ReadLiveryName(cfg));
        Assert.Null(_cfg.ReadRequiredTags(cfg));
        Assert.DoesNotContain("[Selection]", File.ReadAllText(cfg));
        Assert.Contains("param.0 = \"exterior_registration_number_color,black\"", File.ReadAllText(cfg));
    }

    [Fact]
    public void Stage_ATextureFolderWithNoTextureCfg_GetsTheFallbackTheOtherLiveriesUseForTheBasePaint()
    {
        AddCitationStyleLiveries();

        var textureCfg = Path.Combine(StageOfficial("livery06"), "texture.fuselage", "texture.cfg");

        // Only the way out to the SimObject's own textures is borrowed - not livery06w's pointer at livery06.
        Assert.Equal(new[] { @"..\..\..\..\common\texture" }, _cfg.ReadAllFallbacks(textureCfg));
        Assert.Equal("blue", File.ReadAllText(Path.Combine(StageOfficial("livery06"), "texture.fuselage", "livery_stripes_color_1_albd.png.ktx2")));
    }

    [Fact]
    public void Stage_ATextureCfgTheArchiveHasForThatFolder_IsUsedAsIs()
    {
        AddOfficialLivery("01");
        const string official = "[fltsim]\r\nfallback.1=..\\..\\_shared\\texture\r\nfallback.2=..\\..\\..\\..\\common\\texture\r\n";
        WriteArchive((CompiledLivery("01", "texture", "texture.cfg"), official));

        Assert.Equal(official, File.ReadAllText(Path.Combine(StageOfficial("01"), "texture", "texture.cfg")));
    }

    [Fact]
    public void Stage_WithNoOtherLiveryToCopy_TheAttachmentsFallbackIsUsed()
    {
        AddOfficialLivery("01");
        WriteArchive((Compiled("attachments", "asobo", "function_exterior", "texture", "texture.cfg"), "[fltsim]\r\nfallback.1=..\\..\\..\\..\\attachment_chain\\texture\r\n"));

        Assert.Equal(new[] { @"..\..\..\..\attachment_chain\texture" }, _cfg.ReadAllFallbacks(Path.Combine(StageOfficial("01"), "texture", "texture.cfg")));
    }

    [Fact]
    public void Stage_WithoutAnArchive_FallsBackToTheSimObjectsCommonTextureFolder()
    {
        AddOfficialLivery("01");
        _s.Tree.Write(Path.Combine(_s.OfficialPackage, "simobjects", "airplanes", SimObject, "common", "texture", "base_albd.png.ktx2"), "base");

        Assert.Equal(new[] { @"..\..\..\..\common\texture" }, _cfg.ReadAllFallbacks(Path.Combine(StageOfficial("01"), "texture", "texture.cfg")));
    }

    [Fact]
    public void Stage_WithNothingToGoOn_WritesNoTextureCfg()
    {
        AddOfficialLivery("01");

        Assert.False(File.Exists(Path.Combine(StageOfficial("01"), "texture", "texture.cfg")));
    }

    [Fact]
    public void Apply_CitationStyleOfficialLivery_TheWinnerKeepsItsWayToTheBasePaint()
    {
        AddCitationStyleLiveries();
        var staged = _provider.Stage(_provider.List(_s.Aircraft).Single(), _s.Aircraft, Workspace);

        new PackageBuilder().Apply(new()
        {
            Aircraft = _s.Aircraft,
            Source = new LiverySourceInspector().Inspect(staged).Single(),
            PackageName = "career-livery-official-livery06",
        }, _s.Community);

        var winner = Path.Combine(_s.DestVendor("career-livery-official-livery06"), "!livery06");
        Assert.Equal(new[] { @"..\..\..\..\common\texture" }, _cfg.ReadAllFallbacks(Path.Combine(winner, "texture.fuselage", "texture.cfg")));
        Assert.Equal("!livery06", _cfg.ReadLiveryName(Path.Combine(winner, "livery.cfg")));
        Assert.Null(_cfg.ReadRequiredTags(Path.Combine(winner, "livery.cfg")));
        Assert.Contains("liveries/asobo/!livery06/texture.fuselage/texture.cfg",
            File.ReadAllText(Path.Combine(_s.PackageFolder("career-livery-official-livery06"), "layout.json")));
    }

    // ---- liveries that recolour another livery's 3D model (Citation X 04/06/07) ---------------------

    /// <summary>A livery with its own stripe model, and its colour files.</summary>
    private void AddModelLivery(string folder, string modelName, params (string File, string Content)[] colours)
    {
        _s.Tree.WriteFsc(Official(folder, "model.fuselage", modelName + ".gltf.fsc"), Gltf.Make(Gltf.Material("stripes_" + folder)));
        _s.Tree.WriteFsc(Official(folder, "model.fuselage", modelName + ".bin.fsc"), new byte[] { 5, 5, 5 });
        foreach (var (file, content) in colours)
        {
            _s.Tree.Write(Official(folder, "texture.fuselage", file), content);
        }
    }

    /// <summary>A livery that only recolours: colour files, a thumbnail, no model.</summary>
    private void AddRecolour(string folder, params (string File, string Content)[] colours)
    {
        foreach (var (file, content) in colours)
        {
            _s.Tree.Write(Official(folder, "texture.fuselage", file), content);
        }

        _s.Tree.Write(Official(folder, "thumbnail", "thumbnail.png"), "t");
    }

    [Fact]
    public void Stage_ALiveryWithNoModel_GetsTheModelOfTheLiverySharingItsColours()
    {
        AddModelLivery("livery01", "livery_1", ("stripes_1_albd.png.ktx2", "white"), ("stripes_2_albd.png.ktx2", "gold"));
        AddModelLivery("livery05", "livery_5", ("stripes_1_albd.png.ktx2", "beige"), ("stripes_2_albd.png.ktx2", "black"), ("stripes_3_albd.png.ktx2", "grey"));
        AddRecolour("livery06", ("stripes_1_albd.png.ktx2", "blue"), ("stripes_2_albd.png.ktx2", "black"));
        var notes = new List<string>();

        var dest = LiveryIn(_provider.Stage(_provider.List(_s.Aircraft).Single(l => l.FolderName == "livery06"), _s.Aircraft, Workspace, notes), "livery06");

        Assert.Equal(Gltf.Make(Gltf.Material("stripes_livery05")), File.ReadAllText(Path.Combine(dest, "model.fuselage", "livery_5.gltf")));
        Assert.Equal(new byte[] { 5, 5, 5 }, File.ReadAllBytes(Path.Combine(dest, "model.fuselage", "livery_5.bin")));
        Assert.Empty(Directory.EnumerateFiles(dest, "*.fsc", SearchOption.AllDirectories));
        // Only the model is borrowed: the colours stay livery06's, and livery05's own aren't brought in.
        Assert.Equal("blue", File.ReadAllText(Path.Combine(dest, "texture.fuselage", "stripes_1_albd.png.ktx2")));
        Assert.False(File.Exists(Path.Combine(dest, "texture.fuselage", "stripes_3_albd.png.ktx2")));
        Assert.Contains(notes, n => n.Contains("livery05") && n.Contains("livery06"));
    }

    [Fact]
    public void Stage_ALiveryWithNoModel_WhenTwoLiveriesMatchEqually_GetsNoModel_AndSaysSo()
    {
        AddModelLivery("livery01", "livery_1", ("stripes_1_albd.png.ktx2", "blue"));
        AddModelLivery("livery05", "livery_5", ("stripes_2_albd.png.ktx2", "black"));
        AddRecolour("livery06", ("stripes_1_albd.png.ktx2", "blue"), ("stripes_2_albd.png.ktx2", "black"));
        var notes = new List<string>();

        var dest = LiveryIn(_provider.Stage(_provider.List(_s.Aircraft).Single(l => l.FolderName == "livery06"), _s.Aircraft, Workspace, notes), "livery06");

        Assert.False(Directory.Exists(Path.Combine(dest, "model.fuselage")));
        Assert.Contains(notes, n => n.Contains("unclear"));
    }

    [Fact]
    public void Stage_ALiveryWithItsOwnModel_BorrowsNothing()
    {
        AddModelLivery("livery05", "livery_5", ("stripes_2_albd.png.ktx2", "black"));
        AddModelLivery("livery01", "livery_1", ("stripes_2_albd.png.ktx2", "black"));
        var notes = new List<string>();

        var dest = LiveryIn(_provider.Stage(_provider.List(_s.Aircraft).Single(l => l.FolderName == "livery01"), _s.Aircraft, Workspace, notes), "livery01");

        Assert.Equal(new[] { "livery.xml", "livery_1.bin", "livery_1.gltf" }, Directory.EnumerateFiles(Path.Combine(dest, "model.fuselage")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(notes);
    }

    // ---- livery.xml: the game ignores a model folder whose glTF isn't "_LOD<n>" named without one ----

    /// <summary>One of the aircraft's own models, as its loose LOD files under attachments.</summary>
    private void AddAircraftModelLods(string attachment, string name, int lods)
    {
        for (var lod = 0; lod < lods; lod++)
        {
            _s.Tree.WriteFsc(
                Path.Combine(_s.OfficialPackage, "simobjects", "airplanes", SimObject, "attachments", "asobo", attachment, "model", $"{name}_lod{lod:00}.gltf.fsc"),
                Gltf.Make(Gltf.Material("base")));
        }
    }

    private static string[] LodModelFiles(string liveryXml) =>
        System.Xml.Linq.XDocument.Parse(liveryXml).Descendants("LOD").Select(l => l.Attribute("ModelFile")!.Value).ToArray();

    [Fact]
    public void Stage_AModelNotNamedByLod_GetsALiveryXml_UsingItForEveryLodOfTheAircraft()
    {
        AddAircraftModelLods("part_exterior_airframe", "exterior", 6);
        AddAircraftModelLods("part_interior_cockpit", "interior", 4);
        AddModelLivery("livery05", "livery_5", ("stripes_2_albd.png.ktx2", "black"));
        AddRecolour("livery06", ("stripes_2_albd.png.ktx2", "black"));

        var dest = LiveryIn(_provider.Stage(_provider.List(_s.Aircraft).Single(l => l.FolderName == "livery06"), _s.Aircraft, Workspace), "livery06");

        var xml = File.ReadAllText(Path.Combine(dest, "model.fuselage", "livery.xml"));
        Assert.Equal(Enumerable.Repeat("livery_5.gltf", 6), LodModelFiles(xml));
        Assert.Equal("ModelInfo", System.Xml.Linq.XDocument.Parse(xml).Root!.Name.LocalName);
    }

    [Fact]
    public void Stage_WithNoAircraftModelsToCount_TheLiveryXmlHasOneLod()
    {
        AddModelLivery("livery05", "livery_5", ("stripes_2_albd.png.ktx2", "black"));

        var dest = LiveryIn(_provider.Stage(_provider.List(_s.Aircraft).Single(l => l.FolderName == "livery05"), _s.Aircraft, Workspace), "livery05");

        Assert.Equal(new[] { "livery_5.gltf" }, LodModelFiles(File.ReadAllText(Path.Combine(dest, "model.fuselage", "livery.xml"))));
    }

    [Fact]
    public void Stage_ModelsNamedByLod_GetNoLiveryXml()
    {
        AddOfficialLivery("01");

        var dest = LiveryIn(_provider.Stage(_provider.List(_s.Aircraft).Single(), _s.Aircraft, Workspace), "01");

        Assert.False(File.Exists(Path.Combine(dest, "model.airframe", "livery.xml")));
    }

    [Fact]
    public void Stage_AFolderWithSeveralUnnamedModels_GetsNoLiveryXml_AndSaysSo()
    {
        AddModelLivery("livery05", "livery_5", ("stripes_2_albd.png.ktx2", "black"));
        _s.Tree.WriteFsc(Official("livery05", "model.fuselage", "extra.gltf.fsc"), Gltf.Make(Gltf.Material("extra")));
        var notes = new List<string>();

        var dest = LiveryIn(_provider.Stage(_provider.List(_s.Aircraft).Single(l => l.FolderName == "livery05"), _s.Aircraft, Workspace, notes), "livery05");

        Assert.False(File.Exists(Path.Combine(dest, "model.fuselage", "livery.xml")));
        Assert.Contains(notes, n => n.Contains("model.fuselage") && n.Contains("2 models"));
    }

    [Fact]
    public void BuildLiveryXml_EscapesTheFileName_AndEndsAtMinSizeZero()
    {
        var doc = System.Xml.Linq.XDocument.Parse(OfficialLiveryProvider.BuildLiveryXml("a&b\"c.gltf", 3));

        var lods = doc.Descendants("LOD").ToList();
        Assert.All(lods, l => Assert.Equal("a&b\"c.gltf", l.Attribute("ModelFile")!.Value));
        Assert.Equal(new[] { "100", "50", "0" }, lods.Select(l => l.Attribute("minSize")!.Value));
    }

    [Fact]
    public void Apply_ARecolourLivery_TheWinnerCarriesTheBorrowedModel()
    {
        AddModelLivery("livery05", "livery_5", ("stripes_2_albd.png.ktx2", "black"));
        AddRecolour("livery06", ("stripes_1_albd.png.ktx2", "blue"), ("stripes_2_albd.png.ktx2", "black"));
        var staged = _provider.Stage(_provider.List(_s.Aircraft).Single(l => l.FolderName == "livery06"), _s.Aircraft, Workspace);

        new PackageBuilder().Apply(new()
        {
            Aircraft = _s.Aircraft,
            Source = new LiverySourceInspector().Inspect(staged).Single(),
            PackageName = "career-livery-official-livery06",
        }, _s.Community);

        var winner = Path.Combine(_s.DestVendor("career-livery-official-livery06"), "!livery06");
        Assert.True(File.Exists(Path.Combine(winner, "model.fuselage", "livery_5.gltf")));
        Assert.Equal(new[] { "livery_5.gltf" }, LodModelFiles(File.ReadAllText(Path.Combine(winner, "model.fuselage", "livery.xml"))));
        Assert.Equal("blue", File.ReadAllText(Path.Combine(winner, "texture.fuselage", "stripes_1_albd.png.ktx2")));
        Assert.Contains("liveries/asobo/!livery06/model.fuselage/livery_5.gltf",
            File.ReadAllText(Path.Combine(_s.PackageFolder("career-livery-official-livery06"), "layout.json")));
    }

    // ---- models only in the encrypted archive (each painted 707 livery's airline markings) -------

    /// <summary>The package's _model_stats.json.fsc, listing models by package-relative path the way
    /// MSFS 2024 writes it (lower case, '/'), whether they're loose files or compiled away.</summary>
    private void WriteModelStats(params string[] modelPaths) =>
        _s.Tree.WriteFsc(
            Path.Combine(_s.OfficialPackage, "_model_stats.json.fsc"),
            "{\"format_version\":1," + string.Join(",", modelPaths.Select(m => $"\"{m}\":{{\"static_vertex_count\":1,\"node_count\":1}}")) + "}");

    private static string StatsPath(string folder, string relative) =>
        $"simobjects/airplanes/{SimObject}/liveries/{ApplyScenario.VendorName}/{folder}/{relative}";

    /// <summary>A 707-style livery: full paint textures and a thumbnail loose, its markings models
    /// listed in the model stats but not on disk.</summary>
    private void AddArchivedModelLivery(string folder)
    {
        _s.Tree.Write(Official(folder, "texture", "b707_fuselage_1_albd.png.ktx2"), "paint-" + folder);
        _s.Tree.Write(Official(folder, "texture", "livery_albd.tif.ktx2"), "markings-" + folder);
        _s.Tree.Write(Official(folder, "thumbnail", "thumbnail.png"), "t");
    }

    [Fact]
    public void Stage_ModelsOnlyInTheArchive_GetALiveryXmlPointingAtTheOfficialOnes()
    {
        AddArchivedModelLivery("pan am");
        AddArchivedModelLivery("twa");
        WriteModelStats(
            StatsPath("pan am", "model.airframe/livery_airframe_lod00.gltf"),
            StatsPath("pan am", "model.tail/tail_lod01.gltf"),
            StatsPath("pan am", "model.tail/tail_lod00.gltf"),
            StatsPath("twa", "model.wing_left/wing_left_lod00.gltf"),
            $"simobjects/airplanes/{SimObject}/attachments/asobo/part_exterior_airframe/model/airframe_lod00.gltf");
        var notes = new List<string>();

        var dest = LiveryIn(_provider.Stage(_provider.List(_s.Aircraft).Single(l => l.FolderName == "pan am"), _s.Aircraft, Workspace, notes), "pan am");

        Assert.Equal(new[] { @"..\..\pan am\model.airframe\livery_airframe_lod00.gltf" }, LodModelFiles(File.ReadAllText(Path.Combine(dest, "model.airframe", "livery.xml"))));
        Assert.Equal(new[] { @"..\..\pan am\model.tail\tail_lod00.gltf", @"..\..\pan am\model.tail\tail_lod01.gltf" }, LodModelFiles(File.ReadAllText(Path.Combine(dest, "model.tail", "livery.xml"))));
        Assert.Equal(new[] { "model.airframe", "model.tail" }, Directory.EnumerateDirectories(dest, "model.*").Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "livery.xml" }, Directory.EnumerateFiles(Path.Combine(dest, "model.airframe")).Select(Path.GetFileName));
        Assert.Contains(notes, n => n.Contains("model.airframe, model.tail") && n.Contains("encrypted"));
        Assert.DoesNotContain(notes, n => n.Contains("unclear"));
    }

    [Fact]
    public void Stage_ModelsInTheStatsThatAreAlsoLoose_AreCopied_NotPointedAt()
    {
        AddModelLivery("livery05", "livery_5", ("stripes_2_albd.png.ktx2", "black"));
        WriteModelStats(StatsPath("livery05", "model.fuselage/livery_5.gltf"));
        var notes = new List<string>();

        var dest = LiveryIn(_provider.Stage(_provider.List(_s.Aircraft).Single(l => l.FolderName == "livery05"), _s.Aircraft, Workspace, notes), "livery05");

        Assert.Equal(new[] { "livery_5.gltf" }, LodModelFiles(File.ReadAllText(Path.Combine(dest, "model.fuselage", "livery.xml"))));
        Assert.DoesNotContain(notes, n => n.Contains("encrypted"));
    }

    [Fact]
    public void Stage_AModelFolderMissingOnlyItsLod0_ListsEveryLod_PointingAtTheArchivedOne()
    {
        // The CJ4: model.fuselage holds cj4_livery_lod01 to lod07 loose; lod00 is only in the archive.
        _s.Tree.Write(Official("default_v2", "texture.fuselage", "cj4_albd.png.ktx2"), "paint");
        _s.Tree.WriteFsc(Official("default_v2", "model.fuselage", "cj4_livery_lod01.gltf.fsc"), Gltf.Make(Gltf.Material("one")));
        _s.Tree.WriteFsc(Official("default_v2", "model.fuselage", "cj4_livery_lod02.gltf.fsc"), Gltf.Make(Gltf.Material("two")));
        _s.Tree.WriteFsc(Official("default_v2", "model.fuselage", "helper.gltf.fsc"), Gltf.Make(Gltf.Material("helper")));
        WriteModelStats(
            StatsPath("default_v2", "model.fuselage/helper.gltf"),
            StatsPath("default_v2", "model.fuselage/cj4_livery_lod00.gltf"),
            StatsPath("default_v2", "model.fuselage/cj4_livery_lod01.gltf"),
            StatsPath("default_v2", "model.fuselage/cj4_livery_lod02.gltf"));

        var dest = StageOfficial("default_v2");

        Assert.Equal(
            new[] { @"..\..\default_v2\model.fuselage\cj4_livery_lod00.gltf", "cj4_livery_lod01.gltf", "cj4_livery_lod02.gltf" },
            LodModelFiles(File.ReadAllText(Path.Combine(dest, "model.fuselage", "livery.xml"))));
        Assert.True(File.Exists(Path.Combine(dest, "model.fuselage", "cj4_livery_lod01.gltf")));
    }

    [Fact]
    public void Stage_UnreadableModelStats_ChangeNothing()
    {
        AddArchivedModelLivery("pan am");
        _s.Tree.WriteBytes(Path.Combine(_s.OfficialPackage, "_model_stats.json.fsc"), new byte[] { 1, 2, 3 });

        var dest = StageOfficial("pan am");

        Assert.Empty(Directory.EnumerateDirectories(dest, "model.*"));
    }

    [Fact]
    public void Stage_WritesTheLiverysOtherCompiledFiles_LikeItsRegistrationPanel()
    {
        AddArchivedModelLivery("pan am");
        WriteArchive(
            (CompiledLivery("pan am", "livery.cfg"), "[GENERAL]\r\nName=Pan Am\r\n"),
            (CompiledLivery("pan am", "panel", "panel.cfg"), "[VPainting01]\r\ntexture = Registration_Number\r\n"),
            (CompiledLivery("pan am", "texture", "texture.cfg"), "[fltsim]\r\nfallback.1=..\\..\\..\\..\\common\\texture\r\n"),
            (CompiledLivery("twa", "panel", "panel.cfg"), "twa"));

        var dest = StageOfficial("pan am");

        Assert.Equal("[VPainting01]\r\ntexture = Registration_Number\r\n", File.ReadAllText(Path.Combine(dest, "panel", "panel.cfg")));
        Assert.Equal("[fltsim]\r\nfallback.1=..\\..\\..\\..\\common\\texture\r\n", File.ReadAllText(Path.Combine(dest, "texture", "texture.cfg")));
        Assert.Contains("Name=Pan Am", File.ReadAllText(Path.Combine(dest, "livery.cfg")));
        Assert.Equal(new[] { "livery.cfg", "panel", "texture", "thumbnail" }, Directory.EnumerateFileSystemEntries(dest).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Apply_AnArchivedModelLivery_TheWinnerPointsAtTheOfficialFolder_AndNoCopyOfItIsAdded()
    {
        AddArchivedModelLivery("pan am");
        WriteModelStats(StatsPath("pan am", "model.airframe/livery_airframe_lod00.gltf"));
        var staged = _provider.Stage(_provider.List(_s.Aircraft).Single(), _s.Aircraft, Workspace);

        new PackageBuilder().Apply(new()
        {
            Aircraft = _s.Aircraft,
            Source = new LiverySourceInspector().Inspect(staged).Single(),
            PackageName = "career-livery-official-pan-am",
        }, _s.Community);

        var vendor = _s.DestVendor("career-livery-official-pan-am");
        Assert.Equal(new[] { "!pan am" }, Directory.EnumerateDirectories(vendor).Select(Path.GetFileName));
        Assert.Equal(new[] { @"..\..\pan am\model.airframe\livery_airframe_lod00.gltf" },
            LodModelFiles(File.ReadAllText(Path.Combine(vendor, "!pan am", "model.airframe", "livery.xml"))));
        Assert.Equal("markings-pan am", File.ReadAllText(Path.Combine(vendor, "!pan am", "texture", "livery_albd.tif.ktx2")));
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
