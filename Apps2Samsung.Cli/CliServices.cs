using Apps2Samsung.Certificate;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Install;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Localization;
using Apps2Samsung.Packaging;
using Apps2Samsung.Sdb;
using Apps2Samsung.Services;
using TizenSdb.SdbClient;

namespace Apps2Samsung.Cli;

/// <summary>The composition root: the Core services one run needs, built from the parsed options.</summary>
public sealed class CliServices : IAsyncDisposable
{
    public CliOptions Options { get; }
    public Output Out { get; }
    public CliAppConfig Config { get; }
    /// <summary>The desktop app's settings, shared through the data directory.</summary>
    public DesktopSettings Desktop { get; }
    public HttpClient Http { get; }
    public InProcessSdbEngine Sdb { get; }
    public INetworkService Network { get; }
    private string? _pickedCardIp;
    /// <summary>
    /// The address of the network card picked in the desktop's Settings, as that card is on this
    /// machine now; empty when the desktop is on automatic, was never used, or the card is gone.
    /// Read once per run.
    /// </summary>
    public string PickedCardIp
    {
        get
        {
            if (_pickedCardIp is not null)
                return _pickedCardIp;
            try
            {
                var cards = Desktop.SavedNetworkInterfaceName.Length == 0 || Desktop.LocalIpPicked == false
                    ? Array.Empty<Apps2Samsung.Models.NetworkInterfaceOption>()
                    : Network.GetNetworkInterfaceOptionsAsync().GetAwaiter().GetResult();
                _pickedCardIp = Apps2Samsung.Services.NetworkCardChoice
                    .Resolve(Desktop.LocalIpPicked, Desktop.SavedNetworkInterfaceName, cards).Address;
            }
            catch (Exception ex) when (ex is System.Net.NetworkInformation.NetworkInformationException or PlatformNotSupportedException or InvalidOperationException or System.Net.Sockets.SocketException)
            {
                _pickedCardIp = string.Empty;
            }
            return _pickedCardIp;
        }
    }
    public CatalogLoader Catalog { get; }
    /// <summary>Signed repositories (#1018): adding one; the catalog loads them through <see cref="Catalog"/>.</summary>
    public Apps2Samsung.Catalog.Repositories.SignedRepositories Repositories { get; }
    public CertificateProvisioningService Provisioning { get; }
    /// <summary>The certificate authorities in use: the shipped ones, or a newer set that was downloaded (#1153).</summary>
    public AuthorityStore Authorities { get; }
    public PackageInstaller Installer { get; }
    /// <summary>English strings for the keys Core reports (guards, certificate steps).</summary>
    public LocalizationCatalog Strings { get; }

    // False when the engine is the menu's (see the constructor): the menu disposes it, not this run.
    private readonly bool _ownsSdb;

    /// <param name="sdb">The menu's engine, for a command the menu runs (#975). Null builds a new one.
    /// Samsung's sdbd serves one connection at a time on some sets (a 2020 UN32T4300 among them): a
    /// second engine next to the menu's opens a second connection while the menu's is still held, and
    /// the TV resets every attempt, so the install, uninstall or leftovers run from the menu failed with
    /// "Connection reset by peer" while the menu's own app list kept working. One engine, one connection.</param>
    public CliServices(CliOptions options, InProcessSdbEngine? sdb = null)
    {
        Options = options;
        Out = new Output(options);
        CliPaths.Use(options.DataDir);
        Directory.CreateDirectory(CliPaths.CliDir);
        Desktop = new DesktopSettings(CliPaths.DataDir);
        // Automatic certificate backups (#1068): the desktop's folder and index, since the CLI shares its
        // certificate store. A certificate made before this existed is backed up on the first run,
        // unless the shared setting turned them off (#1280).
        Apps2Samsung.Certificate.CertificateBackups.Configure(
            CliPaths.CertificateStore,
            Path.Combine(CliPaths.DataDir, Apps2Samsung.Certificate.CertificateBackups.IndexFileName),
            new Apps2Samsung.Certificate.FolderBackupTarget(Apps2Samsung.Certificate.CertificateBackups.DefaultFolder(CliPaths.DataDir)));
        Apps2Samsung.Certificate.CertificateBackups.Automatic = Desktop.AutomaticCertificateBackups;
        Apps2Samsung.Certificate.CertificateBackups.Changed();
        // TV-Store's own backup of each TV (#1179), the desktop's file as the CLI shares its data folder.
        Apps2Samsung.TvStore.TvStoreBackups.Configure(Path.Combine(CliPaths.DataDir, Apps2Samsung.TvStore.TvStoreBackups.FileName));
        // The app list of each TV, kept by itself (#1069), with a copy next to the certificate backups
        // (#1177): the desktop's files, as the CLI shares its data folder.
        Apps2Samsung.Catalog.SavedTvs.Configure(Path.Combine(CliPaths.DataDir, Apps2Samsung.Catalog.SavedTvs.FileName));
        Apps2Samsung.Catalog.TvBackups.Configure(
            Path.Combine(CliPaths.DataDir, Apps2Samsung.Catalog.TvBackups.IndexFileName),
            new Apps2Samsung.Certificate.FolderBackupTarget(Apps2Samsung.Catalog.TvBackups.DefaultFolder(CliPaths.DataDir)));
        // The session log (#975), except for `logs` itself, which would only list its own new file.
        if (options.Command is not ("logs" or "log"))
            CliLog.Start(Out, options);

        Config = new CliAppConfig(Desktop)
        {
            GitHubToken = options.GitHubToken,
            DeletePreviousInstall = options.RemoveFirst,
            KeepWgtFile = options.Keep,
            ShowAllJellyfinVersions = options.AllVersions,
            ForceSamsungLogin = options.ForceLogin,
            ManualDuids = string.IsNullOrWhiteSpace(options.ManualDuids) ? Desktop.ManualDuids : options.ManualDuids,
            LocalIp = options.LocalIp ?? string.Empty,
        };

        // Connections through Core's race (#1267): both address families, and a dead host known in seconds.
        Http = new HttpClient(Apps2Samsung.Network.RacingConnect.CreateHandler()) { Timeout = TimeSpan.FromMinutes(5) };
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Apps2Samsung-CLI");
        Authorities = new AuthorityStore(CliPaths.Authorities, CliPaths.EnsureCaFiles());

        // The engine persists its RSA auth keypair; give it the CLI's own directory.
        SdbTcpDevice.KeyDirectory = CliPaths.CliDir;
        _ownsSdb = sdb is null;
        Sdb = sdb ?? new InProcessSdbEngine();
        // As on the desktop: a Tizen Studio sdb server (Device Manager, Emulator Manager) holds the
        // TV's one debug connection, so it is cleared before every fresh connect.
        InProcessSdbEngine.ClearCompetingSdbServer = ProcessHelper.KillSdbServers;

        // The desktop's extra scan IP is folded into the sweep here too.
        Network = new NetworkService(customIpProvider: () => Desktop.UserCustomIp, maxConcurrentHosts: 64);
        // The user's own sources: the ones stored with the desktop app, plus --source for this run.
        Catalog = new CatalogLoader(Http, options.GitHubToken, () =>
            Apps2Samsung.Catalog.UserSources.Parse(Desktop.UserSourcesJson)
                .Concat(options.Sources.Select(link => new Apps2Samsung.Catalog.UserSource { Url = link }))
                .ToList(), Out.Warn, key => Strings.GetString(key));
        Repositories = new Apps2Samsung.Catalog.Repositories.SignedRepositories(Http, Path.Combine(CliPaths.CliDir, "repositories"));
        Strings = new LocalizationCatalog();

        var login = new BrowserSamsungLogin(!options.NoBrowser, TimeSpan.FromSeconds(options.LoginTimeoutSeconds), Out.Progress, Out.Notice);
        var certService = new TizenCertificateService(Http, CertificateEndpoints.Default);
        Provisioning = new CertificateProvisioningService(certService, login);

        // Only the patchers that have input here: a community package's user_settings (#791), and the
        // launcher icon or title chosen per app (`icons`, or the desktop's Settings > App icons), last
        // so the choice wins over the package's own.
        Installer = new PackageInstaller(Sdb, Config, new IPackagePatcher[]
        {
            new UserSettingsPatcher(Config), new TvStoreAddressPatcher(),
            new AppTitlePackagePatcher(Config), new CustomIconPackagePatcher(Config, new NoOblongIconSource()),
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_ownsSdb)
            await Sdb.DisposeAsync();
        Http.Dispose();
        Out.Dispose();
    }
}
