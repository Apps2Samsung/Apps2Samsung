using Apps2Samsung.Helpers.Core;
using System.Reflection;
using Apps2Samsung.Agent;
using Apps2Samsung.Catalog;
using Apps2Samsung.Design;
using Apps2Samsung.Models;
using Apps2Samsung.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// The menu (#975): what <c>apps2samsung-cli</c> opens when it is started without arguments on a
/// terminal, and the <c>menu</c> verb. It scans, lists the TVs, and from there it is arrow keys:
/// pick a TV, pick an app, answer what the app asks, confirm, watch the install. Every action is one
/// of the verbs: the menu builds the command line, prints it ("The same as: …") so it can go into
/// a script, and runs it through <see cref="Dispatch.RunLineAsync"/>. Nothing happens here that
/// the verbs cannot do, and nothing runs without being shown first.
/// <para>
/// Every screen starts clean (<see cref="Screen"/>): the terminal is cleared and the header
/// redrawn, so a phone shows one thing at a time instead of the whole session. What a command
/// printed stays until a key is pressed (<see cref="PauseAsync"/>), and so does a warning, so a
/// redraw never takes away something that was not read yet.
/// </para>
/// </summary>
public static class MenuCommand
{
    public static Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        if (!s.Out.Rich)
            return Task.FromResult(s.Out.Fail("the menu needs a terminal (and no --json or --plain): run it from a terminal window, or `apps2samsung-cli --help` lists the commands", Output.Usage));
        return new Menu(s, ct).RunAsync();
    }
}

internal sealed class Menu
{
    private sealed record Item(string Label, object? Tag = null);
    private sealed record Tv(TvState State, NetworkDevice Device);

    private readonly CliServices _s;
    private readonly CancellationToken _ct;
    private readonly IAnsiConsole _con;
    private readonly List<Tv> _tvs = new();
    private readonly bool _unicode;
    // The update check, started with the menu and never waited for: the TV list only names a newer
    // version when the answer is in by the time it is drawn.
    private Task<SelfUpdateCommand.State?> _update = Task.FromResult<SelfUpdateCommand.State?>(null);

    public Menu(CliServices s, CancellationToken ct)
    {
        _s = s;
        _ct = ct;
        _con = s.Out.Terminal!;
        _unicode = s.Out.Unicode;
    }

    private string A(string text) => $"[{Views.AccentHex}]{text}[/]";
    private bool Narrow => _s.Out.Width < Views.NarrowWidth;
    /// <summary>A menu entry: the action in the accent colour with what it does beside it; the action alone on a phone, where the line has no room.</summary>
    private Item Act(string action, string description, object tag) => new(Narrow ? A(action) : $"{A(action.PadRight(22))}{M(description)}", tag);
    private string M(string text) => $"[{Views.MutedHex}]{text}[/]";
    /// <summary>A choice cut to the terminal's width (#975): the prompt's "> " and the column's padding take the rest.</summary>
    private string Fit(string label) => Views.Fit(label, _s.Out.Width - 4, _unicode);
    private string Dot => _unicode ? "·" : "-";
    private static string E(string? text) => Views.Esc(text);

    public async Task<int> RunAsync()
    {
        // Whether the TV list is already on screen: after a scan it is, after a TV's menu it is not.
        var listed = false;
        _update = CheckForUpdateQuietlyAsync();

        // --tv on the command line: straight into that TV's menu, no scan.
        if (!string.IsNullOrWhiteSpace(_s.Options.Tv))
        {
            Screen();
            var given = await AddAddressAsync(_s.Options.Tv);
            if (given is not null)
                await TvMenuAsync(given);
            else
                await PauseAsync();
        }
        else
        {
            await ScanAsync();
            listed = true;
        }

        while (true)
        {
            var tv = await PickTvAsync(listed);
            listed = false;
            if (tv is null)
                return Output.Ok;
            await TvMenuAsync(tv);
        }
    }

    /// <summary>A clean screen: the terminal cleared, the header redrawn. Every screen of the menu starts here.</summary>
    private void Screen()
    {
        _s.Out.Clear();
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        version = Apps2Samsung.Diagnostics.BuildInfo.WithMarker(version.Split('+')[0]);
        Show(new Markup($"[bold]Apps2Samsung[/] {M(E(version))}"));
        // 13 May: one line saying how old the app is. Only here, so plain and piped output never changes.
        if (Birthday.AgeToday() is { } age)
            Show(new Markup(A(E(string.Format(_s.Strings.GetString("lblBirthdayCli"), age)))));
        Show(new Markup(M($"{(_unicode ? "↑↓" : "up/down")} move {Dot} enter choose {Dot} ctrl+c quit")));
        _con.WriteLine();
    }

    // ---- the TVs ----

    private async Task ScanAsync()
    {
        Screen();
        _s.Out.Progress("Scanning the network for Samsung TVs…");
        var found = await TizenDeveloperInfo.ScanAsync(_s.Network, _ct, _s.Options.Virtual);
        if (found.Count == 0 && !_s.Options.Virtual)
        {
            _s.Out.Progress("Nothing found; scanning again with VPN and virtual adapters included…");
            found = await TizenDeveloperInfo.ScanAsync(_s.Network, _ct, virtualScan: true);
        }
        _tvs.Clear();
        var localIps = LocalIp.All(_s);
        foreach (var d in found.OrderBy(d => d.IpAddress, StringComparer.Ordinal))
            _tvs.Add(new Tv(TvState.From(d, LocalIp.Of(_s, d.IpAddress, localIps), localIps), d));
        ShowTvs();
    }

    private async Task<Tv?> AddAddressAsync(string ip)
    {
        _s.Out.Progress($"Checking {ip}…");
        var device = await _s.Network.ValidateManualTizenAddress(ip, _ct);
        if (device is null)
        {
            _s.Out.Warn($"No Samsung TV answers at {ip} (nothing on port 8001 or 26101). Is the TV on and on this network?");
            _s.Out.Idle(Glyph.Failed);
            return null;
        }
        device = await TizenDeveloperInfo.ReadAsync(device, _ct);
        var localIps = LocalIp.All(_s);
        var tv = new Tv(TvState.From(device, LocalIp.Of(_s, device.IpAddress, localIps), localIps), device);
        _tvs.RemoveAll(t => t.State.Ip == tv.State.Ip);
        _tvs.Add(tv);
        _tvs.Sort((a, b) => string.CompareOrdinal(a.State.Ip, b.State.Ip));
        _s.Out.Idle();
        return tv;
    }

    private void ShowTvs()
    {
        var none = new[]
        {
            "No Samsung TV found on this network.",
            "A TV must be on, on the same network, and answer on port 8001. \"Another address\" below checks one directly.",
        };
        var addresses = _tvs.Select(t => t.State.LocalIp).Distinct().ToList();
        Show(Views.Tvs(_tvs.Select(t => t.State).ToList(), addresses.Count == 1 ? addresses[0] : null, none, _unicode));
    }

    /// <summary>The TV list and its choices; <paramref name="listed"/> when the cards are on screen already (a scan just drew them).</summary>
    private async Task<Tv?> PickTvAsync(bool listed = false)
    {
        if (!listed)
        {
            Screen();
            ShowTvs();
        }
        var items = new List<Item>();
        foreach (var tv in _tvs)
            items.Add(new Item(TvLabel(tv), tv));
        items.Add(new Item($"{A("+")} Another address{Ellipsis}", "address"));
        items.Add(new Item($"{A("↻".Length == 1 && _unicode ? "↻" : "*")} Scan again", "scan"));
        items.Add(new Item(M("App icons"), "icons"));
        items.Add(new Item(M("Session log"), "log"));
        items.Add(new Item(_update.IsCompletedSuccessfully && _update.Result is { Available: true } newer
            ? $"{A("Update Apps2Samsung")}  {M(E(newer.Rebuilt ? "a newer build of " + newer.Latest : newer.Latest + " is available"))}"
            : M("Update Apps2Samsung"), "update"));
        items.Add(new Item(M("Quit"), "quit"));

        while (true)
        {
            var pick = await SelectAsync(M("TVs on this network"), items);
            switch (pick.Tag)
            {
                case Tv tv:
                    return tv;
                case "address":
                {
                    var ip = await AskAsync("The TV's IP address:", allowEmpty: true);
                    if (string.IsNullOrWhiteSpace(ip))
                        break;
                    var added = await AddAddressAsync(ip.Trim());
                    if (added is not null)
                        return added;
                    break;
                }
                case "scan":
                    await ScanAsync();
                    return await PickTvAsync(listed: true);
                case "icons":
                    await AppIconsAsync();
                    return await PickTvAsync();
                case "log":
                    await SessionLogAsync();
                    return await PickTvAsync();
                case "update":
                    // Updated: this copy is the old one, so the menu ends here.
                    if (await SelfUpdateAsync())
                        return null;
                    return await PickTvAsync();
                default:
                    return null;
            }
        }
    }

    private string TvLabel(Tv tv)
    {
        var st = tv.State;
        var led = st.Ready ? Views.OkHex : Views.WarnHex;
        var who = (st.Name ?? st.Model ?? "").Replace("[TV] ", "", StringComparison.Ordinal);
        var status = st.Ready ? $"[{Views.OkHex}]ready[/]" : $"[{Views.WarnHex}]not ready[/]";
        // On a phone the LED carries the status; the word would wrap the line.
        return Narrow
            ? $"[{led}]{(_unicode ? "●" : "*")}[/] [bold]{E(st.Ip)}[/]  {E(who)}"
            : $"[{led}]{(_unicode ? "●" : "*")}[/] [bold]{E(st.Ip)}[/]  {E(who)}  {status}";
    }

    // ---- one TV ----

    private async Task TvMenuAsync(Tv tv)
    {
        while (true)
        {
            Screen();
            Show(Views.TvCard(tv.State, _unicode));
            var ip = tv.State.Ip;
            var cert = Certificates.Describe(Certificates.Level(_s));
            var certNote = cert.Exists && cert.Usable ? $"{cert.Level} {Dot} valid to {cert.ValidUntil} {Dot} covers {cert.Duids.Count} TV{(cert.Duids.Count == 1 ? "" : "s")}" : "none yet; the first install signs in to Samsung";
            var items = new List<Item>
            {
                Act("Install an app", "from the catalog, or a .wgt/.tpk file", "install"),
                Act("Installed apps", "with updates from the catalog", "installed"),
                Act("Certificate", E(certNote), "cert"),
                Act("TV-Store", "setup check, arm, send sources, its log", "tvstore"),
                Act("Save or restore", "this TV's app list as a file, to install it all again", "profile"),
                Act("Install leftovers", "packages left in the TV's staging folder", "leftovers"),
                Act("Developer Mode", tv.State.Ready ? "ready; the guide for this TV" : "the guide for this TV", "devmode"),
                Act("Session log", "what this session did, for a bug report", "log"),
                new(M($"{(_unicode ? "←" : "<-")} Back to the TVs"), "back"),
            };
            var pick = await SelectAsync(M("This TV"), items);
            switch (pick.Tag)
            {
                case "install": await InstallAsync(tv); break;
                case "installed": await InstalledAsync(tv); break;
                case "cert": await CertificateAsync(tv); break;
                case "tvstore": await TvStoreAsync(tv); break;
                case "profile": await TvProfileAsync(tv); break;
                case "devmode":
                    tv = await DeveloperModeAsync(tv);
                    break;
                case "leftovers": await LeftoversAsync(tv); break;
                case "log": await SessionLogAsync(); break;
                default: return;
            }
        }
    }

    // ---- this CLI's own update ----

    private async Task<SelfUpdateCommand.State?> CheckForUpdateQuietlyAsync()
    {
        try
        {
            var state = await SelfUpdateCommand.CheckAsync(_s, _ct);
            return state.Error is null ? state : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The CLI's own update (#975): the check, then Update and which releases to follow. True when it updated.</summary>
    private async Task<bool> SelfUpdateAsync()
    {
        while (true)
        {
            Screen();
            _con.MarkupLine("[bold]Update Apps2Samsung[/]");
            _s.Out.Progress($"Checking for a newer version{Ellipsis}");
            var state = await SelfUpdateCommand.CheckAsync(_s, _ct);
            _update = Task.FromResult<SelfUpdateCommand.State?>(state.Error is null ? state : null);
            if (state.Error is not null)
            {
                _s.Out.Warn(state.Error);
                _s.Out.Idle(Glyph.Failed);
                await PauseAsync();
                return false;
            }
            _s.Out.Idle();
            foreach (var line in SelfUpdateCommand.Describe(state).Take(1))
                _con.MarkupLine(E(line));
            ShowLine(new[] { "self-update", "--check" });
            _con.WriteLine();

            var items = new List<Item>();
            if (state.Available)
                items.Add(Act("Update now", $"to {E(state.Latest)}: download it and replace this copy", "update"));
            items.Add(state.Beta
                ? Act("Stable releases only", "stop following the beta builds", "stable")
                : Act("Beta builds too", "follow the beta builds as well", "beta"));
            items.Add(new(M($"{(_unicode ? "←" : "<-")} Back to the TVs"), "back"));

            var pick = await SelectAsync(M(state.Beta ? "Following stable and beta releases" : "Following stable releases"), items);
            switch (pick.Tag)
            {
                case "update":
                {
                    var line = new[] { "self-update" };
                    ShowLine(line);
                    _con.WriteLine();
                    var code = await Dispatch.RunLineAsync(line.Concat(_s.Options.Passthrough).ToList(), _ct, _s.Sdb);
                    _con.WriteLine();
                    if (code != Output.Ok)
                    {
                        await PauseAsync();
                        break;
                    }
                    _con.Markup(M("any key to quit; start apps2samsung-cli again for the new version "));
                    await _con.Input.ReadKeyAsync(true, _ct);
                    _con.WriteLine();
                    return true;
                }
                case "stable" or "beta":
                    // Saved by the command; the next round of this screen checks again with it.
                    await RunAsync("self-update", "--check", "--channel", (string)pick.Tag);
                    break;
                default:
                    return false;
            }
        }
    }

    // ---- the session log ----

    /// <summary>Where this session's log is (#975), its last lines, and how to get it off the device.</summary>
    private async Task SessionLogAsync()
    {
        Screen();
        var path = CliLog.Current;
        if (path is null)
        {
            _s.Out.Warn($"this session has no log: {CliLog.Folder} could not be written");
            await PauseAsync();
            return;
        }
        _con.MarkupLine($"[bold]This session's log[/]");
        _con.MarkupLine(A(E(path)));
        _con.WriteLine();
        foreach (var line in Tail(path, Math.Clamp(_s.Out.Height - 12, 5, 20)))
            _con.MarkupLine(M(E(line)));
        _con.WriteLine();
        _con.MarkupLine(E(CliLog.ShareHint(path)));
        _con.MarkupLine(M($"Earlier sessions: apps2samsung-cli logs {Dot} the last {CliLog.Keep} are kept"));
        _con.WriteLine();
        await PauseAsync();
    }

    /// <summary>The last lines of a file the log listener still has open.</summary>
    private static IReadOnlyList<string> Tail(string path, int count)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                lines.Enqueue(line);
                if (lines.Count > count)
                    lines.Dequeue();
            }
            return lines.ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new[] { $"(could not read it: {ex.Message})" };
        }
    }

    // ---- TV-Store ----

    /// <summary>
    /// TV-Store on this TV (#1041), as the apps' TV-Store section: the setup check on top (read off the
    /// TV, nothing changed there), then Arm, Send sources and the log. The check runs again after
    /// each action, since arming or a changed Host PC IP is what it reports on.
    /// </summary>
    private async Task TvStoreAsync(Tv tv)
    {
        var ip = tv.State.Ip;
        while (true)
        {
            Screen();
            Show(Views.TvCard(tv.State, _unicode));

            _s.Out.Progress($"Checking TV-Store on {ip}{Ellipsis}");
            TvStoreCommand.CheckResult? check = null;
            try
            {
                check = await TvStoreCommand.ReadCheckAsync(_s, ip, _ct);
                _s.Out.Idle();
                Show(Views.TvStoreCheck(check.Lines.Select(l => (l.Level, l.Text)).ToList(), check.Note, _unicode));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _s.Out.Warn($"TV-Store could not be checked: {E(ex.Message)}");
                _s.Out.Idle(Glyph.Failed);
            }
            ShowLine(new[] { "tvstore", "status", "--tv", ip });
            _con.WriteLine();

            var items = new List<Item>
            {
                Act("Arm TV-Store", "hand it the signing certificate", "arm"),
                Act("Send sources", "your signed repositories; the TV asks for each", "sources"),
                Act("TV-Store log", "save TV-Store's own log for a bug report", "log"),
                Act("Check again", "read the TV once more", "check"),
                new(M($"{(_unicode ? "←" : "<-")} Back"), "back"),
            };
            var pick = await SelectAsync(M("TV-Store"), items);
            switch (pick.Tag)
            {
                case "arm":
                    if (await ConfirmAsync($"Hand the signing certificate to TV-Store on {E(ip)}? TV-Store must be installed and open on the TV."))
                        await RunAsync("tvstore", "--tv", ip);
                    break;
                case "sources": await RunAsync("tvstore", "sources", "--tv", ip); break;
                case "log": await RunAsync("tvstore", "log", "--tv", ip); break;
                case "check": break;
                default: return;
            }
        }
    }

    // ---- the TV's app list as a file (#1069) ----

    /// <summary>
    /// Save this TV's apps to a file, or install a saved list again: `tv save` and `tv restore`, with
    /// the file asked for here. Both commands print what they did, so this only asks and runs.
    /// </summary>
    private async Task TvProfileAsync(Tv tv)
    {
        var ip = tv.State.Ip;
        while (true)
        {
            Screen();
            Show(Views.TvCard(tv.State, _unicode));
            var items = new List<Item>
            {
                Act("Save the app list", "the apps on this TV that came from the catalog", "save"),
                Act("Restore from a file", "install a saved list on this TV; what is there is skipped", "restore"),
                new(M($"{(_unicode ? "←" : "<-")} Back"), "back"),
            };
            var pick = await SelectAsync(M("Save or restore"), items);
            switch (pick.Tag)
            {
                case "save":
                {
                    var file = (await AskAsync("File to write:", allowEmpty: true, defaultValue: $"tv-{ip}.a2stv")).Trim();
                    if (file.Length == 0)
                        break;
                    var args = new List<string> { "tv", "save", file, "--tv", ip };
                    if (await ConfirmAsync("Include the settings you typed for apps (server addresses, API keys)? Anyone with the file can read them.", defaultValue: false))
                        args.Add("--with-settings");
                    if (File.Exists(file))
                    {
                        if (!await ConfirmAsync($"{E(file)} exists already. Write over it?", defaultValue: false))
                            break;
                        args.Add("--yes");
                    }
                    await RunAsync(args.ToArray());
                    break;
                }
                case "restore":
                {
                    var file = (await AskAsync("File to restore from:", allowEmpty: true)).Trim();
                    if (file.Length == 0)
                        break;
                    if (await ConfirmAsync($"Install the apps of {E(file)} that are not on {E(ip)} yet?"))
                        await RunAsync("tv", "restore", file, "--tv", ip);
                    break;
                }
                default: return;
            }
        }
    }

    // ---- leftovers ----

    /// <summary>
    /// The toolbox's Install leftovers card (#681): the TV's staging folder as the debug agent lists
    /// it, then Clear or one file. The agent is attached ONCE and stays attached through the choice and
    /// the confirm, and the delete runs on it, as the desktop and mobile toolbox do (#975). Each choice
    /// still prints the `leftovers` line that does the same from a script, but the menu does not run
    /// that line: a fresh run stopped the agent after the listing and launched it again for the delete,
    /// and a 2020 TV refused every connection in between, so the agent "closed straight away" on the
    /// TV and the delete never happened.
    /// </summary>
    private async Task LeftoversAsync(Tv tv)
    {
        var ip = tv.State.Ip;
        Screen();
        Show(Views.TvCard(tv.State, _unicode));

        DebugAgentClient agent;
        try
        {
            agent = await LeftoversCommand.AttachAsync(_s, ip, _ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _s.Out.Warn(ex switch
            {
                DebugAgentInstallException install => _s.Strings.GetString(install.Key),
                LeftoversCommand.TvUnreachableException => $"{E(ip)} did not list its apps ({E(ex.Message)}): Developer Mode on, Host PC IP this {(OperatingSystem.IsAndroid() ? "phone" : "machine")}'s address, then restart the TV",
                _ => $"the staging folder could not be read: {E(ex.Message)}",
            });
            _s.Out.Idle(Glyph.Failed);
            await PauseAsync();
            return;
        }

        // Disposing stops the agent on the TV; that happens when the user is done here, not before.
        await using (agent)
        {
            if (!agent.SupportsStaging)
            {
                _s.Out.Warn($"the debug agent on the TV is v{agent.AgentVersion}; reading the staging folder needs v{DebugAgentClient.StagingSince} or later");
                _s.Out.Idle(Glyph.Failed);
                await PauseAsync();
                return;
            }

            List<LeftoversCommand.Row> rows;
            string summary;
            try
            {
                var listing = await LeftoversCommand.ListAsync(_s, agent, _ct);
                rows = listing.Files.Select(LeftoversCommand.ToRow).ToList();
                summary = LeftoversCommand.Summary(_s, listing);
                foreach (var e in listing.Errors)
                    _s.Out.Warn(e);
                System.Diagnostics.Trace.WriteLine($"[cli] leftovers on {ip}: {summary} ({string.Join(", ", rows.Select(r => r.Name))})");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _s.Out.Warn($"the staging folder could not be read: {E(ex.Message)}");
                _s.Out.Idle(Glyph.Failed);
                await PauseAsync();
                return;
            }
            _s.Out.Idle();
            Show(Views.Leftovers(rows, summary, ip, _s.Out.Width, _unicode));
            ShowLine(new[] { "leftovers", "--tv", ip });
            if (rows.Count == 0)
            {
                await PauseAsync();
                return;
            }

            var packages = rows.Count(r => r.IsPackage);
            var items = new List<Item>();
            if (packages > 0)
                items.Add(Act("Clear", $"delete the {packages} package{(packages == 1 ? "" : "s")}, keep the rest", "clear"));
            items.Add(Act($"Delete one file{Ellipsis}", "package or not", "delete"));
            items.Add(new Item(M($"{(_unicode ? "←" : "<-")} Back"), "back"));
            var pick = await SelectAsync(M($"Leftovers on {E(ip)}"), items);
            switch (pick.Tag)
            {
                case "clear":
                {
                    var args = new[] { "leftovers", "--tv", ip, "--clear" };
                    ShowLine(args);
                    if (await ConfirmAsync($"Delete the {packages} package{(packages == 1 ? "" : "s")} from the staging folder on {E(ip)}? Installed apps are not touched."))
                        await RunOnAgentAsync(agent, ip, args, clear: true, deleteFile: null);
                    return;
                }
                case "delete":
                {
                    var choices = rows.Select(r => new Item($"{E(r.Name)}  {M(E(InstalledApp.FormatSize(r.Size)))}", r)).ToList();
                    choices.Add(new Item(M($"{(_unicode ? "←" : "<-")} Back"), "back"));
                    if ((await SelectAsync(M("Which file"), choices)).Tag is not LeftoversCommand.Row file)
                        return;
                    var args = new[] { "leftovers", "--tv", ip, "--delete", file.Name };
                    ShowLine(args);
                    if (await ConfirmAsync($"Delete {E(file.Name)} from the TV?", defaultValue: false))
                        await RunOnAgentAsync(agent, ip, args, clear: false, deleteFile: file.Name);
                    return;
                }
                default:
                    return;
            }
        }
    }

    /// <summary>
    /// Runs the clear or the one-file delete on the agent the listing came from, with the same output
    /// and the same failure answer as the `leftovers` line it stands for, then waits for a key.
    /// </summary>
    private async Task RunOnAgentAsync(DebugAgentClient agent, string ip, IReadOnlyList<string> args, bool clear, string? deleteFile)
    {
        _s.Out.Idle();
        _con.WriteLine();
        System.Diagnostics.Trace.WriteLine($"[cli] > {string.Join(' ', args)} (menu, on the attached agent)");
        try
        {
            await LeftoversCommand.RunOnAgentAsync(_s, agent, ip, clear, deleteFile, _ct);
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // What Dispatch.RunLineAsync makes of a command that throws.
            _s.Out.Fail(ex.Message);
        }
        _con.WriteLine();
        await PauseAsync();
    }

    // ---- app icons ----

    /// <summary>The user's own launcher icons (#975): the list, then one to set or to take away. No TV involved.</summary>
    private async Task AppIconsAsync()
    {
        while (true)
        {
            Screen();
            _con.MarkupLine("[bold]App icons[/]");
            _con.MarkupLine(M("Your own launcher icon for an app, written into the package at every install of it."));
            _con.WriteLine();
            await Dispatch.RunLineAsync(new[] { "icons" }.Concat(_s.Options.Passthrough).ToList(), _ct, _s.Sdb);
            _con.WriteLine();
            var set = IconsCommand.Load(_s.Desktop.CustomAppIconsJson).Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            var items = new List<Item> { Act("Set an icon", "a PNG for a catalog app or a .wgt file", "set") };
            if (set.Count > 0)
                items.Add(Act("Reset an icon", "back to the app's own", "reset"));
            items.Add(new Item(M($"{(_unicode ? "←" : "<-")} Back"), "back"));
            var pick = await SelectAsync(M("App icons"), items);
            if (pick.Tag is "set")
            {
                var app = await AskAsync($"The app's catalog name, or a .wgt file{M(" (empty goes back)")}:", allowEmpty: true);
                if (string.IsNullOrWhiteSpace(app))
                    continue;
                var image = await AskAsync($"The path of the PNG image{M(" (empty goes back)")}:", allowEmpty: true);
                if (string.IsNullOrWhiteSpace(image))
                    continue;
                await RunAsync("icons", "set", app.Trim().Trim('"', '\''), image.Trim().Trim('"', '\''));
            }
            else if (pick.Tag is "reset")
            {
                var rows = set.Select(k => new Item(E(k), k)).ToList();
                rows.Add(new Item(M($"{(_unicode ? "←" : "<-")} Back"), "back"));
                var which = await SelectAsync(M("Reset which app's icon"), rows);
                if (which.Tag is "back")
                    continue;
                await RunAsync("icons", "reset", (string)which.Tag!);
            }
            else
                return;
        }
    }

    // ---- install ----

    private async Task InstallAsync(Tv tv)
    {
        var ip = tv.State.Ip;
        Screen();
        _s.Out.Progress("Loading the app catalog…");
        CatalogLoader.Catalog catalog;
        try { catalog = await _s.Catalog.LoadAsync(false, _ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _s.Out.Warn($"the catalog could not be loaded: {ex.Message}");
            _s.Out.Idle(Glyph.Failed);
            await PauseAsync();
            return;
        }
        if (catalog.FailedProviders > 0)
            _s.Out.Warn($"{catalog.FailedProviders} source(s) could not be read; their apps are missing from this list");
        _s.Out.Idle();

        var apps = Apps2Samsung.Plugins.StorePlugins.Visible(CommunityAppList.Visible(catalog.Entries, _s.Options.Adult), await PluginsCommand.HiddenAsync(_s, _ct))
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // The picker filters as you type; the labels are plain text so the search sees what is on screen.
        var file = new Item("A .wgt or .tpk file on this device…", "file");
        var choices = new List<Item> { file };
        choices.AddRange(apps.Select(r =>
        {
            var e = CatalogCommand.ToEntry(r);
            var parts = new List<string> { e.Name };
            var version = e.Files.FirstOrDefault(f => f.Default)?.Version ?? e.Files.FirstOrDefault()?.Version ?? e.Tag;
            if (version is not null) parts.Add(version.StartsWith('v') ? version : $"v{version}");
            parts.Add(e.Category);
            if (e.Downloads is { } n) parts.Add($"{n:N0} {(_unicode ? "↓" : "downloads")}");
            if (e.From != "Official") parts.Add(e.From);
            if (e.RequiresPartner) parts.Add("partner");
            if (e.Root) parts.Add("root");
            if (e.SelfUpdating) parts.Add("self-updating");
            if (e.ClosedSource) parts.Add("closed source");
            if (e.Paid) parts.Add("paid");
            else if (e.Freemium) parts.Add("freemium");
            return new Item(E(string.Join("  ", parts)), r);
        }));
        choices.Add(new Item(M($"{(_unicode ? "←" : "<-")} Back"), "back"));

        var prompt = new SelectionPrompt<Item>()
            .Title($"{M("Install on")} [bold]{E(ip)}[/] {E(tv.State.Name)}")
            .UseConverter(i => Fit(i.Label))
            .PageSize(Math.Clamp(_s.Out.Height - 8, 5, 16))
            .MoreChoicesText(M("(more below)"))
            .HighlightStyle(new Style(decoration: Decoration.Bold))
            .EnableSearch()
            .SearchPlaceholderText(M("type to search"))
            .WrapAround()
            .AddChoices(choices);
        var pick = await prompt.ShowAsync(_con, _ct);

        var args = new List<string> { "install" };
        string what;
        if (pick.Tag is "back")
            return;
        if (pick.Tag is "file")
        {
            var path = await AskAsync("The path of the .wgt or .tpk file:", allowEmpty: true);
            if (string.IsNullOrWhiteSpace(path))
                return;
            path = path.Trim().Trim('"', '\'');
            if (!File.Exists(path) || !(path.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tpk", StringComparison.OrdinalIgnoreCase)))
            {
                _s.Out.Warn($"{path} is not a .wgt or .tpk file that exists.");
                await PauseAsync();
                return;
            }
            args.Add(Path.GetFullPath(path));
            what = Path.GetFileName(path);
        }
        else
        {
            var release = (GitHubRelease)pick.Tag!;
            var entry = CatalogCommand.ToEntry(release);
            Show(Views.Catalog(new[] { entry }, _s.Out.Width, _unicode));
            args.Add(release.Name);
            // The source the pick came from, when it is not the official catalog (#1018): another
            // source may offer an app of the same name.
            if (release.Source.Kind != CatalogSourceKind.Official)
                args.AddRange(new[] { "--from", SourcesCommand.FromValue(release.Source) });
            what = release.Name;

            // Which file, when there is a choice; then the values the file asks for.
            var chosen = entry.Files.FirstOrDefault(f => f.Default) ?? entry.Files.FirstOrDefault();
            if (entry.Files.Count > 1)
            {
                // The file names go when a row would not fit the terminal: the variant says which file,
                // and the Tizen version at the end is what the choice turns on.
                List<Item> FileRows(bool withFile) => entry.Files.Select(f =>
                {
                    var label = f.Variant ?? Path.GetFileNameWithoutExtension(f.File);
                    var file = withFile && f.Variant is not null ? $"  {M(E(f.File))}" : "";
                    var rest = $"{(f.Version is not null ? $"  v{E(f.Version)}" : "")}{(f.Tizen is not null ? $"  {M($"Tizen {E(f.Tizen)}+")}" : "")}{(f.Default ? $"  {M("(default)")}" : "")}";
                    return new Item($"{E(label)}{file}{rest}", f);
                }).ToList();
                var files = FileRows(withFile: true);
                if (files.Any(i => Views.Cells(Markup.Remove(i.Label)) > _s.Out.Width - 4))
                    files = FileRows(withFile: false);
                // A way back from here too (#1128): after a wrong app the only exit was ctrl+c.
                files.Add(new Item(M($"{(_unicode ? "←" : "<-")} Back"), "back"));
                var picked = await SelectAsync(M("Which file"), files);
                if (picked.Tag is "back")
                    return;
                chosen = (CatalogCommand.FileInfo)picked.Tag!;
                if (!chosen.Default)
                    args.AddRange(new[] { "--file", chosen.Variant ?? Path.GetFileNameWithoutExtension(chosen.File) });
            }
            if (chosen?.Settings is { Count: > 0 } settings)
            {
                _con.MarkupLine(M($"{E(release.Name)} asks for a few values before it installs."));
                foreach (var st in settings)
                {
                    // A required value left empty is the way back (#1128): there was none short of ctrl+c.
                    var value = await AskAsync($"{E(st.Label)}{M(st.Required ? " (empty goes back)" : " (optional)")}:", allowEmpty: true, defaultValue: st.Default, hint: st.HelpUrl);
                    if (st.Required && string.IsNullOrWhiteSpace(value))
                        return;
                    if (!string.IsNullOrWhiteSpace(value))
                        args.AddRange(new[] { "--set", $"{st.Key}={value.Trim()}" });
                }
            }
            // #1016: said, not asked; the root confirmation below stays as it is.
            if (release.IsSelfUpdating)
                _con.MarkupLine(M(E(CatalogCommand.Entry.SelfUpdatingNote)));
            if (release.IsRoot)
            {
                _con.MarkupLine($"[{Views.WarnHex}]{E(release.Name)} gains root on the TV and runs a background service from boot.[/] Afterwards Developer Mode's Host PC IP has to be 127.0.0.1, and this device then reaches the TV only through TV-Store's relay.");
                if (!await ConfirmAsync("Install it anyway?", defaultValue: false))
                    return;
                args.Add("--allow-root");
            }
        }

        args.AddRange(new[] { "--tv", ip });
        if (await ConfirmAsync("Open the app on the TV afterwards?"))
            args.Add("--launch");
        if (!tv.State.Ready)
        {
            _con.MarkupLine($"[{Views.WarnHex}]This TV is not ready: {E(tv.State.NotReadyReason)}[/]");
            if (!await ConfirmAsync("Try the install anyway?", defaultValue: false))
                return;
            args.Add("--yes");
        }
        ShowLine(args);
        if (await ConfirmAsync($"Install {E(what)} on {E(ip)}?"))
            await RunAsync(args.ToArray());
    }

    // ---- installed ----

    private async Task InstalledAsync(Tv tv)
    {
        var ip = tv.State.Ip;
        Screen();
        List<InstalledCommand.Row> rows;
        try { rows = await InstalledCommand.ReadAsync(_s, ip, _ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _s.Out.Warn($"the TV did not list its apps: {ex.Message}");
            _s.Out.Idle(Glyph.Failed);
            await PauseAsync();
            return;
        }
        _s.Out.Idle();
        Show(Views.InstalledApps(rows, ip, _s.Out.Width, _unicode));
        ShowLine(new[] { "installed", "--tv", ip });
        if (rows.Count == 0)
        {
            await PauseAsync();
            return;
        }

        while (true)
        {
            var items = new List<Item>();
            foreach (var r in rows.Where(r => r.State == "update-available"))
                items.Add(new Item($"{A("Update")} {E(r.Title)}{(r.CatalogVariant is null ? "" : $" {M(E(r.CatalogVariant))}")} {M($"v{E(r.Version ?? "?")} {(_unicode ? "→" : "->")} v{E(r.CatalogVersion ?? "?")}")}", ("update", r)));
            // An app under another catalog file's package id (#1276): back under its own, the old copy removed.
            foreach (var r in rows.Where(r => r.OwnAppId is not null && r.CatalogApp is not null))
                items.Add(new Item($"{A("Move")} {E(r.Title)} {M("to its own package id")}", ("move", r)));
            items.Add(new Item($"{A("Open an app on the TV")}{Ellipsis}", "launch"));
            items.Add(new Item($"{A("Remove an app")}{Ellipsis}", "remove"));
            items.Add(new Item(M($"{(_unicode ? "←" : "<-")} Back"), "back"));
            var pick = await SelectAsync(M($"Installed on {E(ip)}"), items);
            switch (pick.Tag)
            {
                case ("update", InstalledCommand.Row r):
                {
                    // The same file this TV got last time, when the app has several (#975).
                    var args = InstalledCommand.InstallArgs(r, ip).ToArray();
                    ShowLine(args);
                    if (await ConfirmAsync($"Update {E(r.Title)}{(r.CatalogVariant is null ? "" : $" ({E(r.CatalogVariant)})")} to v{E(r.CatalogVersion ?? "?")}?"))
                        await RunAsync(args);
                    return;
                }
                case ("move", InstalledCommand.Row r):
                {
                    var args = new[] { "update", r.CatalogApp!, "--tv", ip, "--move-to-own-id", "--yes" };
                    ShowLine(args);
                    _con.MarkupLine($"[{Views.WarnHex}]{E($"{r.Title} is installed again under its own package id ({Apps2Samsung.Install.OwnIdMove.PackageOf(r.OwnAppId)}) and the old copy is removed. The TV keeps an app's data with its package id, so it starts empty: you sign in and set it up again on the TV.")}[/]");
                    if (await ConfirmAsync($"Move {E(r.Title)} and erase its data on the TV?", defaultValue: false))
                        await RunAsync(args);
                    return;
                }
                case "launch":
                {
                    var app = await PickAppAsync(rows, "Which app");
                    if (app is null) break;
                    // One line of result; the list stays and the choices come back under it.
                    await RunInlineAsync("launch", app.AppId, "--tv", ip);
                    break;
                }
                case "remove":
                {
                    // The TV's own apps are in the list too (#1175), after the ones it calls
                    // removable, and asked about with a warning of their own.
                    var app = await PickAppAsync(rows.OrderByDescending(r => r.Removable).ToList(), "Which app to remove");
                    if (app is null) break;
                    var args = new List<string> { "uninstall", app.AppId, "--tv", ip };
                    if (!app.Removable)
                    {
                        foreach (var line in UninstallCommand.BuiltInQuestion(_s.Strings.GetString, app.Title, app.AppId))
                            _con.MarkupLine($"[{Views.WarnHex}]{E(line)}[/]");
                        args.Add("--yes");
                    }
                    ShowLine(args.ToArray());
                    if (await ConfirmAsync(app.Removable
                            ? $"Remove {E(app.Title)} from the TV? Its data on the TV goes with it."
                            : $"Ask the TV to remove {E(app.Title)}?", defaultValue: false))
                        await RunAsync(args.ToArray());
                    return;
                }
                default:
                    return;
            }
        }
    }

    private async Task<InstalledCommand.Row?> PickAppAsync(IReadOnlyList<InstalledCommand.Row> rows, string title)
    {
        if (rows.Count == 0)
        {
            _con.MarkupLine(M("Nothing to choose from."));
            return null;
        }
        var items = rows.Select(r => new Item($"{E(r.Title)}{(r.Version is null ? "" : $" {M($"v{E(r.Version)}")}")}  {M(E(r.AppId))}", r)).ToList();
        items.Add(new Item(M($"{(_unicode ? "←" : "<-")} Back"), "back"));
        var pick = await SelectAsync(M(title), items);
        return pick.Tag as InstalledCommand.Row;
    }

    // ---- certificate ----

    private async Task CertificateAsync(Tv tv)
    {
        var ip = tv.State.Ip;
        Screen();
        await RunInlineAsync("cert", "--tv", ip);
        var items = new List<Item>
        {
            Act("Prepare it now", "the Samsung sign-in, before the first install", "prepare"),
            Act($"Export it to a file{Ellipsis}", "for the desktop app or the phone", "export"),
            new(M($"{(_unicode ? "←" : "<-")} Back"), "back"),
        };
        var pick = await SelectAsync(M("Certificate"), items);
        switch (pick.Tag)
        {
            case "prepare":
                await RunAsync("cert", "--tv", ip, "--prepare");
                break;
            case "export":
            {
                var path = await AskAsync("Write the certificate to:", allowEmpty: true, defaultValue: Path.Combine(Environment.CurrentDirectory, "apps2samsung-certificate.zip"));
                if (!string.IsNullOrWhiteSpace(path))
                    await RunAsync("cert", "--export", path.Trim());
                break;
            }
        }
    }

    // ---- Developer Mode ----

    private async Task<Tv> DeveloperModeAsync(Tv tv)
    {
        while (true)
        {
            Screen();
            var problem = Enum.TryParse<DevModeProblem>(tv.State.Problem, out var p) ? p : DevModeProblem.None;
            Show(Guide(tv, problem));
            var items = new List<Item>
            {
                Act("Check the TV again", "after a step on the TV", "again"),
                new(M($"{(_unicode ? "←" : "<-")} Back"), "back"),
            };
            var pick = await SelectAsync(M("Developer Mode"), items);
            if (pick.Tag is not "again")
                return tv;
            var fresh = await AddAddressAsync(tv.State.Ip);
            if (fresh is null)
                await PauseAsync();
            else
                tv = fresh;
        }
    }

    private IRenderable Guide(Tv tv, DevModeProblem problem)
    {
        string L(string key) => _s.Strings.GetString(key);
        var localIp = tv.State.LocalIp;
        var rows = new List<IRenderable>
        {
            new Markup($"[bold]{E(L(DevModeGuide.TitleKey(problem)))}[/]"),
            new Markup($"[{(problem == DevModeProblem.None ? Views.OkHex : Views.WarnHex)}]{E(DevModeGuide.Status(problem, tv.Device, localIp, L))}[/]"),
            new Text(""),
        };
        foreach (var step in DevModeGuide.Steps(problem))
        {
            var number = step.Needed ? A(step.Number.ToString()) : M(step.Number.ToString());
            var title = E(L(step.TitleKey)) + (step.ShowsLocalIp && localIp is not null ? $": [bold]{E(localIp)}[/]" : "");
            rows.Add(new Markup(step.Needed ? $"  {number}  {title}" : $"  {number}  {M(title)}"));
            rows.Add(new Padder(new Markup(M(E(L(step.HintKey)))), new Padding(5, 0, 0, 0)));
        }
        if (problem == DevModeProblem.None)
            rows.Add(new Markup(M("  Nothing to do on the TV.")));
        return Views.Card(new Rows(rows), $"[bold]{E(tv.State.Ip)}[/] {E(tv.State.Name)}", Views.DimHex, _unicode);
    }

    // ---- the pieces ----

    private string Ellipsis => _unicode ? "…" : "...";

    private void Show(IRenderable renderable) => _s.Out.Show(renderable);

    /// <summary>The command line that does what was just chosen, so it can go into a script.</summary>
    private void ShowLine(IReadOnlyList<string> args)
    {
        _s.Out.Idle();
        _con.MarkupLine($"{M("The same as:")} {A("apps2samsung-cli " + E(Shell.Join(args.Concat(CliOptions.WithoutSecrets(_s.Options.Passthrough)).ToList())))}");
    }

    /// <summary>Runs a command and leaves what it printed on screen until a key is pressed; the next screen clears it.</summary>
    private async Task RunAsync(params string[] args)
    {
        await RunInlineAsync(args);
        await PauseAsync();
    }

    /// <summary>Runs a command whose output is the top of the screen that follows (the certificate, an app opened), so the choices come right under it.</summary>
    private async Task RunInlineAsync(params string[] args)
    {
        _s.Out.Idle();
        var line = args.Concat(_s.Options.Passthrough).ToList();
        if (args[0] is not ("install" or "uninstall" or "leftovers"))
            ShowLine(args);
        _con.WriteLine();
        await Dispatch.RunLineAsync(line, _ct, _s.Sdb);
        _con.WriteLine();
    }

    /// <summary>Waits for a key, so a result or a warning is read before the next screen clears it. Ctrl+C quits here as everywhere.</summary>
    private async Task PauseAsync()
    {
        _s.Out.Idle();
        _con.Markup(M("any key to go back "));
        await _con.Input.ReadKeyAsync(true, _ct);
        _ct.ThrowIfCancellationRequested();
        _con.WriteLine();
    }

    private async Task<Item> SelectAsync(string title, IReadOnlyList<Item> items)
    {
        _s.Out.Idle();
        var prompt = new SelectionPrompt<Item>()
            .Title(title)
            .UseConverter(i => Fit(i.Label))
            .PageSize(Math.Clamp(_s.Out.Height - 6, 4, 14))
            .MoreChoicesText(M("(more below)"))
            .HighlightStyle(new Style(decoration: Decoration.Bold))
            .WrapAround()
            .AddChoices(items);
        return await prompt.ShowAsync(_con, _ct);
    }

    private async Task<bool> ConfirmAsync(string markup, bool defaultValue = true)
    {
        _s.Out.Idle();
        var prompt = new ConfirmationPrompt(markup) { DefaultValue = defaultValue };
        return await prompt.ShowAsync(_con, _ct);
    }

    private async Task<string> AskAsync(string markup, bool allowEmpty, string? defaultValue = null, string? hint = null)
    {
        _s.Out.Idle();
        if (hint is not null)
            _con.MarkupLine(M($"see {E(hint)}"));
        var prompt = new TextPrompt<string>(markup).PromptStyle(new Style(decoration: Decoration.Bold));
        if (allowEmpty)
            prompt.AllowEmpty();
        if (defaultValue is not null)
            prompt.DefaultValue(defaultValue);
        return await prompt.ShowAsync(_con, _ct);
    }
}

/// <summary>Quoting for the command line the menu shows: enough for a copy into bash, PowerShell or Termux.</summary>
internal static class Shell
{
    public static string Join(IReadOnlyList<string> args) => string.Join(" ", args.Select(Quote));

    public static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.All(c => char.IsLetterOrDigit(c) || "-_./:=@+,%".Contains(c)))
            return arg;
        return "\"" + arg.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
