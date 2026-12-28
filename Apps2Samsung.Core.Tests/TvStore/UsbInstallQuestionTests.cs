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
}
