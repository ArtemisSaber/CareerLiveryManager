using System.Text;
using CareerLiveryManager.Core.Services;
using CareerLiveryManager.Core.Tests.Support;

namespace CareerLiveryManager.Core.Tests;

/// <summary>Reading files back out of an MSFS 2024 ".fsarchive".</summary>
public sealed class FsArchiveTests : IDisposable
{
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private string Write(byte[] archive) => _tree.WriteBytes(_tree.At("pkg", "minimal.fsarchive"), archive);

    private static string Text(byte[]? bytes) => Encoding.UTF8.GetString(Assert.IsType<byte[]>(bytes));

    [Fact]
    public void StoredFiles_AreReadByPath_WhateverTheSeparatorsOrCase()
    {
        var archive = FsArchive.TryOpen(Write(FsArchiveWriter.Build(new[]
        {
            (@"simobjects\airplanes\c750\liveries\ffx\livery06\livery.cfg", "[GENERAL]\r\nName = Livery 6\r\n"),
            (@"simobjects\airplanes\c750\common\model\model.cfg", "[models]\r\n"),
        })));

        Assert.NotNull(archive);
        Assert.Equal("[GENERAL]\r\nName = Livery 6\r\n", Text(archive.Read("SimObjects/Airplanes/C750/liveries/ffx/livery06/livery.cfg")));
        Assert.Equal("[models]\r\n", Text(archive.Read(@"simobjects\airplanes\c750\common\model\model.cfg")));
        Assert.Contains("simobjects/airplanes/c750/liveries/ffx/livery06/livery.cfg", archive.Paths);
        Assert.Null(archive.Read("simobjects/airplanes/c750/liveries/ffx/livery07/livery.cfg"));
    }

    [Fact]
    public void CompressedFiles_AreDecompressed()
    {
        var archive = FsArchive.TryOpen(Write(FsArchiveWriter.Build(new[] { ("_texture_metadata.json.fsc", "{\"format_version\":1}") }, compress: true)));

        Assert.Equal("{\"format_version\":1}", Text(archive!.Read("_texture_metadata.json.fsc")));
    }

    [Fact]
    public void EncryptedArchive_IsNotRead()
    {
        Assert.Null(FsArchive.TryOpen(Write(FsArchiveWriter.Build(new[] { ("a.cfg", "x") }, scheme: "aes"))));
    }

    [Theory]
    [InlineData("not an archive at all")]
    [InlineData("RASA")]
    [InlineData("RASA\u0002\u0000\u0000\u0000\u0001\u0000\u0000\u0000ÿÿ\u0000\u0000{")]
    public void SomethingElse_IsNotRead(string content)
    {
        Assert.Null(FsArchive.TryOpen(Write(Encoding.Latin1.GetBytes(content))));
    }
}
