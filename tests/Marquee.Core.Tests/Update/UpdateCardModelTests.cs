using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public class UpdateCardModelTests
{
    private static readonly ReleaseVersion V0100 = new(0, 10, 0);
    private static readonly ReleaseVersion V0101 = new(0, 10, 1);

    private static UpdateOffer Offer(UpdateKind kind = UpdateKind.Installed, bool pageOnly = false, bool failedHere = false,
        ReadyInstaller? ready = null, ReleaseAsset? setup = null) =>
        new(V0101, V0100, kind, "https://example.test/release", setup ?? new ReleaseAsset("setup.exe", "https://example.test/s", 130_023_424, null),
            null, ready, pageOnly, failedHere);

    private static UpdateCardContent For(UpdateOffer offer, UpdateCardPhase phase, int percent = 0) =>
        UpdateCardModel.For(offer, phase, percent);

    private static IEnumerable<UpdateChoice> Choices(UpdateCardContent c) => c.Buttons.Select(b => b.Choice);

    [Fact]
    public void Installed_offer()
    {
        var c = For(Offer(), UpdateCardPhase.Offer);
        Assert.Equal("UPDATE AVAILABLE", c.Caption);
        Assert.Equal(new[]
        {
            "Marquee 0.10.1 is out. You have 0.10.0.",
            "Marquee downloads it from GitHub (124 MB), checks it, then closes, updates and opens again. Where you are in the video is saved.",
        }, c.Lines);
        Assert.Equal(new[] { UpdateChoice.Update, UpdateChoice.WhatsNew, UpdateChoice.Skip, UpdateChoice.NotNow }, Choices(c));
        Assert.Equal("Update and restart", c.Buttons[0].Label);
        Assert.True(c.Buttons[0].Primary);
        Assert.True(c.Buttons[1].External);
        Assert.False(c.Buttons[2].External);
        Assert.Null(c.Percent);
    }

    [Fact]
    public void Downloading_shows_the_percent_and_only_cancel()
    {
        var c = For(Offer(), UpdateCardPhase.Downloading, 46);
        Assert.Equal("UPDATE AVAILABLE", c.Caption);
        Assert.Equal(new[] { "Downloading Marquee 0.10.1 \u2026 46 %" }, c.Lines);
        Assert.Equal(46, c.Percent);
        Assert.Equal(new[] { UpdateChoice.Cancel }, Choices(c));
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(140, 100)]
    public void The_percent_stays_within_0_and_100(int given, int shown) =>
        Assert.Equal(shown, For(Offer(), UpdateCardPhase.Downloading, given).Percent);

    [Fact]
    public void Download_failed_and_checksum_failed()
    {
        var failed = For(Offer(), UpdateCardPhase.DownloadFailed);
        Assert.Equal(new[] { "The download didn't finish. Nothing was changed." }, failed.Lines);
        Assert.Equal(new[] { UpdateChoice.TryAgain, UpdateChoice.ReleasePage, UpdateChoice.NotNow }, Choices(failed));
        Assert.Equal("Try again", failed.Buttons[0].Label);
        Assert.Equal("Open the release page", failed.Buttons[1].Label);
        Assert.True(failed.Buttons[1].External);

        var sum = For(Offer(), UpdateCardPhase.ChecksumFailed);
        Assert.Equal(new[] { "The download didn't match its checksum, so it was deleted. Nothing was changed." }, sum.Lines);
        Assert.Equal(Choices(failed), Choices(sum));
    }

    [Fact]
    public void Ready()
    {
        var offer = Offer(ready: new ReadyInstaller("0.10.1", "setup-0.10.1.exe", "abc", 1));
        var c = For(offer, UpdateCardPhase.Ready);
        Assert.Equal("UPDATE READY", c.Caption);
        Assert.Equal(new[]
        {
            "Marquee 0.10.1 is downloaded and checked. You have 0.10.0.",
            "Marquee closes, updates and opens again. Where you are in the video is saved.",
        }, c.Lines);
        Assert.Equal("Install and restart", c.Buttons[0].Label);
        Assert.Equal(UpdateChoice.Install, c.Buttons[0].Choice);
        Assert.Equal(new[] { UpdateChoice.Install, UpdateChoice.WhatsNew, UpdateChoice.Skip, UpdateChoice.NotNow }, Choices(c));
    }

    [Fact]
    public void Zip_copy()
    {
        var c = For(Offer(UpdateKind.Portable, pageOnly: true), UpdateCardPhase.PageOnly);
        Assert.Equal("UPDATE AVAILABLE", c.Caption);
        Assert.Equal(new[]
        {
            "Marquee 0.10.1 is out. You have 0.10.0.",
            "This copy runs from a folder, so it can't update itself. Close Marquee, then unzip the new version in place of this folder.",
        }, c.Lines);
        Assert.Equal(new[] { UpdateChoice.ReleasePage, UpdateChoice.Skip, UpdateChoice.NotNow }, Choices(c));
        Assert.Equal("Open the release page", c.Buttons[0].Label);
        Assert.True(c.Buttons[0].External);
        Assert.True(c.Buttons[0].Primary);
    }

    [Fact]
    public void Failed_twice_here()
    {
        var c = For(Offer(pageOnly: true, failedHere: true), UpdateCardPhase.PageOnly);
        Assert.Equal("The update didn't install here. You can install it from the release page.", c.Lines[1]);
        Assert.Equal(new[] { UpdateChoice.ReleasePage, UpdateChoice.Skip, UpdateChoice.NotNow }, Choices(c));
    }

    [Fact]
    public void Initial_phase()
    {
        Assert.Equal(UpdateCardPhase.Offer, UpdateCardModel.InitialPhase(Offer()));
        Assert.Equal(UpdateCardPhase.Ready, UpdateCardModel.InitialPhase(Offer(ready: new ReadyInstaller("0.10.1", "s.exe", "abc", 1))));
        Assert.Equal(UpdateCardPhase.PageOnly, UpdateCardModel.InitialPhase(Offer(UpdateKind.Portable, pageOnly: true)));
        Assert.Equal(UpdateCardPhase.PageOnly, UpdateCardModel.InitialPhase(Offer(pageOnly: true, failedHere: true)));
    }

    [Fact]
    public void An_offer_without_a_known_setup_size_leaves_the_size_out()
    {
        var c = For(Offer() with { Setup = null }, UpdateCardPhase.Offer);
        Assert.StartsWith("Marquee downloads it from GitHub, checks it", c.Lines[1]);
    }

    [Theory]
    [InlineData(130_023_424L, "124 MB")]
    [InlineData(1_048_576L, "1 MB")]
    [InlineData(524_288L, "1 MB")]      // half a MB rounds away from zero
    [InlineData(1_572_864L, "2 MB")]    // 1.5 MB rounds up
    [InlineData(2_621_440L, "3 MB")]    // 2.5 MB rounds away from zero, not to even
    [InlineData(1_000L, "1 MB")]        // under a MB
    [InlineData(0L, "1 MB")]
    public void Size_text(long bytes, string expected) => Assert.Equal(expected, UpdateText.SizeText(bytes));

    [Fact]
    public void The_copy_is_the_designs()
    {
        Assert.Equal("Marquee checks GitHub once a day for a new version \u00B7 Setup turns it off", UpdateText.DisclosureNotice);
        Assert.Equal(Marquee.Core.Screen.Notices.ResumedLife, UpdateText.DisclosureLife);
        Assert.Equal("Check GitHub for a new version once a day", UpdateText.SwitchLabel);
        Assert.Equal("Marquee 0.10.1 is available", UpdateText.OfferLine(V0101, false));
        Assert.Equal("Marquee 0.10.1 is downloaded", UpdateText.OfferLine(V0101, true));
        Assert.Equal("Update\u2026", UpdateText.OfferLink(false));
        Assert.Equal("Install\u2026", UpdateText.OfferLink(true));
        Assert.Equal("Update to Marquee 0.10.1\u2026", UpdateText.MenuLabel(V0101));
        Assert.Equal("Updated to Marquee 0.10.1", UpdateText.Updated(V0101));
        Assert.Equal(Marquee.Core.Screen.Notices.ResumedLife, UpdateText.UpdatedLife);
    }
}
