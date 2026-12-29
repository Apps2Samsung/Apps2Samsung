using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.Agent
{
    /// <summary>
    /// Asks the TV's own app service (127.0.0.1:9013, the one its store installs through) what it
    /// calls each kind of app, through the debug agent. The service's app list is asked with
    /// <c>type=65535</c>, sixteen bits on, so the type reads as a mask: the list is read once with
    /// every bit and once per bit, and the bit that brings back the native apps is the type a
    /// <c>.tpk</c> would be installed under, if the service knows native apps at all.
    /// <para>Reads only: nothing is installed, launched or changed on the TV.</para>
    /// </summary>
    public static class InstallerProbe
    {
        /// <summary>Every type at once: the first read, which also says whether the agent can reach the service.</summary>
        public const int AllTypes = 65535;

        /// <summary>One type bit at a time, 1 to 32768.</summary>
        public static readonly IReadOnlyList<int> Bits = Enumerable.Range(0, 16).Select(b => 1 << b).ToList();

        private static readonly Regex AppId = new("\"app_?id\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex AppType = new("\"app_?type\"\\s*:\\s*\"?([A-Za-z0-9_-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// The list under every type, then under each bit. When the first read gets no answer the
        /// agent cannot reach the service and the rest is not asked.
        /// </summary>
        /// <param name="progress">Called before each read with (reads done, reads in all).</param>
        public static async Task<IReadOnlyList<DebugAgentInstallerList>> RunAsync(
            DebugAgentClient agent, Action<int, int>? progress = null, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(agent);
            var total = Bits.Count + 1;
            var rows = new List<DebugAgentInstallerList>();
            progress?.Invoke(0, total);
            var all = await agent.InstallerAppsAsync(AllTypes, ct).ConfigureAwait(false);
            rows.Add(all);
            if (all.Error is not null)
                return rows;
            for (var i = 0; i < Bits.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke(i + 1, total);
                rows.Add(await agent.InstallerAppsAsync(Bits[i], ct).ConfigureAwait(false));
            }
            return rows;
        }

        /// <summary>The app ids a list names, in its order and each once.</summary>
        public static IReadOnlyList<string> AppIds(string? body) =>
            AppId.Matches(body ?? string.Empty).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();

        /// <summary>The app types a list names with how often, as "2 x12, 4 x3"; empty when it names none.</summary>
        public static string AppTypes(string? body) =>
            string.Join(", ", AppType.Matches(body ?? string.Empty)
                .GroupBy(m => m.Groups[1].Value, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Key} x{g.Count()}"));

        /// <summary>
        /// The report a person copies into an issue: one line per read, in plain English (it is read
        /// by whoever helps, like a log). <paramref name="platform"/> is the set it ran on, when known.
        /// </summary>
        public static string Report(IReadOnlyList<DebugAgentInstallerList> rows, DebugAgentPlatform? platform = null)
        {
            ArgumentNullException.ThrowIfNull(rows);
            var text = new StringBuilder();
            text.Append("The TV's installer (127.0.0.1:9013), its app list by type");
            if (platform is not null)
                text.Append(" on ").Append(platform.Model ?? "an unknown model").Append(", Tizen ").Append(platform.Tizen ?? "?").Append(", agent ").Append(platform.Agent);
            text.AppendLine();
            foreach (var row in rows)
                text.AppendLine(Line(row));
            if (rows.Count == 1 && rows[0].Error is not null)
                text.AppendLine("The agent could not reach the installer, so the list was not read per type.");
            return text.ToString().TrimEnd();
        }

        /// <summary>One read in one line: the answer's size, the apps and the app types it names.</summary>
        public static string Line(DebugAgentInstallerList row)
        {
            ArgumentNullException.ThrowIfNull(row);
            var label = row.Type == AllTypes ? "every type (65535)" : "type " + row.Type.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (row.Error is not null)
                return $"{label}: no answer: {row.Error}";
            var ids = AppIds(row.Body);
            var flat = Regex.Replace(row.Body, "\\s+", " ").Trim();
            var types = AppTypes(row.Body);
            var line = $"{label}: status {row.Status?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}, {flat.Length} characters, {ids.Count} apps";
            if (ids.Count > 0)
                line += " (" + string.Join(", ", ids.Take(6)) + (ids.Count > 6 ? ", ..." : string.Empty) + ")";
            line += ", app types in it: " + (types.Length > 0 ? types : "none named");
            if (ids.Count == 0)
                line += ", says: " + (flat.Length > 0 ? flat[..Math.Min(flat.Length, 160)] : "nothing");
            return line;
        }
    }
}
