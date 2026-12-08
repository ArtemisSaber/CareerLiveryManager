using System.Text.Json;
using CareerLiveryManager.Core.Models;
using CareerLiveryManager.Core.Services;
using CareerLiveryManager.Core.Tests.Support;

namespace CareerLiveryManager.Core.Tests;

/// <summary>
/// Aircraft whose versions are under one vendor folder and whose official liveries are under others
/// (the TFDi MD-11: presets in "tfdi-design", liveries in painters' folders), and a livery per
/// aircraft version (required_tags sets read from the official liveries).
/// </summary>
public sealed class AircraftVersionTests : IDisposable
{
    private const string Md11 = "tfdi_design_md-11";
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private string Official => _tree.At("Official");

    private string SimObjectFolder(string package, string simObject) =>
        Path.Combine(Official, package, "simobjects", "airplanes", simObject);

    private void AddAircraftPackage(string package, string simObject, IEnumerable<string> presetVendors, IEnumerable<(string Vendor, string Livery, string? Tags)> liveries)
    {
        var root = Path.Combine(Official, package);
        _tree.Write(Path.Combine(root, "manifest.json"), "{\"content_type\":\"AIRCRAFT\",\"title\":\"" + package + "\"}");
        foreach (var vendor in presetVendors)
        {
            _tree.Write(Path.Combine(SimObjectFolder(package, simObject), "presets", vendor, "preset one", "thumbnail", "thumbnail.png"), "preset");
        }

        var compiled = new List<(string Path, string Content)>();
        foreach (var (vendor, livery, tags) in liveries)
        {
            var folder = Path.Combine(SimObjectFolder(package, simObject), "liveries", vendor, livery);
            _tree.Write(Path.Combine(folder, "texture.exterior", "fuse_albd.png.ktx2"), "paint-" + livery);
            _tree.Write(Path.Combine(folder, "thumbnail", "thumbnail.png"), "thumb-" + livery);
            var selection = tags is null ? string.Empty : $"[SELECTION]\r\nrequired_tags = \"{tags}\"\r\n\r\n";
            compiled.Add(($"simobjects/airplanes/{simObject}/liveries/{vendor}/{livery}/livery.cfg",
                $"{selection}[VERSION]\r\nmajor =1\r\nminor =0\r\n\r\n[GENERAL]\r\nname = \"{livery.ToUpperInvariant()}\"\r\n"));
        }

        _tree.WriteBytes(Path.Combine(root, "minimal.fsarchive"), FsArchiveWriter.Build(compiled));
    }

    private void AddMd11() => AddAircraftPackage(
        "tfdidesign-aircraft-md11",
        Md11,
        new[] { "tfdi-design" },
        new (string, string, string?)[]
        {
            ("hues_ge", "oh-lga", "PAX,GE"),
            ("hues_ge", "n619fe", "F,GE"),
            ("hues_pw", "n812de", "PAX,PW"),
            ("hues_pw", "n642fe", "F,PW"),
            ("hangar226_ge", "d-alcc", "F,GE"),
        });

    // ---- where the Career livery goes ----------------------------------------------------------

    [Fact]
    public void Scanner_Md11_InstallsInThePresetsVendorFolder_AndListsOneAircraft()
    {
        AddMd11();

        var aircraft = Assert.Single(new AircraftScanner().ListAircraft(Official));

        var liveries = Path.Combine(SimObjectFolder("tfdidesign-aircraft-md11", Md11), "liveries");
        Assert.Equal("tfdi-design", aircraft.VendorName);
        Assert.Equal(Path.Combine(liveries, "tfdi-design"), aircraft.VendorPath);
        Assert.Equal(
            new[] { "hangar226_ge", "hues_ge", "hues_pw" },
            aircraft.OfficialLiveryVendorPaths.Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());
        Assert.NotNull(aircraft.ThumbnailPath);
    }

    [Fact]
    public void Scanner_LiveriesInThePresetsVendorFolder_KeepsThatFolder()
    {
        AddAircraftPackage("microsoft-aircraft-a310-300", "a310-300", new[] { "inibuilds" },
            new (string, string, string?)[] { ("inibuilds", "pan am", "airframe"), ("inibuilds", "lufthansa", "airframe") });

        var aircraft = Assert.Single(new AircraftScanner().ListAircraft(Official));

        Assert.Equal("inibuilds", aircraft.VendorName);
        Assert.Equal(new[] { aircraft.VendorPath }, aircraft.OfficialLiveryFolders);
        Assert.Empty(aircraft.Variants); // one tag set: nothing to choose
    }

    [Fact]
    public void Scanner_NoPresetsFolder_ListsEveryLiveryVendorFolderAsBefore()
    {
        AddAircraftPackage("old-aircraft", "old", Array.Empty<string>(),
            new (string, string, string?)[] { ("vendor_a", "one", null), ("vendor_b", "two", null) });

        var aircraft = new AircraftScanner().ListAircraft(Official);

        Assert.Equal(new[] { "vendor_a", "vendor_b" }, aircraft.Select(a => a.VendorName).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Scanner_SeveralPresetVendors_KeepsTheOldBehaviour()
    {
        AddAircraftPackage("two-vendors", "twov", new[] { "first", "second" },
            new (string, string, string?)[] { ("painter", "one", null) });

        var aircraft = Assert.Single(new AircraftScanner().ListAircraft(Official));

        Assert.Equal("painter", aircraft.VendorName);
    }

    // ---- versions ------------------------------------------------------------------------------

    [Fact]
    public void Scanner_Md11_HasAllVersionsThenOneVersionPerTagSet()
    {
        AddMd11();

        var aircraft = Assert.Single(new AircraftScanner().ListAircraft(Official));

        Assert.True(aircraft.HasVariants);
        Assert.Equal(4, aircraft.VariantCount);
        Assert.True(aircraft.Variants[0].IsAllVersions);
        Assert.Equal("All versions", aircraft.Variants[0].DisplayName);
        Assert.Equal(
            new[] { "F · GE", "F · PW", "PAX · GE", "PAX · PW" },
            aircraft.Variants.Skip(1).Select(v => v.DisplayName).ToArray());

        var fge = aircraft.Variants.Single(v => v.Key == "f,ge");
        Assert.Equal("F,GE", fge.RequiredTags);
        Assert.Equal(2, fge.OfficialLiveryCount); // hues_ge/n619fe and hangar226_ge/d-alcc
        Assert.NotNull(fge.DefaultThumbnailPath);
        Assert.Equal("4 versions", aircraft.ActivityBadgeText);
    }

    [Fact]
    public void VariantNames_DropASharedPrefix_AndExteriorEndings()
    {
        var names = AircraftVariantDetector.DisplayNames(new[]
        {
            "a330_200_exterior, a330_eng_ge",
            "a330_300_exterior, a330_eng_rr, a330_wings",
            "a330_300p2f_exterior, a330_eng_ge",
        });

        Assert.Equal("200 · ENG GE", names["a330_200_exterior, a330_eng_ge"]);
        Assert.Equal("300 · ENG RR · WINGS", names["a330_300_exterior, a330_eng_rr, a330_wings"]);
        Assert.Equal("300P2F · ENG GE", names["a330_300p2f_exterior, a330_eng_ge"]);
    }

    [Fact]
    public void Variants_NotOfferedOnTheCitationX()
    {
        AddAircraftPackage("msfsffx-c750", "c750", new[] { "ffx" },
            new (string, string, string?)[] { ("ffx", "livery01", "standard"), ("ffx", "livery01w", "winglets") });

        var aircraft = Assert.Single(new AircraftScanner().ListAircraft(Official));

        Assert.Empty(aircraft.Variants);
    }

    [Theory]
    [InlineData("PAX,GE", true)]
    [InlineData("pax, ge", true)]
    [InlineData("GE", true)]
    [InlineData(null, true)]
    [InlineData("F,GE", false)]
    [InlineData("PAX,GE,LOW", false)]
    public void Variant_Accepts_LiveriesWhoseTagsItHasAll(string? liveryTags, bool accepted)
    {
        var variant = new AircraftVariantInfo { Key = AircraftVariantInfo.KeyOf("PAX,GE"), DisplayName = "PAX · GE", RequiredTags = "PAX,GE" };

        Assert.Equal(accepted, variant.Accepts(liveryTags));
    }

    // ---- official liveries spread over several folders ---------------------------------------

    [Fact]
    public void OfficialList_Md11_ListsEveryPaintersFolder_WithTheirTags()
    {
        AddMd11();
        var aircraft = new AircraftScanner().ListAircraft(Official).Single();

        var liveries = new OfficialLiveryProvider().List(aircraft);

        Assert.Equal(5, liveries.Count);
        var ohLga = liveries.Single(l => l.FolderName == "oh-lga");
        Assert.Equal("hues_ge/oh-lga", ohLga.DisplayName);
        Assert.Equal("PAX,GE", ohLga.RequiredTags);
        Assert.Equal("hues_ge", Path.GetFileName(ohLga.VendorPath));
    }

    [Fact]
    public void OfficialList_OneFolder_ShowsTheFolderNameAlone()
    {
        AddAircraftPackage("microsoft-aircraft-a310-300", "a310-300", new[] { "inibuilds" },
            new (string, string, string?)[] { ("inibuilds", "pan am", "airframe") });
        var aircraft = new AircraftScanner().ListAircraft(Official).Single();

        var livery = Assert.Single(new OfficialLiveryProvider().List(aircraft));

        Assert.Equal("pan am", livery.DisplayName);
    }

    [Fact]
    public void Stage_Md11_PlacesTheCopyInThePresetsVendorFolder_AndPointsBackAcrossFolders()
    {
        AddMd11();
        var aircraft = new AircraftScanner().ListAircraft(Official).Single();
        var provider = new OfficialLiveryProvider();
        var livery = provider.List(aircraft).Single(l => l.FolderName == "oh-lga");

        var staged = provider.Stage(livery, aircraft, _tree.At("Workspace"));

        var dest = Path.Combine(staged, "SimObjects", "Airplanes", aircraft.SimObjectName, "liveries", "tfdi-design", "oh-lga");
        Assert.True(File.Exists(Path.Combine(dest, "texture.exterior", "fuse_albd.png.ktx2")));
        Assert.Null(new LiveryCfgEditor().ReadRequiredTags(Path.Combine(dest, "livery.cfg"))); // all versions until a version is picked
        Assert.Equal(@"..\..\..\hues_ge\oh-lga", OfficialLiveryProvider.OriginalLiveryFromCopy(livery, aircraft));
    }

    // ---- applying a livery for one version ---------------------------------------------------

    private static AircraftVariantInfo Version(string tags, string name) =>
        new() { Key = AircraftVariantInfo.KeyOf(tags), DisplayName = name, RequiredTags = tags };

    private static ApplyLiveryRequest WithVariant(ApplyLiveryRequest request, AircraftVariantInfo? variant) => new()
    {
        Aircraft = request.Aircraft,
        Source = request.Source,
        UseDr = request.UseDr,
        PackageName = request.PackageName,
        Activity = request.Activity,
        Variant = variant,
    };

    [Fact]
    public void Apply_ForOneVersion_WritesItsTags_AndOutranksAllVersions()
    {
        using var s = new ApplyScenario(Md11);
        s.AddSourceLivery("N66NA", displayName: "Pan American N66NA", extraLiveryCfg: "[SELECTION]\r\nrequired_tags = \"PAX,GE\"\r\n");
        var request = WithVariant(s.Request("N66NA", useDr: false), Version("F,GE", "F · GE"));

        var result = new PackageBuilder().ApplyWithNotes(request, s.Community);

        var cfgPath = Path.Combine(s.DestVendor(), "!!N66NA", "livery.cfg");
        var cfg = new LiveryCfgEditor();
        Assert.Equal("F,GE", cfg.ReadRequiredTags(cfgPath));
        Assert.Single(File.ReadAllLines(cfgPath), l => l.Contains("required_tags", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("!!N66NA (F / GE)", cfg.ReadLiveryName(cfgPath));
        Assert.False(Directory.Exists(Path.Combine(s.DestVendor(), "!N66NA")));
        Assert.Contains(result.Notes, n => n.Contains("the livery had \"PAX,GE\""));

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(s.PackageFolder(), "manifest.json")));
        Assert.Equal("f,ge", manifest.RootElement.GetProperty("career_variant").GetString());
        Assert.Equal("F · GE", manifest.RootElement.GetProperty("career_variant_display").GetString());
        Assert.Equal("F,GE", manifest.RootElement.GetProperty("career_variant_tags").GetString());
        Assert.EndsWith(" - F · GE", manifest.RootElement.GetProperty("title").GetString());

        var installed = Assert.Single(new InstalledPackagesManager().List(s.Community));
        Assert.Equal("f,ge", installed.VariantKey);
        Assert.Equal("F · GE", installed.SlotDisplayName);
        Assert.True(installed.HasVariant);
    }

    [Fact]
    public void Apply_ForOneVersion_Preview_MatchesTheFilesWritten()
    {
        using var s = new ApplyScenario(Md11);
        s.AddSourceLivery("N66NA");
        var request = WithVariant(s.Request("N66NA", useDr: false), Version("PAX,GE", "PAX · GE"));

        var preview = new PackageBuilder().Preview(request, s.Community);

        Assert.Equal("!!N66NA", preview.WinningLiveryName);
        Assert.All(preview.Files, f => Assert.Contains("/!!N66NA/", f.RelativePath));
    }

    [Fact]
    public void Apply_ForOneVersion_WithDr_TagsTheWinningDrFolder()
    {
        using var s = new ApplyScenario(Md11);
        s.AddSourceLivery("N66NA");
        s.AddSourceLivery("N66NA_DR", fallback1: @"..\..\N66NA\texture");
        var request = WithVariant(s.Request("N66NA", useDr: true), Version("PAX,GE", "PAX · GE"));

        new PackageBuilder().Apply(request, s.Community);

        var cfg = new LiveryCfgEditor();
        Assert.Equal("PAX,GE", cfg.ReadRequiredTags(Path.Combine(s.DestVendor(), "!!N66NA_DR", "livery.cfg")));
        Assert.Null(cfg.ReadRequiredTags(Path.Combine(s.DestVendor(), "N66NA", "livery.cfg"))); // paint source only
    }

    [Fact]
    public void Apply_AllVersions_KeepsTheOldRecipe()
    {
        using var s = new ApplyScenario(Md11);
        s.AddSourceLivery("N66NA", extraLiveryCfg: "[SELECTION]\r\nrequired_tags = \"PAX,GE\"\r\n");
        var allVersions = new AircraftVariantInfo { Key = AircraftVariantInfo.AllVersionsKey, DisplayName = "All versions" };
        var request = WithVariant(s.Request("N66NA", useDr: false), allVersions);

        new PackageBuilder().Apply(request, s.Community);

        var cfgPath = Path.Combine(s.DestVendor(), "!N66NA", "livery.cfg");
        Assert.Equal("PAX,GE", new LiveryCfgEditor().ReadRequiredTags(cfgPath));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(s.PackageFolder(), "manifest.json")));
        Assert.Equal(string.Empty, manifest.RootElement.GetProperty("career_variant").GetString());
        Assert.False(Assert.Single(new InstalledPackagesManager().List(s.Community)).HasVariant);
    }

    // ---- shared folders a livery's textures fall back to ---------------------------------------

    [Fact]
    public void Md11_SharedTextureFolder_IsCopiedBesideTheLivery()
    {
        using var s = new ApplyScenario(Md11);
        s.AddSourceLivery("N66NA", fallback1: @"..\..\Common_Files_PAA");
        s.AddSourceFile("Common_Files_PAA", "TF_MD11_TAIL_GE_ALBD.PNG.KTX2", "pan-am-tail");

        var result = s.Apply("N66NA", useDr: false);

        Assert.Equal("pan-am-tail", File.ReadAllText(Path.Combine(s.DestVendor(), "Common_Files_PAA", "TF_MD11_TAIL_GE_ALBD.PNG.KTX2")));
        Assert.Contains(result.Notes, n => n.StartsWith("Copied same-vendor shared-assets sibling 'Common_Files_PAA'"));
    }

    [Theory]
    [InlineData(@"..\texture")]
    [InlineData(@"..\..\..\..\texture")]
    [InlineData(@"..\..\..\..\texture\detailMap")]
    public void Md11_FallbacksOutsideTheVendorFolder_AreNotSiblings(string fallback)
    {
        using var s = new ApplyScenario(Md11);
        s.AddSourceLivery("N66NA", fallback1: fallback);

        var result = s.Apply("N66NA", useDr: false);

        Assert.Equal(new[] { "!N66NA" }, Directory.EnumerateDirectories(s.DestVendor()).Select(Path.GetFileName).ToArray());
        Assert.DoesNotContain(result.Notes, n => n.Contains("sibling", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SharedTextureFolder_IsStillNotCopied_OnOtherAircraft()
    {
        using var s = new ApplyScenario("asobo_c172sp");
        s.AddSourceLivery("N66NA", fallback1: @"..\..\Common_Files_PAA");
        s.AddSourceFile("Common_Files_PAA", "tail_albd.png.ktx2", "tail");

        s.Apply("N66NA", useDr: false);

        Assert.False(Directory.Exists(Path.Combine(s.DestVendor(), "Common_Files_PAA")));
    }

    // ---- livery.cfg ----------------------------------------------------------------------------

    [Fact]
    public void SetRequiredTags_ReplacesTheSelectionSection_BelowALeadingComment()
    {
        var path = _tree.Write(_tree.At("livery.cfg"),
            "; copied by Career Livery Manager\r\n[VERSION]\r\nmajor =1\r\n\r\n[SELECTION]\r\nrequired_tags = \"PAX,GE\"\r\n\r\n[GENERAL]\r\nname = \"x\"\r\n");

        new LiveryCfgEditor().SetRequiredTags(path, "F,GE");

        var lines = File.ReadAllLines(path);
        Assert.Equal("; copied by Career Livery Manager", lines[0]);
        Assert.Equal("[Selection]", lines[1]);
        Assert.Equal("required_tags = \"F,GE\"", lines[2]);
        Assert.Single(lines, l => l.Contains("required_tags"));
        Assert.Contains("[GENERAL]", lines);
        Assert.Contains("[VERSION]", lines);
    }
}
