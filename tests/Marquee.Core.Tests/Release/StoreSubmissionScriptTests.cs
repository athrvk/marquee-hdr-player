using System.Text;
using System.Text.Json.Nodes;
using Marquee.Core.Tests.Fixtures;

namespace Marquee.Core.Tests.Release;

/// <summary>
/// <c>installer/release/Set-StoreSubmission.ps1</c>: edits a Store submission's JSON (release notes on every listing, publish
/// mode Immediate), checks its shape, and reads whether a submission is in flight. Fixtures are invented JSON; no network.
/// </summary>
public sealed class StoreSubmissionScriptTests : IDisposable
{
    private const string ScriptPath = "installer/release/Set-StoreSubmission.ps1";

    private readonly string _dir = Directory.CreateTempSubdirectory("marquee-store-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Script => RepoFiles.Find(ScriptPath);

    private string Write(string name, string text, bool bom = false)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text, new UTF8Encoding(bom));
        return path;
    }

    private string OutFile => Path.Combine(_dir, "out.json");

    private (int ExitCode, string StdOut, string StdErr) Edit(string submissionJson, string notes)
        => PwshRunner.Run(Script, "-Mode", "Edit", "-Submission", Write("in.json", submissionJson),
            "-Notes", Write("notes.md", notes), "-Out", OutFile);

    private (int ExitCode, string StdOut, string StdErr) Check(string submissionJson)
        => PwshRunner.Run(Script, "-Mode", "Check", "-Submission", Write("in.json", submissionJson));

    private (int ExitCode, string StdOut, string StdErr) State(string submissionJson, string statusText, string version)
        => PwshRunner.Run(Script, "-Mode", "State", "-Submission", Write("in.json", submissionJson),
            "-Status", Write("status.txt", statusText), "-Version", version);

    private JsonNode Result() => JsonNode.Parse(File.ReadAllText(OutFile))!;

    private const string TwoListings = """
        {
          "Id": "1000000000000000001",
          "Status": "PendingCommit",
          "TargetPublishMode": "Manual",
          "ApplicationPackages": [ { "Version": "0.9.0.0", "FileName": "app.msix", "FileStatus": "Uploaded" } ],
          "Listings": {
            "en": { "BaseListing": { "ReleaseNotes": "old notes", "Description": "A player.", "Features": [ "one", "two" ] } },
            "en-us": { "BaseListing": { "Description": "Another description." } }
          },
          "Pricing": { "PriceId": "Free" }
        }
        """;

    [Fact]
    public void Edit_SetsNotesOnEveryListing()
    {
        var (code, stdout, _) = Edit(TwoListings, "What is new\n- one thing");

        Assert.Equal(0, code);
        Assert.Equal("store: release notes set on 2 listings; publish mode Immediate", stdout.Trim());
        var result = Result();
        Assert.Equal("What is new\n- one thing", (string?)result["Listings"]!["en"]!["BaseListing"]!["ReleaseNotes"]);
        Assert.Equal("What is new\n- one thing", (string?)result["Listings"]!["en-us"]!["BaseListing"]!["ReleaseNotes"]);
    }

    [Fact]
    public void Edit_SetsPublishModeImmediate()
    {
        var (code, _, _) = Edit(TwoListings, "notes");

        Assert.Equal(0, code);
        Assert.Equal("Immediate", (string?)Result()["TargetPublishMode"]);
    }

    [Fact]
    public void Edit_KeepsEverythingElse()
    {
        const string deep = """
            {
              "TargetPublishMode": "SpecificDate",
              "Extra": { "a": { "b": { "c": { "d": { "e": { "f": { "g": { "h": { "i": [ 1, 2.5, null, true, { "j": "deep" } ] } } } } } } } } },
              "ApplicationPackages": [ { "Version": "1.0.0.0" } ],
              "Listings": { "en": { "BaseListing": { "Title": "x", "ReleaseNotes": "old" }, "Other": { "k": [ "v" ] } } }
            }
            """;
        var (code, _, _) = Edit(deep, "new notes");

        Assert.Equal(0, code);
        var expected = JsonNode.Parse(deep)!;
        expected["TargetPublishMode"] = "Immediate";
        expected["Listings"]!["en"]!["BaseListing"]!["ReleaseNotes"] = "new notes";
        Assert.True(JsonNode.DeepEquals(expected, Result()), "only the notes and the publish mode may differ");
        Assert.Equal(new[] { "TargetPublishMode", "Extra", "ApplicationPackages", "Listings" },
            Result().AsObject().Select(p => p.Key).ToArray());
    }

    [Fact]
    public void Edit_CamelCaseKeys_KeptAndSet()
    {
        const string camel = """
            {
              "targetPublishMode": "Manual",
              "listings": { "en": { "baseListing": { "releaseNotes": "old", "title": "t" } } }
            }
            """;
        var (code, stdout, _) = Edit(camel, "fresh");

        Assert.Equal(0, code);
        Assert.Contains("1 listings", stdout);
        var result = Result();
        Assert.Equal("Immediate", (string?)result["targetPublishMode"]);
        Assert.Equal("fresh", (string?)result["listings"]!["en"]!["baseListing"]!["releaseNotes"]);
        Assert.Null(result["TargetPublishMode"]);
        Assert.Null(result["listings"]!["en"]!["baseListing"]!["ReleaseNotes"]);
    }

    [Fact]
    public void Edit_NonAsciiNotes_RoundTrip_NoBom()
    {
        var (code, _, _) = Edit(TwoListings, "Café — 日本語 \"quoted\" \U0001F3AC");

        Assert.Equal(0, code);
        Assert.Equal("Café — 日本語 \"quoted\" \U0001F3AC", (string?)Result()["Listings"]!["en"]!["BaseListing"]!["ReleaseNotes"]);
        var bytes = File.ReadAllBytes(OutFile);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "no BOM");
    }

    [Fact]
    public void Edit_MissingBaseListing_FailsAndWritesNothing()
    {
        var (code, stdout, _) = Edit("""{ "TargetPublishMode": "Manual", "Listings": { "en": { "Other": {} } } }""", "n");

        Assert.Equal(1, code);
        Assert.Equal("store: missing Listings.en.BaseListing", stdout.Trim());
        Assert.False(File.Exists(OutFile));
    }

    [Fact]
    public void Check_ValidSubmission_PrintsFieldsOk()
    {
        var (code, stdout, _) = Check(TwoListings);

        Assert.Equal(0, code);
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal("store: fields ok", lines[^1]);
        Assert.Contains("Listings.en.BaseListing.ReleaseNotes", lines);
        Assert.Contains("ApplicationPackages[].Version", lines);
        Assert.Contains("TargetPublishMode", lines);
    }

    [Fact]
    public void Check_MissingListings_FailsNamingListings()
    {
        var (code, stdout, _) = Check("""{ "TargetPublishMode": "Manual" }""");

        Assert.Equal(1, code);
        Assert.Equal("store: missing Listings", stdout.Trim());
    }

    [Fact]
    public void Check_ListingWithoutBaseListing_FailsNamingIt()
    {
        var (code, stdout, _) = Check("""{ "TargetPublishMode": "Manual", "Listings": { "en": { "BaseListing": {} }, "fr": { "Nope": {} } } }""");

        Assert.Equal(1, code);
        Assert.Equal("store: missing Listings.fr.BaseListing", stdout.Trim());
    }

    [Fact]
    public void Check_MissingPublishMode_FailsNamingIt()
    {
        var (code, stdout, _) = Check("""{ "Listings": { "en": { "BaseListing": {} } } }""");

        Assert.Equal(1, code);
        Assert.Equal("store: missing TargetPublishMode", stdout.Trim());
    }

    [Fact]
    public void Check_PrintsKeyPathsNotValues()
    {
        var (code, stdout, stderr) = Check("""
            { "TargetPublishMode": "SecretLookingValue123",
              "Token": "SecretLookingValue123",
              "ApplicationPackages": [ { "Version": "SecretLookingValue123" } ],
              "Listings": { "en": { "BaseListing": { "Description": "SecretLookingValue123" } } } }
            """);

        Assert.Equal(0, code);
        Assert.DoesNotContain("SecretLookingValue123", stdout);
        Assert.DoesNotContain("SecretLookingValue123", stderr);
        Assert.Contains("Token", stdout);
    }

    [Fact]
    public void State_SameVersion_AlreadySubmitted()
    {
        var (code, stdout, _) = State(TwoListings, "Certification", "0.9.0");

        Assert.Equal(0, code);
        Assert.Equal("state: already-submitted", stdout.Trim());
    }

    [Fact]
    public void State_OtherVersionInFlight_Blocked()
    {
        var (code, stdout, _) = State(TwoListings, "Status: Certification", "0.9.1");

        Assert.Equal(0, code);
        Assert.Equal("state: blocked 0.9.0.0", stdout.Trim());
    }

    [Theory]
    [InlineData("CommitStarted")]
    [InlineData("preprocessing")]
    [InlineData("Release")]
    [InlineData("Publishing")]
    public void State_InFlightStatuses_Blocked(string status)
    {
        var (_, stdout, _) = State(TwoListings, status + "\n", "0.9.1");

        Assert.Equal("state: blocked 0.9.0.0", stdout.Trim());
    }

    [Theory]
    [InlineData("Published")]
    [InlineData("PendingCommit")]
    [InlineData("Draft")]
    [InlineData("CertificationFailed")]
    [InlineData("PublishFailed")]
    [InlineData("")]
    public void State_NotInFlight_Submit(string status)
    {
        var (code, stdout, _) = State(TwoListings, status, "0.9.1");

        Assert.Equal(0, code);
        Assert.Equal("state: submit", stdout.Trim());
    }

    [Fact]
    public void State_PublishedOtherVersion_Submit()
    {
        var (code, stdout, _) = State(TwoListings, "Published", "0.9.1");

        Assert.Equal(0, code);
        Assert.Equal("state: submit", stdout.Trim());
    }

    [Fact]
    public void State_SeveralPackages_BlockedNamesHighest()
    {
        const string json = """{ "ApplicationPackages": [ { "Version": "0.9.0.0" }, { "version": "0.10.0.0" }, { "Version": "0.9.5.0" } ] }""";
        var (_, stdout, _) = State(json, "Certification", "1.0.0");

        Assert.Equal("state: blocked 0.10.0.0", stdout.Trim());
    }

    // What "msstore publish --noCommit" leaves (msstore v0.4.4): the old package marked for deletion, the new one with no
    // Version until Partner Center processes it (serialized as null).
    private const string UncommittedDraft = """
        {
          "ApplicationPackages": [
            { "Version": "0.9.0.0", "FileName": "old.msixupload", "FileStatus": "PendingDelete" },
            { "Version": null, "FileName": "new.msixupload", "FileStatus": "PendingUpload" }
          ]
        }
        """;

    [Theory]
    [InlineData("Submission Status = PendingCommit")]
    [InlineData("Draft")]
    public void State_UncommittedDraftWithNullVersion_Submit(string status)
    {
        var (code, stdout, _) = State(UncommittedDraft, status, "0.9.1");

        Assert.Equal(0, code);
        Assert.Equal("state: submit", stdout.Trim());
    }

    [Theory]
    [InlineData("Submission Status = PendingCommit")]
    [InlineData("draft")]
    public void State_UncommittedDraftOfThisVersion_Submit(string status)
    {
        // A draft carrying this version was never committed (an earlier attempt stopped before the commit).
        var (code, stdout, _) = State(TwoListings, status, "0.9.0");

        Assert.Equal(0, code);
        Assert.Equal("state: submit", stdout.Trim());
    }

    [Fact]
    public void State_MissingVersionKey_Tolerated()
    {
        const string json = """{ "ApplicationPackages": [ { "FileName": "new.msixupload" }, { "Version": "0.9.0.0" } ] }""";
        var (code, stdout, _) = State(json, "Published", "0.9.1");

        Assert.Equal(0, code);
        Assert.Equal("state: submit", stdout.Trim());
    }

    [Fact]
    public void State_InFlightWithNullVersionPackage_BlockedNamesTheKnownVersion()
    {
        var (code, stdout, _) = State(UncommittedDraft, "Submission Status = Certification", "0.9.1");

        Assert.Equal(0, code);
        Assert.Equal("state: blocked 0.9.0.0", stdout.Trim());
    }

    [Theory]
    [InlineData("Submission Status = CertificationFailed")]
    [InlineData("CommitFailed")]
    [InlineData("PreProcessingFailed")]
    [InlineData("ReleaseFailed")]
    [InlineData("PublishFailed")]
    [InlineData("Submission Status = Canceled")]
    public void State_ThisVersionFailedOrCanceled_Submit(string status)
    {
        var (code, stdout, _) = State(TwoListings, status, "0.9.0");

        Assert.Equal(0, code);
        Assert.Equal("state: submit", stdout.Trim());
    }

    [Theory]
    [InlineData("Submission Status = Published")]
    [InlineData("Submission Status = Certification")]
    [InlineData("CommitStarted")]
    [InlineData("PendingPublication")]
    // "None" is not a failure: msstore v0.4.4 passes Partner Center's status string through and defines no "no submission"
    // status (with no submission it prints no status line at all).
    [InlineData("None")]
    public void State_ThisVersionInFlightOrPublished_AlreadySubmitted(string status)
    {
        var (code, stdout, _) = State(TwoListings, status, "0.9.0");

        Assert.Equal(0, code);
        Assert.Equal("state: already-submitted", stdout.Trim());
    }

    [Fact]
    public void State_MissingApplicationPackages_FailsNamingIt()
    {
        var (code, stdout, _) = State("""{ "Listings": {} }""", "Published", "0.9.1");

        Assert.Equal(1, code);
        Assert.Equal("store: missing ApplicationPackages", stdout.Trim());
    }
}
