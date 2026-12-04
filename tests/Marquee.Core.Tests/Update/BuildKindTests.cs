using Marquee.Core.Launch;
using Marquee.Core.Tests.Launch;
using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class BuildKindTests
{
    private static readonly string Temp = Path.GetTempPath();
    private static readonly string Folder = Path.Combine(Temp, "Programs", "Marquee");
    private static readonly string Exe = Path.Combine(Folder, "Marquee.exe");

    private static FakeRegistry Installed(string location)
    {
        var r = new FakeRegistry();
        r.SetString(BuildKind.UninstallKey, "InstallLocation", location);
        return r;
    }

    private static FakeRegistry InstalledHere() => Installed(Folder + Path.DirectorySeparatorChar);

    [Fact]
    public void Packaged_wins_over_everything()
        => Assert.Equal(UpdateKind.Packaged, BuildKind.Classify(true, true, Exe, InstalledHere()));

    [Fact]
    public void Debug_is_debug()
        => Assert.Equal(UpdateKind.Debug, BuildKind.Classify(false, true, Exe, InstalledHere()));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_matching_install_location_is_installed(bool upper, bool bare)
    {
        var loc = upper ? Folder.ToUpperInvariant() : Folder;
        if (!bare) loc += Path.DirectorySeparatorChar;
        Assert.Equal(UpdateKind.Installed, BuildKind.Classify(false, false, Exe, Installed(loc)));
    }

    [Fact]
    public void A_key_pointing_elsewhere_is_portable()
    {
        var other = Path.Combine(Temp, "Elsewhere", "Marquee") + Path.DirectorySeparatorChar;
        Assert.Equal(UpdateKind.Portable, BuildKind.Classify(false, false, Exe, Installed(other)));
    }

    [Fact]
    public void A_missing_key_or_empty_location_is_portable()
    {
        Assert.Equal(UpdateKind.Portable, BuildKind.Classify(false, false, Exe, new FakeRegistry()));
        Assert.Equal(UpdateKind.Portable, BuildKind.Classify(false, false, Exe, Installed("")));
    }

    [Fact]
    public void A_registry_that_throws_is_portable()
        => Assert.Equal(UpdateKind.Portable, BuildKind.Classify(false, false, Exe, new ThrowingRegistry()));

    [Fact]
    public void A_null_exe_path_is_portable()
        => Assert.Equal(UpdateKind.Portable, BuildKind.Classify(false, false, null, InstalledHere()));

    [Fact]
    public void An_unparseable_location_is_portable()
        => Assert.Equal(UpdateKind.Portable, BuildKind.Classify(false, false, Exe, Installed("bad\0path")));

    [Theory]
    [InlineData(UpdateKind.Packaged, "packaged")]
    [InlineData(UpdateKind.Debug, "debug build")]
    [InlineData(UpdateKind.Installed, "installed (HKCU uninstall entry matches this folder)")]
    [InlineData(UpdateKind.Portable, "portable (no HKCU uninstall entry for this folder)")]
    public void Describe_gives_the_log_reason(UpdateKind kind, string text)
        => Assert.Equal(text, BuildKind.Describe(kind));

    private sealed class ThrowingRegistry : IRegistryWriter
    {
        public string? GetString(string subKey, string? name) => throw new System.Security.SecurityException("denied");
        public void SetString(string subKey, string? name, string value) => throw new NotSupportedException();
        public void DeleteTree(string subKey) => throw new NotSupportedException();
        public void DeleteValue(string subKey, string name) => throw new NotSupportedException();
    }
}