using Apps2Samsung.TvStore;

namespace Apps2Samsung.Core.Tests.TvStore;

/// <summary>What a head asks before an install while the USB drive switch is on (#1275).</summary>
public sealed class UsbInstallQuestionTests
{
    [Theory]
    [InlineData("app.wgt")]
    [InlineData("app.tpk")]
    [InlineData("/tmp/downloads/App.WGT")]
    [InlineData(null)]
    public void Switch_off_asks_nothing(string? file) =>
        Assert.Equal(UsbInstallQuestionKind.None, UsbInstallQuestion.For(false, file));

    [Theory]
    [InlineData("app.wgt")]
    [InlineData("App.WGT")]
    [InlineData("/tmp/downloads/some app.wgt")]
    [InlineData(@"C:\Users\me\Downloads\app.Wgt")]
    [InlineData("app.wgt ")]
    [InlineData("runtime.tpk")]
    [InlineData("Runtime.TPK")]
    [InlineData("app.wgt.tpk")]
    public void A_wgt_is_asked_where_it_goes(string file) =>
        Assert.Equal(UsbInstallQuestionKind.AskWhere, UsbInstallQuestion.For(true, file));

    [Theory]
    [InlineData("app.zip")]
    [InlineData("app.tpk.zip")]
    [InlineData("wgt")]
    [InlineData("noextension")]
    public void Another_package_is_told_it_stays_on_the_TV(string file) =>
        Assert.Equal(UsbInstallQuestionKind.TvStorageOnly, UsbInstallQuestion.For(true, file));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void No_file_asks_nothing(string? file) =>
        Assert.Equal(UsbInstallQuestionKind.None, UsbInstallQuestion.For(true, file));

    [Theory]
    [InlineData("app.wgt", true)]
    [InlineData("app.tpk", true)]
    [InlineData(null, false)]
    public void A_wgt_or_a_tpk_can_go_on_a_drive(string? file, bool can) =>
        Assert.Equal(can, UsbInstallQuestion.CanGoOnUsb(file));

    [Theory]
    [InlineData("app.tpk", "4.0", UsbInstallQuestionKind.TpkNeedsNewerTv)]
    [InlineData("App.TPK", "3.0", UsbInstallQuestionKind.TpkNeedsNewerTv)]
    [InlineData("app.tpk", "5.0", UsbInstallQuestionKind.AskWhere)]
    [InlineData("app.tpk", "5.5", UsbInstallQuestionKind.AskWhere)]
    [InlineData("app.tpk", "9.0", UsbInstallQuestionKind.AskWhere)]
    [InlineData("app.tpk", null, UsbInstallQuestionKind.AskWhere)]
    [InlineData("app.wgt", "4.0", UsbInstallQuestionKind.AskWhere)]
    [InlineData("app.zip", "4.0", UsbInstallQuestionKind.TvStorageOnly)]
    public void A_tpk_goes_on_a_drive_from_Tizen_5_0(string file, string? tizen, UsbInstallQuestionKind kind) =>
        Assert.Equal(kind, UsbInstallQuestion.For(true, file, tizen is null ? null : Version.Parse(tizen)));

    [Fact]
    public void The_switch_off_wins_over_the_tpk_rule() =>
        Assert.Equal(UsbInstallQuestionKind.None, UsbInstallQuestion.For(false, "app.tpk", new Version(4, 0)));

    [Theory]
    [InlineData("app.tpk", "4.0", false)]
    [InlineData("app.tpk", "5.0", true)]
    [InlineData("app.tpk", null, true)]
    [InlineData("app.wgt", "4.0", true)]
    public void Can_go_on_a_drive_for_one_TV(string file, string? tizen, bool can) =>
        Assert.Equal(can, UsbInstallQuestion.CanGoOnUsb(file, tizen is null ? null : Version.Parse(tizen)));

    // The version cache is one per process, so these addresses are used by no other test.
    [Fact]
    public async Task Only_a_tpk_with_the_switch_on_asks_for_the_version()
    {
        Assert.Null(await UsbInstallQuestion.TvTizenAsync(false, "app.tpk", null, "192.0.2.1"));
        Assert.Null(await UsbInstallQuestion.TvTizenAsync(true, "app.wgt", null, "192.0.2.1"));
        Assert.Null(await UsbInstallQuestion.TvTizenAsync(true, "app.tpk", null, "198.51.100.201"));
        Apps2Samsung.Sdb.TizenVersionCache.Remember("198.51.100.202", "4.0");
        Assert.Equal(new Version(4, 0), await UsbInstallQuestion.TvTizenAsync(true, "app.tpk", null, "198.51.100.202"));
    }
}
