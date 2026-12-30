using System.IO.Compression;
using System.Reflection;
using Apps2Samsung.Configuration;
using Apps2Samsung.Install;
using Apps2Samsung.Packaging;

namespace Apps2Samsung.Tests.Install;

// PackageIds.ApplyAsync (#839): the rename remembered for a TV, and the way back from it.
public sealed class PackageIdsTests : IDisposable
{
    private const string Tv = "DUID-1";
    private const string OwnId = "AprZAARz4r";
    private const string RenamedId = "KUW3HHjMUR";

    private readonly string _dir = Directory.CreateTempSubdirectory("a2s-ids-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Package(string file = "app.wgt")
    {
        var path = Path.Combine(_dir, file);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("config.xml").Open()))
            writer.Write($"""
                <?xml version="1.0" encoding="UTF-8"?>
                <widget xmlns="http://www.w3.org/ns/widgets" xmlns:tizen="http://tizen.org/ns/widgets" id="http://example.org/app" version="2.1.0">
                    <tizen:application id="{OwnId}.Jellyfin" package="{OwnId}" required_version="4.0"/>
                </widget>
                """);
        zip.CreateEntry("index.html");
        return path;
    }

    private static string Remembered() => PackageIdRenameStore.Set(null, new PackageIdRenameRecord
    {
        TvDuid = Tv,
        OriginalPackageId = OwnId,
        NewPackageId = RenamedId,
        OriginalAppId = $"{OwnId}.Jellyfin",
        NewAppId = $"{RenamedId}.Jellyfin",
    });

    // A tester's TV (2026-12): the fork's TizenTubeOld.wgt went on under the id derived for it, and the
    // original, built with the same package id, was reinstalled under that id too. Both apps then
    // took the original for the fork and offered the fork's update.
    private const string ForkKey = "fork/app/Old.wgt";
    private const string OriginalKey = "maker/app/New.wgt";

    private static string RememberedFor(string? catalogKey, string newId, string? file) => PackageIdRenameStore.Set(null, new PackageIdRenameRecord
    {
        TvDuid = Tv,
        OriginalPackageId = OwnId,
        NewPackageId = newId,
        OriginalAppId = $"{OwnId}.Jellyfin",
        NewAppId = $"{newId}.Jellyfin",
        PackageFile = file,
        CatalogKey = catalogKey,
    });

    [Fact]
    public async Task RememberedRename_OfAnotherCatalogFile_IsNotReused()
    {
        var config = RenamesConfig.With(RememberedFor(ForkKey, PackageIdCollisions.DerivedId(ForkKey), "Old.wgt"));
        var wgt = Package("New.wgt");

        var rename = await PackageIds.ApplyAsync(wgt, new PackageIdPolicy(Tv, CatalogKey: OriginalKey), config);

        Assert.Null(rename);
        Assert.Equal(($"{OwnId}.Jellyfin", OwnId), await WgtManifest.ReadIdsAsync(wgt));
        // The fork's record stays: its own next install still lands on its tile.
        Assert.Equal(ForkKey, PackageIdRenameStore.Find(config.PackageIdRenamesJson, Tv, OwnId)!.CatalogKey);
    }

    // The tester's record as it is in his settings: no key yet, the fork's derived id, the fork's file name.
    [Fact]
    public async Task RememberedRename_WithoutAKey_OfAnotherFile_IsNotReused()
    {
        var config = RenamesConfig.With(RememberedFor(null, PackageIdCollisions.DerivedId(ForkKey), "Old.wgt"));
        var wgt = Package("New.wgt");

        Assert.Null(await PackageIds.ApplyAsync(wgt, new PackageIdPolicy(Tv, CatalogKey: OriginalKey), config));
        Assert.Equal(($"{OwnId}.Jellyfin", OwnId), await WgtManifest.ReadIdsAsync(wgt));
        // Written on the record once: installs from here on are not under its id.
        var left = PackageIdRenameStore.Find(config.PackageIdRenamesJson, Tv, OwnId)!.DeclinedAtUtc;
        Assert.NotNull(left);
        await PackageIds.ApplyAsync(Package("Newer.wgt"), new PackageIdPolicy(Tv, CatalogKey: OriginalKey), config);
        Assert.Equal(left, PackageIdRenameStore.Find(config.PackageIdRenamesJson, Tv, OwnId)!.DeclinedAtUtc);
    }

    // The same tester, at the next release of the original: his TV has the original under the fork's
    // id. With this head's own record of installing the original there after that rename, the update
    // lands on that copy (one tile, the app's data kept), and the record stays as it is.
    private static readonly DateTimeOffset RenamedAt = DateTimeOffset.Parse("2026-12-24T14:02:19+00:00");
    private static readonly DateTimeOffset InstalledAt = DateTimeOffset.Parse("2026-12-26T01:08:00+00:00");

    private static string OldForkRecord(DateTimeOffset? declinedAt = null) => PackageIdRenameStore.Set(null, new PackageIdRenameRecord
    {
        TvDuid = Tv,
        OriginalPackageId = OwnId,
        NewPackageId = PackageIdCollisions.DerivedId(ForkKey),
        OriginalAppId = $"{OwnId}.Jellyfin",
        NewAppId = $"{PackageIdCollisions.DerivedId(ForkKey)}.Jellyfin",
        PackageFile = "Old.wgt",
        RenamedAtUtc = RenamedAt,
        DeclinedAtUtc = declinedAt,
    });

    private static IReadOnlyList<Apps2Samsung.Models.InstalledApp> OnTv(string packageId, string version) =>
        new[] { new Apps2Samsung.Models.InstalledApp("App", null, $"{packageId}.Jellyfin", version, "2026-12-26", true) };

    [Fact]
    public async Task TheOriginalUnderAForksId_IsUpdatedWhereItIs()
    {
        var forkId = PackageIdCollisions.DerivedId(ForkKey);
        var config = RenamesConfig.With(OldForkRecord());
        var before = config.PackageIdRenamesJson;
        var wgt = Package("New.wgt");

        // The package is 2.1.0 (Package()); the copy on the TV is the release before it.
        var rename = await PackageIds.ApplyAsync(wgt, new PackageIdPolicy(Tv, CatalogKey: OriginalKey, RecordedInstallUtc: InstalledAt), config,
            installed: OnTv(forkId, "2.0.9"));

        Assert.Equal(forkId, rename!.NewId);
        Assert.Equal(($"{forkId}.Jellyfin", forkId), await WgtManifest.ReadIdsAsync(wgt));
        // Nothing written on the record: not left out, not handed to the original's file.
        Assert.Equal(before, config.PackageIdRenamesJson);

        // The same version again (a reinstall) lands there too.
        var again = await PackageIds.ApplyAsync(Package("New2.wgt"), new PackageIdPolicy(Tv, CatalogKey: OriginalKey, RecordedInstallUtc: InstalledAt), config,
            installed: OnTv(forkId, "2.1.0"));
        Assert.Equal(forkId, again!.NewId);
    }

    [Theory]
    [InlineData("no record of installing this file")]
    [InlineData("installed before the rename")]
    [InlineData("the TV has no copy under that id")]
    [InlineData("the copy on the TV is newer: the fork went over it")]
    [InlineData("the TV's apps could not be read")]
    [InlineData("the record was left out before")]
    [InlineData("the TV has an app under the own id too")]
    public async Task TheOriginalUnderAForksId_GoesUnderItsOwnIdWhenThatCannotBeSaid(string why)
    {
        var forkId = PackageIdCollisions.DerivedId(ForkKey);
        var config = RenamesConfig.With(OldForkRecord(why == "the record was left out before" ? RenamedAt.AddDays(3) : null));
        var wgt = Package("New.wgt");
        DateTimeOffset? recorded = why switch
        {
            "no record of installing this file" => null,
            "installed before the rename" => RenamedAt.AddHours(-1),
            _ => InstalledAt,
        };
        var installed = why switch
        {
            "the TV has no copy under that id" => OnTv("SomeOther1", "2.0.9"),
            "the copy on the TV is newer: the fork went over it" => OnTv(forkId, "2.4.1"),
            "the TV's apps could not be read" => null,
            "the TV has an app under the own id too" => OnTv(forkId, "2.0.9").Concat(OnTv(OwnId, "2.0.9")).ToList(),
            _ => OnTv(forkId, "2.0.9"),
        };

        var rename = await PackageIds.ApplyAsync(wgt, new PackageIdPolicy(Tv, CatalogKey: OriginalKey, RecordedInstallUtc: recorded), config, installed: installed);

        Assert.Null(rename);
        Assert.Equal(($"{OwnId}.Jellyfin", OwnId), await WgtManifest.ReadIdsAsync(wgt));
        Assert.NotNull(PackageIdRenameStore.Find(config.PackageIdRenamesJson, Tv, OwnId)!.DeclinedAtUtc);
    }

    [Fact]
    public async Task TheOriginalUnderAForksId_BackToItsOwnId_IsStillTheUsersCall()
    {
        var forkId = PackageIdCollisions.DerivedId(ForkKey);
        var config = RenamesConfig.With(OldForkRecord());
        var wgt = Package("New.wgt");

        var rename = await PackageIds.ApplyAsync(wgt, new PackageIdPolicy(Tv, OwnId: true, CatalogKey: OriginalKey, RecordedInstallUtc: InstalledAt), config,
            installed: OnTv(forkId, "2.0.9"));

        Assert.Null(rename);
        Assert.Equal(($"{OwnId}.Jellyfin", OwnId), await WgtManifest.ReadIdsAsync(wgt));
        Assert.Null(PackageIdRenameStore.Find(config.PackageIdRenamesJson, Tv, OwnId));
    }

    [Fact]
    public async Task RememberedRename_OfTheSameCatalogFile_IsReused_AndAnOldRecordGetsItsKey()
    {
        var config = RenamesConfig.With(RememberedFor(null, PackageIdCollisions.DerivedId(ForkKey), "Old.wgt"));
        var wgt = Package("Old.wgt");

        var rename = await PackageIds.ApplyAsync(wgt, new PackageIdPolicy(Tv, CatalogKey: ForkKey), config);

        Assert.Equal(PackageIdCollisions.DerivedId(ForkKey), rename!.NewId);
        Assert.Equal(ForkKey, PackageIdRenameStore.Find(config.PackageIdRenamesJson, Tv, OwnId)!.CatalogKey);
    }

    [Theory]
    [InlineData(null, "Old.wgt", OriginalKey, "New.wgt", false)]       // no key, another file name: another file's
    [InlineData(null, "New.wgt", OriginalKey, "New.wgt", true)]        // no key, the same file name: cannot be told apart, reused as before
    [InlineData(null, null, OriginalKey, "New.wgt", true)]             // no key, no file name: reused as before
    [InlineData(ForkKey, "New.wgt", OriginalKey, "New.wgt", false)]    // a key decides, whatever the file is called
    [InlineData("MAKER/app/New.wgt", "x.wgt", OriginalKey, "New.wgt", true)]
    [InlineData(ForkKey, "Old.wgt", null, "anything.wgt", true)]       // a file from no catalog takes the record as it always did
    public void IsFor_TellsTheCatalogFilesApart(string? recordKey, string? recordFile, string? key, string file, bool expected)
    {
        var record = new PackageIdRenameRecord { TvDuid = Tv, OriginalPackageId = OwnId, NewPackageId = RenamedId, PackageFile = recordFile, CatalogKey = recordKey };
        Assert.Equal(expected, PackageIdRenameStore.IsFor(record, key, file));
    }

    [Fact]
    public async Task RememberedRename_AppliesWithoutBeingAsked()
    {
        var config = RenamesConfig.With(Remembered());
        var wgt = Package();

        var rename = await PackageIds.ApplyAsync(wgt, new PackageIdPolicy(Tv), config);

        Assert.NotNull(rename);
        Assert.Equal(RenamedId, rename!.NewId);
        Assert.Equal(($"{RenamedId}.Jellyfin", RenamedId), await WgtManifest.ReadIdsAsync(wgt));
        Assert.NotNull(PackageIdRenameStore.Find(config.PackageIdRenamesJson, Tv, OwnId));
    }

    // Deleting the app on the TV and reinstalling brought the remembered id straight back (a tester's
    // TV-Store). OwnId is the way out: the record goes, the package keeps its own id.
    [Fact]
    public async Task OwnId_ForgetsTheRename_AndKeepsThePackagesOwnId()
    {
        var config = RenamesConfig.With(Remembered());
        var wgt = Package();
        var progress = new List<string>();

        var rename = await PackageIds.ApplyAsync(wgt, new PackageIdPolicy(Tv, OwnId: true), config, progress.Add);

        Assert.Null(rename);
        Assert.Equal(($"{OwnId}.Jellyfin", OwnId), await WgtManifest.ReadIdsAsync(wgt));
        Assert.Null(PackageIdRenameStore.Find(config.PackageIdRenamesJson, Tv, OwnId));
        Assert.Contains(progress, line => line.Contains(RenamedId, StringComparison.Ordinal) && line.Contains(OwnId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task OwnId_LeavesOtherTvsRenames()
    {
        var json = PackageIdRenameStore.Set(Remembered(), new PackageIdRenameRecord { TvDuid = "DUID-2", OriginalPackageId = OwnId, NewPackageId = "ZZZZZZZZZZ" });
        var config = RenamesConfig.With(json);

        await PackageIds.ApplyAsync(Package(), new PackageIdPolicy(Tv, OwnId: true), config);

        Assert.Null(PackageIdRenameStore.Find(config.PackageIdRenamesJson, Tv, OwnId));
        Assert.Equal("ZZZZZZZZZZ", PackageIdRenameStore.Find(config.PackageIdRenamesJson, "DUID-2", OwnId)?.NewPackageId);
    }

    [Fact]
    public async Task OwnId_WithNothingRemembered_IsANoOp()
    {
        var config = RenamesConfig.With(string.Empty);
        var wgt = Package();

        Assert.Null(await PackageIds.ApplyAsync(wgt, new PackageIdPolicy(Tv, OwnId: true), config));
        Assert.Equal(OwnId, (await WgtManifest.ReadIdsAsync(wgt)).PackageId);
        Assert.Equal(string.Empty, config.PackageIdRenamesJson);
    }

    // Both at once: not the remembered id, a fresh one, remembered in its turn.
    [Fact]
    public async Task OwnId_AndNewId_GiveAFreshId()
    {
        var config = RenamesConfig.With(Remembered());
        var wgt = Package();

        var rename = await PackageIds.ApplyAsync(wgt, new PackageIdPolicy(Tv, NewId: true, OwnId: true), config);

        Assert.NotNull(rename);
        Assert.NotEqual(RenamedId, rename!.NewId);
        Assert.NotEqual(OwnId, rename.NewId);
        Assert.Equal(rename.NewId, PackageIdRenameStore.Find(config.PackageIdRenamesJson, Tv, OwnId)?.NewPackageId);
    }

    [Fact]
    public async Task NoPolicy_LeavesThePackageAlone()
    {
        var config = RenamesConfig.With(Remembered());
        var wgt = Package();

        Assert.Null(await PackageIds.ApplyAsync(wgt, null, config));
        Assert.Equal(OwnId, (await WgtManifest.ReadIdsAsync(wgt)).PackageId);
    }

    // IAppConfig is wide; ApplyAsync reads and writes only PackageIdRenamesJson.
    public class RenamesConfig : DispatchProxy
    {
        private string _json = string.Empty;

        public static IAppConfig With(string json)
        {
            var config = Create<IAppConfig, RenamesConfig>();
            ((RenamesConfig)(object)config)._json = json;
            return config;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "get_" + nameof(IAppConfig.PackageIdRenamesJson))
                return _json;
            if (method?.Name == "set_" + nameof(IAppConfig.PackageIdRenamesJson))
            {
                _json = args?[0] as string ?? string.Empty;
                return null;
            }
            var type = method?.ReturnType;
            return type == typeof(string) ? string.Empty
                : type is { IsValueType: true } && type != typeof(void) ? Activator.CreateInstance(type)
                : null;
        }
    }
}
