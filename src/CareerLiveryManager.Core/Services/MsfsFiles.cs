namespace CareerLiveryManager.Core.Services;

/// <summary>
/// File lookups that follow MSFS's (and Windows') rules on any OS, so Core behaves the same when
/// its tests run on Linux. On Windows every member here behaves exactly like the plain .NET call
/// it replaces.
/// </summary>
internal static class MsfsFiles
{
    /// <summary>
    /// Like <see cref="SearchOption.TopDirectoryOnly"/>, but names match case-insensitively
    /// ("texture.CFG" is a texture.cfg), as they do on Windows.
    /// </summary>
    public static EnumerationOptions TopDirectory { get; } = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Win32,
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
    };

    /// <summary>Like <see cref="SearchOption.AllDirectories"/>, but names match case-insensitively.</summary>
    public static EnumerationOptions AllDirectories { get; } = new()
    {
        RecurseSubdirectories = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Win32,
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
    };

    /// <summary>
    /// A relative path written inside an MSFS file (a texture.cfg fallback, a livery.xml ModelFile)
    /// uses "\" as its separator; this returns it with the separator this OS uses, ready for
    /// <see cref="Path.Combine(string, string)"/>.
    /// </summary>
    public static string ToNativeSeparators(string msfsRelativePath) =>
        msfsRelativePath.Replace('\\', Path.DirectorySeparatorChar);

    /// <summary>
    /// The characters Windows refuses in a file name (what <see cref="Path.GetInvalidFileNameChars"/>
    /// returns there): the package is for a Windows game, so these are the rules that matter on every OS.
    /// </summary>
    public static IReadOnlyCollection<char> InvalidFileNameChars { get; } = new HashSet<char>(
        "\"<>|:*?\\/".Concat(Enumerable.Range(0, 32).Select(i => (char)i)));
}
