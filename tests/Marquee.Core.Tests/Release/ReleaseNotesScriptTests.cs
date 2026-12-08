using System.Diagnostics;
using System.Text;
using Marquee.Core.Tests.Fixtures;

namespace Marquee.Core.Tests.Release;

/// <summary>
/// <c>installer/release/Get-ReleaseNotes.ps1</c>: the notes come from the annotated tag's message (or, in tests, a message file),
/// are checked (non-empty, at most 1500 characters) and written as UTF-8 without a BOM. Real git repos are made in temp folders
/// with invented identities.
/// </summary>
public sealed class ReleaseNotesScriptTests : IDisposable
{
    private const string ScriptPath = "installer/release/Get-ReleaseNotes.ps1";

    private readonly string _dir = Directory.CreateTempSubdirectory("marquee-notes-").FullName;

    public void Dispose()
    {
        try
        {
            // git marks object files read-only on Windows.
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Script => RepoFiles.Find(ScriptPath);

    private string OutFile => Path.Combine(_dir, "notes.md");

    private static void Git(string repo, params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = repo,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add("-c"); info.ArgumentList.Add("user.name=Test");
        info.ArgumentList.Add("-c"); info.ArgumentList.Add("user.email=test@example.invalid");
        info.ArgumentList.Add("-c"); info.ArgumentList.Add("commit.gpgsign=false");
        info.ArgumentList.Add("-c"); info.ArgumentList.Add("tag.gpgsign=false");
        foreach (var a in args) info.ArgumentList.Add(a);
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var p = Process.Start(info) ?? throw new InvalidOperationException("git did not start");
        var err = p.StandardError.ReadToEndAsync();
        var @out = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromSeconds(60))) { p.Kill(true); throw new TimeoutException("git hung (hang guard)"); }
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {err.GetAwaiter().GetResult()}");
        _ = @out.GetAwaiter().GetResult();
    }

    private string NewRepo()
    {
        var repo = Path.Combine(_dir, "repo");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q");
        Git(repo, "commit", "-q", "--allow-empty", "-m", "initial");
        return repo;
    }

    private (int ExitCode, string StdOut, string StdErr) FromTag(string repo, string tag)
        => PwshRunner.Run(Script, "-Tag", tag, "-Out", OutFile, "-RepoPath", repo);

    private (int ExitCode, string StdOut, string StdErr) FromMessage(string text, bool withBom = false)
    {
        var messageFile = Path.Combine(_dir, "message.txt");
        File.WriteAllText(messageFile, text, new UTF8Encoding(withBom));
        return PwshRunner.Run(Script, "-MessageFile", messageFile, "-Out", OutFile);
    }

    [Fact]
    public void AnnotatedTag_WritesMessage()
    {
        var repo = NewRepo();
        Git(repo, "tag", "-a", "v1.2.3", "-m", "Line one\n\nLine two");

        var (exit, stdout, _) = FromTag(repo, "v1.2.3");

        Assert.Equal(0, exit);
        Assert.Equal("Line one\n\nLine two", File.ReadAllText(OutFile));
        Assert.Contains("notes: 18 characters", stdout);
    }

    [Fact]
    public void LightweightTag_Fails()
    {
        var repo = NewRepo();
        Git(repo, "tag", "v1.2.3");

        var (exit, stdout, _) = FromTag(repo, "v1.2.3");

        Assert.Equal(1, exit);
        Assert.Contains("notes: ", stdout);
        Assert.Contains("not an annotated tag", stdout);
        Assert.False(File.Exists(OutFile));
    }

    [Fact]
    public void MissingTag_Fails()
    {
        var repo = NewRepo();

        var (exit, stdout, _) = FromTag(repo, "v9.9.9");

        Assert.Equal(1, exit);
        Assert.Contains("notes: ", stdout);
        Assert.Contains("tag not found", stdout);
        Assert.False(File.Exists(OutFile));
    }

    [Fact]
    public void Exactly1500Characters_Passes()
    {
        var text = new string('a', 1500);

        var (exit, stdout, _) = FromMessage(text);

        Assert.Equal(0, exit);
        Assert.Contains("notes: 1500 characters", stdout);
        Assert.Equal(text, File.ReadAllText(OutFile));
    }

    [Fact]
    public void Characters1501_Fails()
    {
        var (exit, stdout, _) = FromMessage(new string('a', 1501));

        Assert.Equal(1, exit);
        Assert.Contains("longer than 1500 characters (1501)", stdout);
        Assert.False(File.Exists(OutFile));
    }

    [Fact]
    public void SignatureBlock_IsStripped()
    {
        const string sig = "-----BEGIN PGP SIGNATURE-----\n\niQEzBAABCAAdFiEEfake\n=abcd\n-----END PGP SIGNATURE-----\n";
        var (exit, _, _) = FromMessage("Fixes the seek.\n\nSecond paragraph.\n" + sig);

        Assert.Equal(0, exit);
        Assert.Equal("Fixes the seek.\n\nSecond paragraph.", File.ReadAllText(OutFile));
    }

    [Fact]
    public void SignatureBlock_OnAnAnnotatedTag_IsStripped()
    {
        var repo = NewRepo();
        const string sig = "-----BEGIN SSH SIGNATURE-----\nU1NIU0lHfake\n-----END SSH SIGNATURE-----";
        Git(repo, "tag", "-a", "v1.2.3", "-m", "Notes.\n" + sig);

        var (exit, _, _) = FromTag(repo, "v1.2.3");

        Assert.Equal(0, exit);
        Assert.Equal("Notes.", File.ReadAllText(OutFile));
    }

    [Fact]
    public void NonAsciiAndCrlf_KeptAsUtf8WithoutBom()
    {
        const string input = "Café — fix \U0001F3AC\r\nNext";
        const string expected = "Café — fix \U0001F3AC\nNext";

        var (exit, stdout, _) = FromMessage(input);

        Assert.Equal(0, exit);
        var bytes = File.ReadAllBytes(OutFile);
        Assert.Equal(new UTF8Encoding(false).GetBytes(expected), bytes);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Contains($"notes: {expected.Length} characters", stdout);
    }

    /// <summary>
    /// The real-tag path decodes git's output as UTF-8 whatever the console code page is. The message goes in by file
    /// (UTF-8, no BOM), so only the script's decode can change the text.
    /// </summary>
    [Fact]
    public void NonAsciiTagMessage_KeptAsUtf8WithoutBom()
    {
        const string expected = "Café — fix \U0001F3AC\nSecond line";
        var repo = NewRepo();
        var messageFile = Path.Combine(_dir, "tag-message.txt");
        File.WriteAllText(messageFile, expected + "\n", new UTF8Encoding(false));
        Git(repo, "tag", "-a", "v1.2.3", "-F", messageFile);

        var (exit, stdout, _) = FromTag(repo, "v1.2.3");

        Assert.Equal(0, exit);
        Assert.Equal(new UTF8Encoding(false).GetBytes(expected), File.ReadAllBytes(OutFile));
        Assert.Contains($"notes: {expected.Length} characters", stdout);
    }

    [Fact]
    public void WhitespaceOnly_FailsAsEmpty()
    {
        var (exit, stdout, _) = FromMessage("  \r\n\t \n  ");

        Assert.Equal(1, exit);
        Assert.Contains("notes: ", stdout);
        Assert.Contains("empty", stdout);
        Assert.False(File.Exists(OutFile));
    }
}
