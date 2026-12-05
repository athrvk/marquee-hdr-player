using System.Xml.Linq;
using Marquee.Core.Launch;
using Marquee.Core.Tests.Fixtures;

namespace Marquee.Core.Tests.Launch;

/// <summary>
/// The committed Store manifest (M11) against the registration data: the file types, the hand-off's parameters, the alias,
/// the capability, the placeholder identity and the logos. A type added to one side can't be forgotten in the other.
/// </summary>
public class PackageManifestTests
{
    private const string ManifestPath = "src/Marquee.App/Packaging/Package.appxmanifest";
    private const string ImagesPath = "src/Marquee.App/Packaging/Images";

    private static readonly XNamespace Foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
    private static readonly XNamespace Uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
    private static readonly XNamespace Uap3 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/3";
    private static readonly XNamespace Uap5 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/5";
    private static readonly XNamespace Rescap = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";

    private static XDocument Load() => XDocument.Load(RepoFiles.Find(ManifestPath));

    private static XElement Association(XDocument doc, string name)
        => doc.Descendants(Uap3 + "FileTypeAssociation").Single(e => (string?)e.Attribute("Name") == name);

    private static string[] FileTypes(XElement association)
        => association.Element(Uap + "SupportedFileTypes")!.Elements(Uap + "FileType").Select(e => e.Value.Trim()).ToArray();

    [Fact]
    public void The_playlist_association_lists_RegistrationEntries_FileTypes()
        => Assert.Equal(RegistrationEntries.FileTypes, FileTypes(Association(Load(), "marquee.m3u")), StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void The_video_association_lists_RegistrationEntries_VideoTypes()
        => Assert.Equal(RegistrationEntries.VideoTypes, FileTypes(Association(Load(), "marquee.video")), StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Both_associations_pass_the_path_quoted()
    {
        var doc = Load();
        Assert.Equal("\"%1\"", (string?)Association(doc, "marquee.m3u").Attribute("Parameters"));
        Assert.Equal("\"%1\"", (string?)Association(doc, "marquee.video").Attribute("Parameters"));
    }

    [Fact]
    public void The_video_association_opens_one_file_at_a_time()
        // As the HKCU video ProgID's MultiSelectModel=Single (RegistrationEntries).
        => Assert.Equal("Single", (string?)Association(Load(), "marquee.video").Attribute("MultiSelectModel"));

    [Fact]
    public void RunFullTrust_is_the_only_capability()
    {
        var capabilities = Load().Root!.Element(Foundation + "Capabilities")!.Elements().ToList();
        var only = Assert.Single(capabilities);
        Assert.Equal(Rescap + "Capability", only.Name);
        Assert.Equal("runFullTrust", (string?)only.Attribute("Name"));
    }

    [Fact]
    public void The_alias_is_Marquee_exe()
    {
        var alias = Assert.Single(Load().Descendants(Uap5 + "ExecutionAlias"));
        Assert.Equal("Marquee.exe", (string?)alias.Attribute("Alias"));
    }

    [Fact]
    public void The_committed_identity_is_the_placeholder()
    {
        var root = Load().Root!;
        var identity = root.Element(Foundation + "Identity")!;
        Assert.Equal("Marquee.Placeholder", (string?)identity.Attribute("Name"));
        Assert.Equal("CN=Marquee Placeholder", (string?)identity.Attribute("Publisher"));
        Assert.Equal("0.0.1.0", (string?)identity.Attribute("Version"));
        Assert.Equal("x64", (string?)identity.Attribute("ProcessorArchitecture"));

        var properties = root.Element(Foundation + "Properties")!;
        Assert.Equal("Marquee", properties.Element(Foundation + "DisplayName")!.Value);
        Assert.Equal("Marquee contributors", properties.Element(Foundation + "PublisherDisplayName")!.Value);
        var visual = Assert.Single(root.Descendants(Uap + "VisualElements"));
        Assert.Equal("Marquee", (string?)visual.Attribute("DisplayName"));
    }

    [Fact]
    public void Windows_11_is_the_minimum_and_26100_the_max_tested()
    {
        var family = Assert.Single(Load().Root!.Element(Foundation + "Dependencies")!.Elements(Foundation + "TargetDeviceFamily"));
        Assert.Equal("Windows.Desktop", (string?)family.Attribute("Name"));
        Assert.Equal("10.0.22000.0", (string?)family.Attribute("MinVersion"));
        Assert.Equal("10.0.26100.0", (string?)family.Attribute("MaxVersionTested"));
    }

    [Fact]
    public void The_application_id_is_App()
    {
        var app = Assert.Single(Load().Descendants(Foundation + "Application"));
        Assert.Equal(PackageIdentity.AppId, (string?)app.Attribute("Id"));
    }

    [Fact]
    public void No_migration_progids()
        => Assert.DoesNotContain(Load().Descendants(), e => e.Name.LocalName == "MigrationProgIds");

    [Fact]
    public void Every_logo_the_manifest_names_has_images()
    {
        var doc = Load();
        var values = doc.Descendants().Attributes().Select(a => a.Value)
            .Concat(doc.Descendants().Where(e => !e.HasElements).Select(e => e.Value))
            .Select(v => v.Trim())
            .Where(v => v.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.NotEmpty(values);

        var images = RepoFiles.Find(ImagesPath);
        foreach (var value in values)
        {
            Assert.StartsWith(@"Images\", value, StringComparison.Ordinal);
            var stem = Path.GetFileNameWithoutExtension(value);
            var variants = Directory.Exists(images)
                ? Directory.GetFiles(images, stem + ".scale-*.png").Concat(Directory.GetFiles(images, stem + ".targetsize-*.png"))
                : [];
            Assert.True(variants.Any(), $"No scale or targetsize image for {value}");
        }
    }
}
