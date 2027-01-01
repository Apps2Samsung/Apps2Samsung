using Apps2Samsung.Certificate;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Sdb;

namespace Apps2Samsung.Cli.Commands;

public static class CertCommand
{
    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        if (string.Equals(s.Options.Arguments.FirstOrDefault(), "backups", StringComparison.OrdinalIgnoreCase))
            return Backups(s);

        var ip = s.Options.Tv ?? s.Options.Arguments.FirstOrDefault();
        var level = Certificates.Level(s);

        if (s.Options.ExportPath is { } exportPath)
            return Export(s, exportPath);
        if (s.Options.ImportPath is { } importPath)
            return await ImportAsync(s, importPath, ip, ct);

        if (s.Options.Prepare && Certificates.UseTizen(s))
        {
            // A Tizen certificate (#988): made from the SDK files, no TV and no sign-in involved.
            var tizenLevel = Certificates.TizenLevel(s);
            var (_, tizen) = await Certificates.EnsureTizenAsync(s, tizenLevel);
            return s.Out.Result(
                new { ok = true, tizen = true, level = tizenLevel.ToString(), chain = tizen.Chain.ToString(), profile = Certificates.DescribeTizen(tizenLevel, tizen.Chain) },
                new[] { $"{tizen.ProfileName} is ready (no TV named in it: installs with --tizen-cert use it on any TV that accepts a Tizen certificate)." });
        }

        if (s.Options.Prepare)
        {
            var manual = s.Options.ManualDuids.Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (string.IsNullOrWhiteSpace(ip) && manual.Length == 0)
                return s.Out.Fail("--prepare needs --tv <ip>, or --duids <DUID,...> for a TV whose DUID you already know", Output.Usage);
            var (_, duid, raw) = string.IsNullOrWhiteSpace(ip)
                ? await Certificates.EnsureForDuidAsync(s, manual[0], level, ct)
                : await Certificates.EnsureAsync(s, ip, level, ct);
            return s.Out.Result(
                new { ok = true, tv = ip, duid, level = level.ToString(), profile = Certificates.Describe(level) },
                new[] { $"{raw.ProfileName} is ready and covers {(string.IsNullOrWhiteSpace(ip) ? $"DUID {duid}" : $"{ip} (DUID {duid})")}." });
        }

        string? tvDuid = null;
        if (!string.IsNullOrWhiteSpace(ip))
        {
            s.Out.Progress($"Reading the DUID of {ip}…");
            try { tvDuid = await TizenDuidReader.ReadAsync(s.Sdb, ip, progress: s.Out.Progress); }
            catch (Exception ex) { s.Out.Warn($"could not read the TV's DUID: {ex.Message}"); }
        }

        var profiles = new[] { Certificates.Describe(CertificatePrivilegeLevel.Public), Certificates.Describe(CertificatePrivilegeLevel.Partner) };
        // The Tizen profiles (#988) only when they exist: most machines have none.
        var tizenProfiles = Certificates.TizenProfiles().Select(p => Certificates.DescribeTizen(p.Level, p.Chain)).Where(p => p.Exists).ToList();
        var text = new List<string> { $"Certificate store: {CliPaths.CertificateStore}" };
        foreach (var p in profiles)
        {
            if (!p.Exists)
            {
                text.Add($"{p.Level}: none");
                continue;
            }
            var window = p.ValidFrom is null ? "unreadable" : $"valid {p.ValidFrom} to {p.ValidUntil}{(p.Usable ? "" : " (expired or unreadable)")}";
            text.Add($"{p.Level}: {window}, covers {p.Duids.Count} TV(s)");
            foreach (var d in p.Duids)
                text.Add($"    {d}{(tvDuid is not null && string.Equals(d, tvDuid, StringComparison.OrdinalIgnoreCase) ? $"  <- {ip}" : "")}");
        }
        foreach (var p in tizenProfiles)
        {
            var window = p.ValidFrom is null ? "unreadable" : $"valid {p.ValidFrom} to {p.ValidUntil}{(p.Usable ? "" : " (expired or unreadable)")}";
            text.Add($"{p.Level}: {window}, no TV named in it (Tizen certificate, --tizen-cert)");
        }
        if (CertificateBackups.Status() is { Profiles.Count: > 0 } backups)
        {
            var missing = backups.NotBackedUp.Count();
            if (!CertificateBackups.Automatic)
            {
                text.Add(missing == 0
                    ? $"Backups: automatic backups are off; every certificate is in an earlier one ({backups.DisplayLocation})."
                    : $"Backups: automatic backups are off and {missing} certificate(s) are in no backup.");
                // Off is a choice, but a certificate that exists nowhere else is still worth a line on every `cert` (#1280).
                if (missing > 0)
                    s.Out.Warn($"{missing} certificate(s) are in no automatic backup. Keep your own copy (cert --export <file>, or a backup of {CliPaths.DataDir}), " +
                        "or turn them back on: cert backups --auto on");
            }
            else
            {
                text.Add(missing == 0
                    ? $"Backups: every certificate is in one ({backups.DisplayLocation}). cert backups lists them."
                    : $"Backups: {missing} certificate(s) in no backup. Run: cert backups");
            }
        }
        if (tvDuid is not null)
        {
            var coveredBy = profiles.Where(p => p.Usable && p.Duids.Contains(tvDuid, StringComparer.OrdinalIgnoreCase)).Select(p => p.Level).ToList();
            text.Add(coveredBy.Count > 0
                ? $"{ip} (DUID {tvDuid}) is covered by: {string.Join(", ", coveredBy)}. Installs need no sign-in."
                : $"{ip} (DUID {tvDuid}) is not covered yet. The first install signs in to Samsung, or run: cert --tv {ip} --prepare");
        }
        return s.Out.Result(new { ok = true, store = CliPaths.CertificateStore, tv = ip, tvDuid, profiles, tizenProfiles }, text,
            rich: Views.Certificates(profiles, tvDuid, ip, CliPaths.CertificateStore, s.Out.Unicode));
    }

    // cert --export <file> [--partner]: the signing certificate on its own, for another head or
    // machine (#921). Every usable level, or the Partner one with --partner.
    private static int Export(CliServices s, string path)
    {
        try
        {
            var level = s.Options.Partner ? CertificatePrivilegeLevel.Partner : (CertificatePrivilegeLevel?)null;
            IReadOnlyList<CertificateArchiveProfile> exported;
            using (var stream = File.Create(path))
                exported = CertificateArchive.Export(stream, CliPaths.CertificateStore, level);

            return s.Out.Result(
                new { ok = true, file = Path.GetFullPath(path), profiles = exported.Select(Json) },
                exported.Select(Line).Prepend($"Exported to {Path.GetFullPath(path)}:"));
        }
        catch (CertificateArchiveException ex)
        {
            return s.Out.Fail(ex.Message);
        }
    }

    // cert --import <file> [--tv <ip>] [--yes]: preview first (what it holds, what it replaces, and
    // with --tv whether that TV is covered); replacing a certificate already here needs --yes.
    private static async Task<int> ImportAsync(CliServices s, string path, string? ip, CancellationToken ct)
    {
        if (!File.Exists(path))
            return s.Out.Fail($"{path} does not exist", Output.Usage);

        string? tvDuid = null;
        if (!string.IsNullOrWhiteSpace(ip))
        {
            s.Out.Progress($"Reading the DUID of {ip}…");
            try { tvDuid = await TizenDuidReader.ReadAsync(s.Sdb, ip, progress: s.Out.Progress); }
            catch (Exception ex) { s.Out.Warn($"could not read the TV's DUID: {ex.Message}"); }
        }

        CertificateArchivePreview preview;
        using (var stream = File.OpenRead(path))
            preview = CertificateArchive.Preview(stream, CliPaths.CertificateStore);

        if (preview.IsEmpty)
            return s.Out.Fail(s.Strings.GetString("certArchiveNoProfiles"));
        var text = CertificateArchive.Summarize(preview, tvDuid, s.Strings.GetString).Split('\n').ToList();

        if (preview.Rejected.Any())
            return s.Out.Fail(text[0], Output.Failed, new { profiles = preview.Profiles.Select(Json) });

        if (preview.Replaces.Count > 0 && !s.Options.Yes)
        {
            text.Add("Nothing was imported: add --yes to replace the certificate on this machine.");
            return s.Out.Result(new { ok = false, imported = false, profiles = preview.Profiles.Select(Json), replaces = preview.Replaces.Select(Json) }, text, Output.Stopped);
        }

        try
        {
            CertificateArchiveImportResult result;
            using (var stream = File.OpenRead(path))
                result = CertificateArchive.Import(stream, CliPaths.CertificateStore);

            try
            {
                s.Desktop.CertificatePreference = CertificateArchive.PreferenceAfterImport(s.Desktop.CertificatePreference, CliPaths.CertificateStore);
            }
            catch (InvalidOperationException ex)
            {
                s.Out.Warn(ex.Message);
            }

            text.Add($"Imported {result.FileCount} file(s) into {CliPaths.CertificateStore}.");
            if (tvDuid is not null)
                text.Add(preview.Covers(tvDuid)
                    ? $"{ip} is covered: installs need no sign-in."
                    : $"{ip} is not covered yet: the first install signs in to Samsung to extend it, or run: cert --tv {ip} --prepare");
            return s.Out.Result(new { ok = true, imported = true, files = result.FileCount, tv = ip, tvDuid, covered = tvDuid is not null && preview.Covers(tvDuid), profiles = result.Imported.Select(Json) }, text);
        }
        catch (CertificateArchiveException ex)
        {
            return s.Out.Fail(ex.Message);
        }
    }

    private static string Line(CertificateArchiveProfile p) =>
        $"  {p.Level?.ToString() ?? p.ProfileName}: {p.AccountEmail ?? p.AuthorSubject ?? "?"}, valid {p.NotBeforeUtc:yyyy-MM-dd} to {p.NotAfterUtc:yyyy-MM-dd}, covers {p.Duids.Count} TV(s)";

    private static object Json(CertificateArchiveProfile p) => new
    {
        level = p.Level?.ToString(),
        profile = p.ProfileName,
        account = p.AccountEmail,
        subject = p.AuthorSubject,
        state = p.State.ToString(),
        validFrom = p.NotBeforeUtc?.ToString("yyyy-MM-dd"),
        validUntil = p.NotAfterUtc?.ToString("yyyy-MM-dd"),
        duids = p.Duids,
    };

    // cert backups (#1068): the automatic backups, and one now when a certificate is in none.
    // cert backups --auto on|off (#1280): the switch for them, shared with the desktop app.
    private static int Backups(CliServices s)
    {
        if (s.Options.AutoBackup is { } auto)
        {
            try { s.Desktop.AutomaticCertificateBackups = auto; }
            catch (InvalidOperationException ex) { return s.Out.Fail(ex.Message); }
            CertificateBackups.Automatic = auto;
            // On again: what was made in the meantime is backed up now, not at the next certificate.
            CertificateBackups.Changed();
        }

        var status = CertificateBackups.Status();
        if (!CertificateBackups.Automatic)
        {
            var folder = status?.DisplayLocation;
            var off = new List<string> { "Automatic certificate backups are off: a new, renewed or imported certificate is not copied anywhere by itself." };
            foreach (var p in status?.Profiles ?? Array.Empty<CertificateBackupProfileStatus>())
                off.Add(p.BackedUpUtc is { } at
                    ? $"{p.Profile.ProfileName}: in the backup of {at.ToLocalTime():yyyy-MM-dd HH:mm}"
                    : $"{p.Profile.ProfileName}: NOT in a backup");
            off.Add("Keep your own copy (cert --export <file>), or turn them back on: cert backups --auto on");
            return s.Out.Result(
                new
                {
                    ok = true,
                    automatic = false,
                    folder,
                    latest = status?.Latest?.Location,
                    profiles = (status?.Profiles ?? Array.Empty<CertificateBackupProfileStatus>()).Select(p => new { name = p.Profile.ProfileName, backedUp = p.BackedUpUtc }),
                },
                off);
        }
        if (status is { AllBackedUp: false })
        {
            // The automatic one at startup failed or the file was deleted: try once more, and say why if not.
            try { CertificateBackups.BackUpNow(); }
            catch (Exception ex) { return s.Out.Fail($"could not write the backup to {status.DisplayLocation}: {ex.Message}", Output.Failed); }
            status = CertificateBackups.Status();
        }
        if (status is null || status.Profiles.Count == 0)
            return s.Out.Result(new { ok = true, automatic = true, folder = status?.DisplayLocation, profiles = Array.Empty<object>() },
                new[] { "No certificate on this machine yet. The first one is backed up as soon as it is made." });

        var text = new List<string> { $"Backups go to {status.DisplayLocation} (the last {CertificateBackups.Keep} are kept)." };
        foreach (var p in status.Profiles)
            text.Add(p.BackedUpUtc is { } at
                ? $"{p.Profile.ProfileName}: backed up {at.ToLocalTime():yyyy-MM-dd HH:mm}"
                : $"{p.Profile.ProfileName}: NOT in a backup{(status.LastError is { } e ? $" ({e})" : "")}");
        if (status.Latest is { } latest)
            text.Add($"Newest: {latest.Location}");
        return s.Out.Result(
            new
            {
                ok = status.AllBackedUp,
                automatic = true,
                folder = status.DisplayLocation,
                latest = status.Latest?.Location,
                profiles = status.Profiles.Select(p => new { name = p.Profile.ProfileName, backedUp = p.BackedUpUtc }),
                error = status.LastError,
            },
            text);
    }
}
