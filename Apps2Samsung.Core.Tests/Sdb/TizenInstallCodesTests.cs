using Apps2Samsung.Sdb;

namespace Apps2Samsung.Tests.Sdb;

// The numbers in a TV's failure line, and what a TV's firmware says they mean.
public class TizenInstallCodesTests
{
    [Theory]
    [InlineData("app_id[AbCdEfGhIj.App] install failed[118, -12], reason: Check certificate error : :Invalid format of certificate in signature.:<-2>", "install", 118, -12, "Check certificate error : :Invalid format of certificate in signature.:<-2>")]
    [InlineData("app_id[x] install failed[118,-20]", "install", 118, -20, null)]
    [InlineData("app_id[x] install failed[118012]", "install", 118, -12, null)]
    [InlineData("app_id[x] install failed[118022]\r\nspend time for wascmd is [3]ms", "install", 118, -22, null)]
    [InlineData("app_id[x] install failed[118]", "install", 118, null, null)]
    [InlineData("app_id[x] download failed[116]", "download", 116, null, null)]
    [InlineData("app_id[x] uninstall start, app_id[x] uninstall failed[132]", "uninstall", 132, null, null)]
    [InlineData("app_id[x] Launch Failed[15]", "launch", 15, null, null)]
    public void Parse_ReadsBothNumbers_InEverySpelling(string output, string verb, int service, int? installer, string? reason)
    {
        var code = TizenInstallCodes.Parse(output);

        Assert.NotNull(code);
        Assert.Equal(verb, code!.Verb);
        Assert.Equal(service, code.Service);
        Assert.Equal(installer, code.Installer);
        Assert.Equal(reason, code.Reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("app_id[x] install completed")]
    [InlineData("Pull skipped or failed")]
    public void Parse_WithoutAFailureLine_IsNull(string? output) => Assert.Null(TizenInstallCodes.Parse(output));

    [Fact]
    public void Bracket_IsTheTvsOwnSpelling()
    {
        Assert.Equal("[118, -12]", TizenInstallCodes.Parse("install failed[118012]")!.Bracket);
        Assert.Equal("[132]", TizenInstallCodes.Parse("uninstall failed[132]")!.Bracket);
    }

    // The names every other part of the app already goes by, as the firmware's table has them.
    [Theory]
    [InlineData(-12, "Check certificate error")]
    [InlineData(-11, "Author certificate not match")]
    [InlineData(-4, "Operation not allowed")]
    [InlineData(-19, "Parsing error")]
    [InlineData(-22, "Security error")]
    [InlineData(-20, "Privilege error")]
    [InlineData(-3, "Out of disc space")]
    [InlineData(-26, "Global symlink error")]
    [InlineData(-1, "General error")]
    public void InstallerName_FollowsTheFirmwaresTable(int code, string name) => Assert.Equal(name, TizenInstallCodes.InstallerName(code));

    [Theory]
    [InlineData(0)]
    [InlineData(-27)]
    [InlineData(5)]
    public void InstallerName_OutsideTheTable_IsNull(int code) => Assert.Null(TizenInstallCodes.InstallerName(code));

    [Fact]
    public void Explain_NamesAnInstallerCodeTheTvLeftBare_WithWhatToDo()
    {
        var text = TizenInstallCodes.Explain("app_id[x] install failed[118020]");

        Assert.NotNull(text);
        Assert.Contains("\"Privilege error\" [118, -20]", text);
        Assert.Contains("Partner certificate", text);
    }

    [Fact]
    public void Explain_DoesNotRepeatANameTheTvPrinted()
    {
        Assert.Null(TizenInstallCodes.Explain("install failed[118, -21], reason: Register application error : something"));
        Assert.Equal("The package asks for a privilege this certificate may not use, which usually means it needs a Partner certificate.",
            TizenInstallCodes.Explain("install failed[118, -20], reason: Privilege error : http://developer.samsung.com/privilege/x"));
    }

    [Theory]
    [InlineData("install failed[110]", "does not install this kind of package [110]")]
    [InlineData("install failed[112]", "USB folder [112]")]
    [InlineData("install failed[16]", "could not find or read the package file [16]")]
    [InlineData("uninstall failed[131]", "does not allow this app to be removed [131]")]
    [InlineData("uninstall failed[132]", "no record of this app [132]")]
    public void Explain_PutsTheAppServicesCodesInWords(string output, string part) =>
        Assert.Contains(part, TizenInstallCodes.Explain(output));

    [Theory]
    [InlineData("install failed[999]")]
    [InlineData("install failed[118]")]
    [InlineData("install failed[118, -99]")]
    [InlineData("all good")]
    public void Explain_WithNothingKnown_IsNull(string output) => Assert.Null(TizenInstallCodes.Explain(output));
}
