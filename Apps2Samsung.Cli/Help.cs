namespace Apps2Samsung.Cli;

/// <summary>The help text. Written for a person at a terminal and for an agent reading it once.</summary>
public static class Help
{
    public const string Usage = """
        usage: apps2samsung-cli <command> [arguments] [options]
               apps2samsung-cli              on a terminal: the menu (TV, app, install)

        commands
          menu [--tv <ip>]             the menu: every step is one of the commands below, shown before it runs
          scan [--virtual]             find Samsung TVs on this network and whether each can be installed to
          tv <ip>                      check one TV: Developer Mode, debug port, Tizen version, DUID
          tv save <file> --tv <ip>     write down the TV's catalog apps, to install them again after a reset
          tv restore <file> --tv <ip>  install the apps of a saved file that the TV does not have, one by one
          catalog [words...]           list installable apps; words narrow the list by name or description
          installed --tv <ip>          apps on the TV, with the catalog version next to the installed one
                                       (an app with several files is compared with the one this TV got)
          install <app|file> --tv <ip>  install a catalog app by name, or a local .wgt/.tpk file
          update --all --tv <ip>       install every newer version the catalog has for apps on the TV, one by one;
                                       `update <app>... --tv <ip>` updates only the named apps
          sign <file> -o <out> --tv <ip>  sign a local .wgt/.tpk for a TV without installing it
          uninstall <appId> --tv <ip>  remove an app; the app id as `installed` prints it
          launch <appId> --tv <ip>     start an installed app on the TV
          menu                         pick a TV and what to do from lists (what runs without a command on a terminal)
          cert [--tv <ip>]             the signing certificates on this machine; --prepare makes one now,
                                       --export / --import move one between devices
          tvstore --tv <ip>            arm the TV-Store app on the TV: hand it the signing certificate once
          tvstore status --tv <ip>     TV-Store's setup check: installed, version, what Host PC IP means for it
          tvstore log --tv <ip>        save TV-Store's own log from the TV (TV-Store open on the TV)
          tvstore sources --tv <ip>    hand your signed repositories to TV-Store; the TV asks before adding each
          tvstore plugins --tv <ip>    hand the plugins you added to TV-Store; the TV asks before adding each
          leftovers --tv <ip>          the packages left in the TV's install staging folder; --clear deletes
                                       them, --delete <file> one file (the toolbox's Install leftovers)
          installer-probe --tv <ip>    which app type the TV's own installer gives each kind of app (reads
                                       only; the toolbox's Probe the TV's installer)
          unlisted --tv <ip>           the apps the TV still has that its own app list leaves out;
                                       --remove <appId> --yes asks the TV to remove one
          login | logout               sign in to GitHub, for installing the build of a pull request; logout
                                       forgets the sign-in
          logs [show]                  where the session logs are; `logs show` prints the newest, for a bug report
          connection                   whether apps2samsung.com and GitHub answer from here, over IPv4 and IPv6
          self-update                  replace this CLI with the newest release; --check only says whether
                                       there is one, --channel stable|beta picks which releases count
          sources [add|remove ...]     your own sources: a GitHub repository, a release, a .wgt/.tpk link or a
                                       .json feed, listed by `catalog` next to the community apps
          plugins [on|off|add|remove]  plugins: a space of its own in the catalog, made by its maker; from the
                                       catalog (on until turned off) or added by the address of its file
          icons [set|reset ...]        your own launcher icon for an app: a PNG that goes into the package at
                                       every install of it
          apk <file.apk|code>          what an Android app is, who signed it and whether it can run on a TV
                                       through TizenForge; takes a file or a Downloader code

        options
          --json                       one JSON document on stdout instead of text (progress stays on stderr)
          -q, --quiet                  no progress lines
          --plain                      text only: no colours, cards or live progress (as when piped, or with NO_COLOR)
          -y, --yes                    answer yes where a command would stop and ask: pre-install warnings,
                                       overwriting a file, replacing a certificate, trusting a repository key,
                                       removing one of the TV's own apps
          --tv <ip>                    the TV's IP address (from `scan`)
          --local-ip <ip>              Host PC IP seen by the TV; use on a VPN or behind NAT (WSL, Docker,
                                       a VM). Default: the network card picked in the desktop app, else the address this
                                       machine reaches the TV from
          --data-dir <path>            where certificates and caches live (default: the desktop app's folder)
          --github-token <token>       GitHub token for the catalog's API calls (or GITHUB_TOKEN)
          --source <link>              a source for this run only (repeatable): a GitHub repository, a release,
                                       a .wgt/.tpk link or a .json feed, listed as if added with `sources add`
          -h, --help                   this text, or `<command> --help` (or `help <command>`) for one command
          -V, --version                the CLI version (after a command, --version <tag> picks a release)

        exit codes: 0 done, 1 failed, 2 usage, 3 stopped at a check (the message names the flag that continues)
        """;

    private const string Catalog = """
        usage: apps2samsung-cli catalog [words...] [--category <id>] [--all-versions] [--adult] [--beta] [--popular] [--sort <order>] [--source <link>] [--json]

        Lists the apps Apps2Samsung can install: name, category, description, the files or variants to
        choose from (with the version each would install) and where the source lives. Words narrow the
        list to apps whose name or description contains all of them. --category takes an id from the
        community catalog (media, iptv, streaming, games, casting, tools, other, or any it adds); the
        Category column shows each app's. --all-versions keeps every release of an app with a version
        history (Jellyfin) instead of only the newest. Apps the catalog marks adult-only are left out
        unless --adult is given; they are listed with (18+) then. Apps that gain root on the TV are
        listed with (root); `install` needs --allow-root for them. Each app shows its all-time downloads
        when apps2samsung.com has the counts; --popular lists the most downloaded first. --sort added lists the
        apps newest in the catalog first, with the day each was added; apps the catalog has no date for
        come last (--sort downloads is --popular). --beta adds
        the beta version of the apps that have one; `install <app> --beta` installs it.

        An app that needs values from you before it installs (an API key, a server address) lists them
        under "settings"; pass them to `install` with --set key=value. Apps from your own sources
        (`sources`, or --source <link> for this run) are listed with (own source).
        """;

    private const string Install = """
        usage: apps2samsung-cli install <app|file> --tv <ip> [options]

          <app>                 a catalog name as `catalog` prints it (case does not matter; a unique part of it works)
          <link>                an install link from a website or a README (issue #1066):
                                apps2samsung://install?app=<name>[&file=<file>] or the same on
                                https://apps2samsung.com/install; app is the exact catalog name, or a
                                package id or app id from the catalog; the rest of the options still apply
          <file>                a local .wgt or .tpk instead of a catalog app
          <pull request>        the build of a pull request on GitHub, to try a fix before it is merged
                                (issue #1192): its page (https://github.com/<owner>/<name>/pull/<n>),
                                <owner>/<name>#<n>, or an install link with repo=<owner>/<name>&pr=<n>.
                                Takes the newest finished build of its newest commit; needs a GitHub
                                sign-in (`login`, --github-token or GITHUB_TOKEN), GitHub hands build
                                files to nobody else.
                                The build is unreviewed code and replaces the app on the TV
          --file <name>         which file or variant of the app, when it has several (default: the app's default file);
                                for a pull request: which of the build's files, or which package in it
          --version <tag>       which release, for an app with a version history (implies --all-versions)
          --beta                the app's beta version instead of its stable one, when it has one
                                (`catalog --beta` shows which do; issue #1191). Newer and less
                                tested; it replaces the copy on the TV, and installing without
                                --beta goes back
          --from <source>       which source, when several offer the app: official, or a repository's name
                                or id (`catalog` labels each app with its source)
          --set key=value       a value the app asks for before it installs (repeatable; `catalog` lists the keys)
          --partner             sign with a Partner certificate (default: the desktop app's certificate
                                setting; apps that need Partner get it by themselves)
          --tizen-cert [level]  sign with a Tizen certificate instead of a Samsung one: made here from
                                the Tizen SDK's own CA, no Samsung account, no DUID (level: public,
                                partner or platform; default public, partner with --partner). A TV
                                that does not trust it says so; a Tizen 5.0 set takes public and
                                refuses partner and platform (issue #988). Without the flag the
                                desktop app's Settings > Installing choice (Samsung or Tizen) decides
          --samsung-cert        sign with a Samsung certificate for this run, when that setting says Tizen
          --tizen-chain <gen>   which SDK distributor signer generation the Tizen certificate uses:
                                legacy (2012, default where it exists, the one a TV took) or new
                                (2022; platform only has this one)
          --new-id              install under a fresh package id, for a TV that refuses this app's own id
                                ([118, -22]); remembered per TV, so later installs update the same tile
          --own-id              back to the app's own package id on this TV: forget the id remembered by
                                --new-id (the TV then shows a new tile next to the renamed copy; to
                                remove that copy as well: `update <app> --move-to-own-id`)
          --launch              open the app on the TV afterwards
          --remove-first        uninstall the installed copy before installing (erases its data on the TV)
          --keep                keep the downloaded package in the cache folder
          --via tvstore         send the package to TV-Store's upload page instead of installing over SDB:
                                TV-Store comes to the front and asks on the TV, and signs it itself
                                (done by itself when SDB does not answer and TV-Store is running)
          --usb                 install it on a USB drive plugged into the TV instead of the TV's own
                                storage (an experiment; switch it on in TV-Store's Settings on the TV
                                first). Goes the --via tvstore way: only TV-Store can install to a
                                drive. It installs by itself; without the switch or a drive the file
                                waits on the TV for OK instead
                                A .tpk on a drive needs TV-Store 0.3.67 or newer on the TV: with an
                                older one, or when the TV does not take it there, it installs on the
                                TV's own storage
          -y, --yes             continue past pre-install warnings
          --allow-remove        allow removing the installed copy when only a remove-and-reinstall gets
                                the new one on (erases the app's data on the TV)
          --replace             a .tpk whose package id another app on the TV uses: replace that app
                                (a .wgt in that spot goes in as a separate app on its own)
          --allow-root          install an app the catalog marks (root): it gains root on the TV, and
                                afterwards Host PC IP has to be 127.0.0.1; this machine then reaches
                                the TV only through TV-Store's relay (TV-Store 0.3.14+, turned on in
                                its Settings), which the CLI dials by itself on port 26201
          --skip-devmode-check  for testing: don't stop on the TV reporting Developer Mode off or a closed
                                install port; the install then fails at connecting if it really is off
          --no-browser          print the Samsung sign-in address instead of opening a browser
          --login-timeout <s>   how long to wait for the Samsung sign-in (default 300)
          --force-login         make a new certificate even when a usable one exists
          --duids <list>        extra TV DUIDs to put in the certificate (comma-separated; default: the
                                desktop app's setting)

        Which file of an app with several (variants, or builds per Tizen version) a TV got is remembered
        on this machine, shared with the desktop app: `installed` then compares with that file, and the
        menu's Update installs it again. --file picks another and becomes the remembered one.

        The first install for a TV creates a signing certificate, which needs a Samsung account sign-in
        in a browser on this machine. A certificate made by the Apps2Samsung desktop app on the same
        machine is reused; so is one made here, for every later install on that TV.

        Pre-install checks (Developer Mode off, the TV's Developer IP pointing elsewhere, another subnet)
        stop the install with exit code 3 unless --yes is given; they are warnings, a TV can misreport.
        A local file is copied first: your own .wgt/.tpk is never renamed, patched or re-signed.

        A TV that SDB cannot reach (Host PC IP 127.0.0.1 without TV-Store's relay, or the checks above)
        but that runs TV-Store gets the package through TV-Store's upload page instead: customized as
        for an install (--set values included), not signed here; nothing is installed until Install is
        pressed on the TV, so the result is the file waiting there (exit 0, "via": "tvstore").
        """;

    private const string Sign = """
        usage: apps2samsung-cli sign <file> -o <signed file> (--tv <ip> | --duids <DUID>) [--partner] [--json]
               apps2samsung-cli sign <file> -o <signed file> --tizen-cert [public|partner|platform] [--tizen-chain legacy|new] [--json]
               apps2samsung-cli sign <file> -o <signed file> --tv <ip> --samsung-cert [--json]

        Signs a local .wgt or .tpk with the certificate that covers the TV and writes the signed copy to
        -o, without installing it: for tools that install another way (a root service on the TV,
        TV-Store's upload page). The certificate is chosen and made as for `install` (the desktop app's
        certificate setting, Partner with --partner or when the package needs it; a Samsung sign-in in
        the browser when none covers the TV yet). --duids names the TV by its DUID instead of reading it
        over SDB, for a TV whose Host PC IP points elsewhere (127.0.0.1); the first DUID is the TV.
        --tizen-cert signs with a Tizen certificate instead (the Tizen SDK's own CA, made here, no
        Samsung account): it names no TV, so neither --tv nor --duids is needed. A Tizen 5.0 TV takes
        the public one (legacy signer generation) and refuses the others; see `install --help` and
        issue #988. Without the flag the desktop app's Samsung-or-Tizen setting decides;
        --samsung-cert overrides it for this run.
        The input file is never changed.
        """;

    private const string Update = """
        usage: apps2samsung-cli update --all --tv <ip> [install options] [--json]
               apps2samsung-cli update <app>... --tv <ip> [install options] [--json]
               apps2samsung-cli update <app> --tv <ip> --move-to-own-id [--yes] [--json]

        Installs the catalog's newer version of apps on the TV, one after the other, each exactly as
        `install <app> --file <the file this TV got> --from <its source>` would: the same certificate
        logic, the same variant, the same source. --all takes every app whose catalog version is higher
        than the TV's (the "update-available" rows of `installed`); an app whose versions differ but
        cannot be ordered ("different") is only updated when named. A package that asks for values
        gets the ones given with --set, else the ones the desktop app saved. A failure does not stop
        the run; the summary at the end says what was updated and what failed. Install options such
        as --yes, --partner, --tizen-cert, --allow-remove, --allow-root and --local-ip apply to every app.
        With --beta an app that runs its beta version is updated to the next beta; an app on its
        stable version is never moved to a beta by an update.
        With --json: one document with each app's result and its install answer.

        An app can sit on a TV under the package id made for another build (the original under the id
        of one of its forks); `installed` then says so. An update lands on that copy and keeps its data.
        --move-to-own-id installs the app again under its own package id and then removes the old copy.
        The TV keeps an app's data with its package id, so the app starts empty: without --yes this
        only says what it would do. The old copy is removed only once the TV lists the new one.
        """;

    private const string Tv = """
        usage: apps2samsung-cli tv <ip>
               apps2samsung-cli tv save <file> --tv <ip> [--with-settings] [--no-tvstore] [--yes] [--json]
               apps2samsung-cli tv restore <file> --tv <ip> [app...] [--no-tvstore] [install options] [--json]

        tv <ip> checks one TV: Developer Mode, debug port, Tizen version, DUID.

        tv save writes a TV profile: the apps on the TV that are in the catalog or one of your
        sources, each with its variant and the source it came from. Apps that are not (preinstalled,
        from Samsung's store, installed from a file) and apps the catalog removed are left out and
        counted. The values typed for packages that ask for some (a server address, an API key) are
        only written with --with-settings; keep such a file private. --yes writes over an existing file.

        When TV-Store is on the TV (a version after 0.3.40), tv save also takes TV-Store's own backup
        into the file: the pinned apps, its Settings and the sources. TV-Store starts again on the TV
        for this. Its signing certificates and the settings typed for apps on the TV go in only with
        --with-settings. --no-tvstore leaves TV-Store's data out.

        tv restore installs the profile's apps on a TV, after a factory reset, a Smart Hub reset or
        on a new set. Each app is installed exactly as `install <app> --file <its variant> --from
        <its source>` would, in the catalog's current version. An app the TV has already is skipped;
        one the catalog no longer has, or whose source is not added on this machine, is reported.
        A package that asks for values gets them from --set, then from the profile, then from what
        the desktop app saved; without them it is reported with the install line to run. Names
        after the file restore only those apps. A failure does not stop the run. Install options
        such as --yes, --partner, --tizen-cert, --allow-root and --local-ip apply to every app.

        A file with TV-Store's own backup hands it to TV-Store once the apps are back. The TV shows
        what it holds and asks: press Restore there, the command waits for it (up to ten minutes).
        Not when apps are named after the file, and not with --no-tvstore.
        """;

    private const string Cert = """
        usage: apps2samsung-cli cert [--tv <ip>] [--partner] [--prepare] [--duids <DUID,...>] [--force-login] [--json]
               apps2samsung-cli cert --prepare --tizen-cert [public|partner|platform] [--tizen-chain legacy|new] [--force-login]
               apps2samsung-cli cert --export <file> [--partner]
               apps2samsung-cli cert --import <file> [--tv <ip>] [--yes]
               apps2samsung-cli cert backups [--auto on|off] [--json]

        Shows the Public and Partner signing certificates on this machine: whether one exists, until
        when it is valid and which TVs (DUIDs) it covers. With --tv, also whether that TV is covered.
        --prepare creates or extends the certificate for --tv now (the Samsung sign-in happens here
        instead of during the first install), at the level the desktop app's certificate setting picks;
        --partner selects the Partner level instead.
        --prepare --duids <DUID,...> without --tv does the same for TVs whose DUID you already know,
        without reading them over SDB: for a TV whose Host PC IP points elsewhere (127.0.0.1 for a
        TV that roots itself, or another computer). The first DUID is the TV the profile is made for;
        every DUID listed is covered.
        --prepare --tizen-cert makes a Tizen certificate instead (the Tizen SDK's own CA, no Samsung
        account, no TV named in it): "Tizen - Public/Partner/Platform" next to the Samsung profiles,
        reused while valid, remade with --force-login; --tizen-chain new makes the "... New" profile
        with the 2022 SDK signer instead. The listing shows the Tizen profiles too. Without the flag
        the desktop app's Samsung-or-Tizen setting decides; --samsung-cert overrides it for this run.
        --export <file> writes the signing certificate on its own (no settings) to a file, every
        usable level or the Partner one with --partner, for the desktop app, the phone or another
        machine to import; installs there then need no second Samsung sign-in.
        --import <file> shows what the file holds (level, account, validity, TVs covered; with --tv
        whether that TV is among them) and what it would replace here, then imports it. Replacing a
        certificate already on this machine needs --yes. An expired certificate is refused.
        Every new, renewed or imported certificate is backed up by itself, into
        Documents/Apps2Samsung/Certificate backups (the data folder when there is no Documents), the
        same folder the desktop app uses. cert backups lists which certificates are in a backup and
        writes one now when a certificate is in none.
        cert backups --auto off stops that, for a machine whose whole data folder is backed up
        already (Termux, where the backups land inside it): nothing is written by itself any more,
        `cert` warns while a certificate is in no backup, and cert --export <file> makes a copy by
        hand. --auto on turns it back on and backs up what is missing. The setting is the desktop
        app's Settings > Backup switch.
        """;

    private const string TvStore = """
        usage: apps2samsung-cli tvstore --tv <ip> [--partner] [--force-login] [--json]
               apps2samsung-cli tvstore status --tv <ip> [--json]
               apps2samsung-cli tvstore sources --tv <ip> [name|id ...] [--json]
               apps2samsung-cli tvstore log --tv <ip> [-o <file>] [--json]

        Arms the Apps2Samsung TV-Store app on the TV: hands it the signing certificate this machine
        installs with, so the TV signs and installs catalog apps on its own from then on, with no PC
        or phone in the loop. TV-Store has to be on the TV already (install its .wgt like any
        package); the certificate is made here first, with the Samsung sign-in, when none covers the
        TV yet, at the level the desktop app's certificate setting picks (--partner: Partner). As in the
        desktop app, the TV gets whichever certificate on this machine covers it, Public first.

        On the TV, Developer Mode's Host PC IP must be the TV's own address or 127.0.0.1 (TV-Store
        0.3.14 or newer), or its sdbd refuses the connection TV-Store makes to it. With 127.0.0.1 this
        machine reaches the TV through TV-Store's relay (port 26201), once it is turned on there.

        tvstore status is the setup check the apps' TV-Store section shows, read off the TV without
        changing anything: whether TV-Store is on it (the app list over the developer connection, else
        the TV's REST API) and its version, and what the Host PC IP in Developer Mode means for it
        (127.0.0.1, the TV itself, this machine, or another device). Whether TV-Store holds the
        certificate only shows once it is armed. Exit 0 whenever the TV could be asked; "ready" in the
        JSON is false while a line blocks TV-Store.

        tvstore sources hands the signed repositories of `sources` (all, or those named) to TV-Store;
        the TV asks the person at it before adding each. Unsigned sources never go to the TV.

        tvstore log saves TV-Store's own log (this run and the previous one) for a bug report, from
        http://<ip>:8077/log.txt, as tvstore_<ip>_<time>.log in the current folder or to -o
        <file>. TV-Store has to be open on the TV; Developer Mode is not needed.
        """;

    private const string Unlisted = """
        usage: apps2samsung-cli unlisted --tv <ip> [--remove <appId> --yes] [--json]

        A TV keeps two lists of apps. Its own app list is what Smart Hub, `installed` and the
        Installed page show. The platform underneath keeps another, and an app can be in that one
        alone: it opens by id and takes room, and no screen of the TV offers to remove it. This
        prints those apps, with their size and place where the TV tells. The TV's own software
        (org.tizen, com.samsung and the like) is left out and is never removed from here.

        --remove <appId> asks the TV to remove one of them, by its app id and then by its package
        id, and reads the platform's list again: the app counts as removed when that list no
        longer has it. Without --yes the command says what it would remove and stops. The TV may
        refuse; the answer it gave is printed.

        Both go through the Apps2Samsung Debug agent, a small app on the TV, installed or replaced
        as `leftovers` does (Developer Mode and a developer connection from this machine). The same
        as the desktop and phone apps' TV toolbox, "Not in the TV's list" and Uninstall.
        """;

    private const string InstallerProbe = """
        usage: apps2samsung-cli installer-probe --tv <ip> [--json]

        Samsung TVs run an app service of their own on the TV (127.0.0.1:9013), the one the TV's
        store installs through. Its app list is asked with a type that reads as a mask of sixteen
        bits. This reads that list once with every type and once per bit, and prints one line per
        read: how many apps came back, a few of their ids and the app types the answer names. The
        bit that brings back the native apps is the type a .tpk would be installed under; when no
        bit does, that installer does not know native apps.

        Nothing is installed, launched or changed. The reads go through the Apps2Samsung Debug
        agent, a small app on the TV, installed or replaced as `leftovers` does (Developer Mode and
        a developer connection from this machine). The same as the desktop and phone apps' TV
        toolbox, "Probe the TV's installer".
        """;

    private const string Leftovers = """
        usage: apps2samsung-cli leftovers --tv <ip> [--json]
               apps2samsung-cli leftovers --tv <ip> --clear [--json]
               apps2samsung-cli leftovers --tv <ip> --delete <file> [--json]

        Every package that gets installed is first copied to a staging folder on the TV and left
        there afterwards; the TV's own clean-up does nothing on retail firmware. This lists that
        folder: name, size, date, and whether a file is a package. --clear deletes every package and
        keeps any other file; --delete takes one file by name, package or not. Installed apps are
        never touched. The same card as the desktop and phone apps' TV toolbox, "Install leftovers".

        The folder is read by the Apps2Samsung Debug agent, a small app on the TV (needs Developer
        Mode and a developer connection from this machine, as an install does). The agent is
        installed like any package when the TV lacks it, or replaced when it is older than the one
        this build carries: the first time, that takes the signing certificate, so a Samsung sign-in
        in the browser when none covers the TV yet. It is stopped again when the command ends.
        """;

    private const string Apk = """
        usage: apps2samsung-cli apk <file.apk> [split.apk ...] [--json]
               apps2samsung-cli apk <code> [--json]

        Checks an Android app and says what it is: its name, package, version, the Android versions
        it is for, the processors of its native code, and who signed it. Then whether anything in it
        stands in the way of running on a TV through the TizenForge Android runtime.

        The signature is verified first, the way Android 12 does (schemes v3, v2 and v1), so what is
        shown is the developer's file and not a changed copy. The fingerprint is the SHA-256 of the
        signing certificate: compare it with the one the developer publishes.

        An app that ships in parts needs all of them: the base APK and its split APKs, in any order.

        A code is a Downloader code, the short number of the Downloader app by AFTVnews. It is looked
        up at aftv.news, which names a web address, and the file there is downloaded and checked like
        any other. A code says nothing about the file behind it, and many lead to a web page and not
        to an APK. The download is deleted afterwards.

        Nothing is sent to a TV: installing an APK is not in this version yet.
        """;

    private const string Icons = """
        usage: apps2samsung-cli icons [--json]
               apps2samsung-cli icons set <app|file.wgt> <image.png> [--from <source>]
               apps2samsung-cli icons reset <app>

        Your own launcher icon for an app, the same choice the desktop app keeps under Settings >
        App icons (shared through its settings.json). `icons` lists the icons that are set.

        `icons set` takes a catalog app by name, as `install` does, or a .wgt file of your own, and a
        PNG image. The image is copied into the data folder, so the original can go. From then on
        every `install`, `update` and `sign` of that app writes it into the package before signing,
        whichever variant or version is installed.

        An app that is on the TV already keeps its icon until it is installed again:
          apps2samsung-cli install <app> --tv <ip>

        `icons reset <app>` goes back to the app's own icon, again from the next install on.

        Only .wgt web apps: a native .tpk app's icon cannot be swapped. The TV shows the image as it
        is, so give it the shape of the app's own icon. A title set in the desktop app is applied
        here too.
        """;

    private const string Plugins = """
        usage: apps2samsung-cli plugins [--json]
               apps2samsung-cli plugins on <id> [--yes]
               apps2samsung-cli plugins off <id>
               apps2samsung-cli plugins add <https address of a plugin file>
               apps2samsung-cli plugins remove <id>
               apps2samsung-cli tvstore plugins --tv <ip> [id ...]

        A plugin gives one catalog category a space of its own, in its maker's words and colours.
        The maker keeps one JSON file at an address of their own; nothing about any one plugin is
        built into Apps2Samsung. The list and the switches are the desktop app's (Settings >
        Plugins, shared through its settings.json).

        A plugin of the catalog is on until you turn it off. Off leaves its apps out of `catalog`.
        A plugin you add by its address is off until you turn it on, and `plugins on` asks for
        --yes: nobody at Apps2Samsung has looked at it. Turned off, an added plugin changes nothing.

        A plugin may bring code of its own. That code never runs here: only on the TV, in TV-Store,
        in a closed frame. `tvstore plugins` hands the plugins you added to TV-Store by their
        address; the TV shows what each is and asks the person at it before adding it. The catalog's
        plugins need no sending: TV-Store reads the same catalog.
        """;

    private const string Sources = """
        usage: apps2samsung-cli sources [--json]
               apps2samsung-cli sources add <link> [--name <name>] [--category <id>] [--partner]
               apps2samsung-cli sources add <https://…/repository.json.signed> [--fingerprint <key>] [--yes]
               apps2samsung-cli sources remove <link|name>

        Your own sources, the same list the desktop app keeps under Settings > Installing > Your
        sources (shared through its settings.json). `catalog` lists their apps next to the community
        ones, marked (own source), and reads them again on every run, so a developer's new release
        shows up without waiting for tizen-community-packages.

        A link is one of:
          github.com/owner/repo  (or owner/repo)      the newest release with a .wgt or .tpk
          a release page (…/releases/tag/<tag>)       that one release
          https://host/path/App.wgt  (or .tpk)        the file itself, dated by its Last-Modified header
          https://host/path/apps.json                 a feed: every provider in it, so one link publishes a
                                                      set of apps; the file has the shape of the installer's
                                                      own third-party-apps.json ({ "providers": [ { "id",
                                                      "url" (a GitHub releases API URL), "displayName",
                                                      "category", "certLevel", "buildInfo": { "description" } } ] }),
                                                      or is a bare array of such providers

          https://host/path/repository.json.signed   a signed repository: a developer's own list of apps,
                                                      signed with their key (the format is docs/repositories.md
                                                      in tizen-community-packages)

          apps2samsung://source?url=<https link>      a source link from a website (issue #1066): adds the
                                                      link it carries, with the same checks

        Signed repositories: `add` shows the repository's name, domain, maintainer and its key's
        fingerprint and asks whether to trust that key (or takes --fingerprint <key>, that key and no
        other, or --yes). From then on every catalog load checks the repository against that stored
        key. A valid signature means the apps come from that publisher, not that Apps2Samsung checked
        them. When the publisher's key changes, its apps are left out until you run `sources add` with
        the same link again and approve the new key; when the repository cannot be verified, its apps
        are listed from the last verified copy but cannot be installed. A file from a repository is
        installed only when its bytes match the digest the repository signed. Apps are labelled with
        their source; an installed app is updated only from the source it came from. The other kinds
        of link are labelled Unverified.

        --name is what the catalog lists it under (default: the repository or file name); --category is
        a category id from the community catalog (media, iptv, ..., other; default other); --partner marks an app that needs the
        Partner certificate. `remove` takes the link as typed, the link in another spelling, or the name.
        For a single run without storing anything, pass --source <link> to `catalog` or `install`.
        """;

    private const string Connection = """
        usage: apps2samsung-cli connection [--json]

        Checks whether the addresses the catalog, the update check and the downloads go to answer from
        this device: apps2samsung.com, github.com, api.github.com and raw.githubusercontent.com. Each
        one is looked up and a TLS connection on port 443 is opened over IPv4 and over IPv6, with six
        seconds for each. "has no address" means the name has none of that kind: github.com and
        api.github.com have no IPv6 address.

        The result also goes into the session log. Exit code 0 when everything needed answers.
        """;

    private const string Logs = """
        usage: apps2samsung-cli logs [show] [--json]

        Every command writes a session log: each step, warning and error it printed, every SDB command
        with its result and the TV's own install output. The last 20 runs are kept, in the cli/logs
        folder of the data directory (~/.config/Apps2Samsung/cli/logs on Linux and in Termux).

          logs                         the folder and the newest logs
          logs show                    print the newest log, the run before this one: `logs show > a2s.log`
                                       makes a file to attach to a GitHub issue

        In the menu, "Session log" shows the log the menu is writing right now.
        """;

    private const string Login = """
        usage: apps2samsung-cli login
               apps2samsung-cli logout

        Signs in to GitHub, for the one thing GitHub only hands to a signed-in user: the build of a
        pull request (`install <owner>/<name>#<n>`, issue #1192). login prints a short code and the
        address github.com/login/device; you sign in there in a browser, on this device or another,
        and enter the code. No password passes through this tool. GitHub asks you to allow read and
        write on public repositories: it hands out build files for nothing less and has no
        read-only form of it. This tool only downloads builds with it. The sign-in is kept in the
        settings file the desktop app uses (its Settings > Advanced shows it), so the two share
        it. logout forgets it; github.com > Settings > Applications takes the permission back.

        --github-token <token> and GITHUB_TOKEN still work and take precedence for one run; a
        classic token needs the public_repo scope for a build download.
        """;

    private const string SelfUpdate = """
        usage: apps2samsung-cli self-update [--check] [--channel stable|beta] [--json]

        Downloads the newest release of the CLI for this platform and puts it over this copy, in the
        folder it runs from. The next start runs the new version. Nothing else in that folder is touched.

          self-update                  update when a newer release exists
          self-update --check          only say whether one exists (JSON: updateAvailable)
          --channel stable|beta        which releases count, remembered from then on. It is the desktop
                                       app's "Include beta updates" setting, so the two follow the same.

        Without a choice, a beta build follows the betas and a stable build the stable releases. A beta
        is built again under the same version; self-update notices that by the build's commit.
        A copy in a folder this user cannot write to (installed by a package) is left alone.
        In the menu: "Update Apps2Samsung" in the list of TVs.
        """;

    public const string Scan = """
        usage: apps2samsung-cli scan [--virtual] [--json]

        Looks for Samsung TVs on this machine's network and prints each one with what stands in the way
        of an install, if anything. --virtual includes VPN and virtual adapters; the scan tries that by
        itself when nothing turns up.
        A TV that is missing: check that it is on and on the same network. `tv <ip>` asks one address
        directly.
        """;

    public const string Installed = """
        usage: apps2samsung-cli installed --tv <ip> [--prune] [--json]

        The apps on the TV: name, version and app id, and whether the catalog has a newer version.
        The app id is what `uninstall` and `launch` take.

        --prune also forgets what this machine wrote down (which file of an app this TV got) about
        apps that are no longer on the TV: removed on the TV itself, or by another tool. `uninstall`
        clears its own. Only this TV's records go; the JSON lists them as "pruned".

        Reading a TV also writes its catalog apps down, as the desktop app does: the saved list is
        shared with it, and a copy goes to Documents/Apps2Samsung/TV backups as a file `tv restore`
        reads whenever the apps changed (the last 5 per TV are kept, no typed values in it).
        """;

    public const string Uninstall = """
        usage: apps2samsung-cli uninstall <appId> --tv <ip> [--yes] [--json]     (alias: remove)

        Removes an app from the TV. <appId> is the id `installed --tv <ip>` prints, not the catalog name.
        An id that is not on the TV is reported as such and still exits 0, so a script that only wants
        the app gone can run it twice. Whether the app is gone is read off the TV's app list afterwards.
        What this machine wrote down about the app on this TV (which of its files it got) is cleared too.

        An app the TV lists as one of its own (not removable in `installed`) stops with exit code 3
        unless --yes is given. The TV may refuse to remove it, and its answer is then printed. If it
        does remove it, the app has to come from the TV's own Apps store again.
        """;

    public const string Launch = """
        usage: apps2samsung-cli launch <appId> --tv <ip> [--json]     (alias: open)

        Starts an installed app on the TV. <appId> is the id `installed --tv <ip>` prints.
        """;

    public const string Menu = """
        usage: apps2samsung-cli menu [options]

        The same commands from lists: pick a TV, then install, update, remove, sign or look at what is
        on it. Runs when the CLI is started without a command on a terminal. Every choice shows the
        command line it runs, for a script. Options given here (--data-dir, --adult, --source ...)
        carry through to those commands. ctrl+c leaves the menu.
        """;

    public static string For(string command) => command switch
    {
        "scan" => Scan,
        "installed" => Installed,
        "uninstall" or "remove" => Uninstall,
        "launch" or "open" => Launch,
        "menu" => Menu,
        "catalog" or "search" or "apps" => Catalog,
        "sources" or "source" => Sources,
        "plugins" or "plugin" => Plugins,
        "icons" or "icon" => Icons,
        "apk" => Apk,
        "tv" => Tv,
        "install" => Install,
        "update" or "upgrade" => Update,
        "sign" => Sign,
        "cert" or "certificate" => Cert,
        "tvstore" or "tv-store" => TvStore,
        "leftovers" or "staging" => Leftovers,
        "installer-probe" or "probe-installer" => InstallerProbe,
        "unlisted" => Unlisted,
        "logs" or "log" => Logs,
        "connection" => Connection,
        "self-update" or "selfupdate" => SelfUpdate,
        "login" or "logout" => Login,
        _ => Usage,
    };
}
