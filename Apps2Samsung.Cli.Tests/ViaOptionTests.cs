namespace Apps2Samsung.Cli.Tests;

public sealed class ViaOptionTests
{
    [Theory]
    [InlineData("tvstore", true)]
    [InlineData("tv-store", true)]
    [InlineData("sdb", false)]
    public void Via_picks_the_way_in(string value, bool tvStore)
    {
        var (o, error) = CliOptions.Parse(new[] { "install", "app.wgt", "--tv", "192.168.1.50", "--via", value });
        Assert.Null(error);
        Assert.Equal(tvStore, o.ViaTvStore);
    }

    [Fact]
    public void Usb_goes_the_TV_Store_way()
    {
        // Only TV-Store can install to a drive (#1275), so --usb is a hand-off by itself.
        var (o, error) = CliOptions.Parse(new[] { "install", "app.wgt", "--tv", "192.168.1.50", "--usb" });
        Assert.Null(error);
        Assert.True(o.Usb);
        Assert.True(o.ViaTvStore);
    }

    [Theory]
    [InlineData(true, "app.wgt", false)]
    [InlineData(true, "runtime.tpk", true)]
    [InlineData(true, "/home/me/Runtime.TPK", true)]
    [InlineData(false, "runtime.tpk", false)]
    [InlineData(true, null, false)]
    public void Usb_with_another_package_stays_on_the_TV(bool usb, string? file, bool staysOnTv)
    {
        // Only a .wgt can go on a drive (#1275): the run says so and installs the usual way.
        Assert.Equal(staysOnTv, Commands.InstallCommand.UsbStaysOnTv(usb, file));
        Assert.Contains(".wgt", Commands.InstallCommand.UsbNotAWgtWarning);
        Assert.Contains("TV's own storage", Commands.InstallCommand.UsbNotAWgtWarning);
    }

    [Fact]
    public void Via_tvstore_by_name_is_told_apart_from_usb()
    {
        var (usbOnly, _) = CliOptions.Parse(new[] { "install", "app.tpk", "--tv", "192.168.1.50", "--usb" });
        Assert.True(usbOnly.ViaTvStore);
        Assert.False(usbOnly.ViaTvStoreAsked);
        var (both, _) = CliOptions.Parse(new[] { "install", "app.tpk", "--tv", "192.168.1.50", "--usb", "--via", "tvstore" });
        Assert.True(both.ViaTvStoreAsked);
    }

    [Fact]
    public void Without_usb_nothing_is_asked_of_the_drive()
    {
        var (o, error) = CliOptions.Parse(new[] { "install", "app.wgt", "--tv", "192.168.1.50", "--via", "tvstore" });
        Assert.Null(error);
        Assert.False(o.Usb);
    }

    [Theory]
    [InlineData(Apps2Samsung.TvStore.TvStoreUsbOffer.NotAsked, null, false)]
    [InlineData(Apps2Samsung.TvStore.TvStoreUsbOffer.Offered, "offered", false)]
    [InlineData(Apps2Samsung.TvStore.TvStoreUsbOffer.TvStoreTooOld, "tvstore-too-old", true)]
    [InlineData(Apps2Samsung.TvStore.TvStoreUsbOffer.SwitchedOff, "switched-off", true)]
    [InlineData(Apps2Samsung.TvStore.TvStoreUsbOffer.NoDrive, "no-drive", true)]
    [InlineData(Apps2Samsung.TvStore.TvStoreUsbOffer.NotAWgt, "not-a-wgt", true)]
    public void The_result_says_what_the_TV_offers(Apps2Samsung.TvStore.TvStoreUsbOffer offer, string? word, bool explains)
    {
        Assert.Equal(word, Commands.InstallCommand.UsbWord(offer));
        var line = Commands.InstallCommand.UsbLine(offer);
        Assert.Equal(explains, line is not null);
        // No dash other than the hyphen in any text a person reads.
        if (line is not null) Assert.DoesNotContain(line, c => c is '\u2013' or '\u2014');
    }

    [Fact]
    public void Via_refuses_anything_else()
    {
        var (_, error) = CliOptions.Parse(new[] { "install", "app.wgt", "--via", "usb" });
        Assert.NotNull(error);
    }
}
