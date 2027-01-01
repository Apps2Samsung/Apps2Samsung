using Apps2Samsung.TvStore;

namespace Apps2Samsung.Core.Tests.TvStore;

/// <summary>What a head tells its user after an install to the TV's USB drive (#1275).</summary>
public sealed class TvStoreUsbInstallTests
{
    // The key itself stands in for its text, so a test reads which sentence was picked.
    private static string Key(string k) => k.StartsWith("tvStoreSentBody", StringComparison.Ordinal) || k is "usbInstalledBody" or "usbInstalledUnchecked" or "usbInstalledInternal" or "usbInstalledInternalTpkOld" or "usbInstallTimeout" ? k + " {0}" : k == "usbInstallFailed" ? k + " {0} {1}" : k;

    private static TvStoreHandoffResult Sent(bool? starts, string? why = null, bool opened = true) =>
        new(new TvStoreUploadResult("abc", "x.wgt", 1, "00", null, null, UsbEnabled: true, UsbDrives: 1, InstallStarts: starts, InstallWhyNot: why), opened);

    [Fact]
    public void On_the_drive_and_seen_there()
    {
        var r = TvStoreUsbInstall.Describe(Sent(true), new TvStoreUploadOutcome("done", "usb", true, null), "App", Key);
        Assert.True(r.Installed);
        Assert.False(r.Failed);
        Assert.Equal("usbInstalledTitle", r.Title);
        Assert.Equal("usbInstalledBody App", r.Body);
    }

    [Fact]
    public void On_the_drive_but_not_checked_says_so()
    {
        var r = TvStoreUsbInstall.Describe(Sent(true), new TvStoreUploadOutcome("done", "usb", false, null), "App", Key);
        Assert.True(r.Installed);
        Assert.Equal("usbInstalledUnchecked App", r.Body);
    }

    private static TvStoreHandoffResult SentFile(string name, bool? tpk) =>
        new(new TvStoreUploadResult("abc", name, 1, "00", null, null, UsbEnabled: true, UsbDrives: 1, InstallStarts: true, UsbTpk: tpk), true);

    [Theory]
    [InlineData("x.tpk", null, "usbInstalledInternalTpkOld App")]   // a TV-Store before 0.3.67: it never sent a .tpk the way a TV takes it
    [InlineData("X.TPK", null, "usbInstalledInternalTpkOld App")]
    [InlineData("x.tpk", true, "usbInstalledInternal App")]         // 0.3.67 and newer tried it the right way: the drive itself did not take it
    [InlineData("x.wgt", null, "usbInstalledInternal App")]         // a .wgt went to a drive on the older ones too
    public void A_tpk_that_ended_on_the_TVs_storage_names_an_older_TV_Store(string name, bool? tpk, string body)
    {
        var r = TvStoreUsbInstall.Describe(SentFile(name, tpk), new TvStoreUploadOutcome("done", "internal", null, null), "App", Key);
        Assert.True(r.Installed);
        Assert.Equal(body, r.Body);
    }

    [Fact]
    public void The_drive_did_not_take_it_and_it_went_to_the_TVs_storage()
    {
        var r = TvStoreUsbInstall.Describe(Sent(true), new TvStoreUploadOutcome("done", "internal", null, null), "App", Key);
        Assert.True(r.Installed);
        Assert.Equal("usbInstalledInternalTitle", r.Title);
    }

    [Fact]
    public void A_failure_carries_the_TVs_reason()
    {
        var r = TvStoreUsbInstall.Describe(Sent(true), new TvStoreUploadOutcome("failed", null, null, "no certificate"), "App", Key);
        Assert.True(r.Failed);
        Assert.Equal("usbInstallFailed App no certificate", r.Body);
    }

    [Fact]
    public void An_install_that_never_ended_is_not_called_installed()
    {
        Assert.True(TvStoreUsbInstall.Describe(Sent(true), null, "App", Key).Failed);
        Assert.True(TvStoreUsbInstall.Describe(Sent(true), new TvStoreUploadOutcome("installing", null, null, null), "App", Key).Failed);
    }

    [Theory]
    [InlineData(null, null, "usbWhyTooOld")]
    [InlineData(false, "usb-off", "usbWhyOff")]
    [InlineData(false, "no-drive", "usbWhyNoDrive")]
    [InlineData(false, "not-a-wgt", "usbWhyNotWgt")]
    [InlineData(false, "not-allowed", "usbWhyNotAllowed")]
    public void When_the_TV_will_not_install_by_itself_the_file_waits_and_the_reason_is_said(bool? starts, string? why, string key)
    {
        var r = TvStoreUsbInstall.Describe(Sent(starts, why), null, "App", Key);
        Assert.True(r.Waiting);
        Assert.False(r.Installed);
        Assert.False(r.Failed);
        Assert.StartsWith(key, r.Body);
        Assert.Contains("tvStoreSentBody x.wgt", r.Body);
    }

    [Fact]
    public void Every_sentence_is_in_the_language_file_without_a_long_dash()
    {
        var en = new Apps2Samsung.Localization.LocalizationCatalog();
        foreach (var k in new[] { "lblInstallToUsb", "hintInstallToUsb", "usbInstallingStatus", "usbInstalledTitle", "usbInstalledBody", "usbInstalledUnchecked", "usbInstalledInternalTitle", "usbInstalledInternal", "usbInstallFailedTitle", "usbInstallFailed", "usbInstallTimeout", "usbNeedsTvStore", "usbWhyTooOld", "usbWhyOff", "usbWhyNoDrive", "usbWhyNotWgt", "usbWhyNotAllowed" })
        {
            var text = en.GetString(k);
            Assert.NotEqual(k, text);
            Assert.DoesNotContain(text, c => c is '\u2013' or '\u2014');
        }
    }
}
