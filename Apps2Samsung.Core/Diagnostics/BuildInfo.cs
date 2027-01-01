namespace Apps2Samsung.Diagnostics
{
    /// <summary>
    /// Which build this is, for a beta: the commit it was built from and that commit's date (#1295).
    /// Every beta carries the same version (v3.3.3-beta) under one rolling tag, so the version alone
    /// cannot tell one beta from the one before it.
    /// <para>
    /// Both values are empty in the repository. The Beta Pre-Release workflow fills them in its build
    /// tree (<c>.github/scripts/stamp-beta-version.py</c>), next to the "-beta" suffix; nothing is
    /// committed. A stable or local build has no marker: its version is unique already.
    /// </para>
    /// Display only: the update check never sees the marker.
    /// </summary>
    public static class BuildInfo
    {
        /// <summary>The short commit, "02cb67e"; empty outside a beta build.</summary>
        public static readonly string Commit = "";

        /// <summary>The commit's date, "2026-12-29"; empty outside a beta build.</summary>
        public static readonly string Date = "";

        /// <summary>"02cb67e, 2026-12-29", or empty when this build was not stamped.</summary>
        public static string Marker => Format(Commit, Date);

        /// <summary>The version with the marker behind it, "v3.3.3-beta (02cb67e, 2026-12-29)"; the version alone without one.</summary>
        public static string WithMarker(string version) => WithMarker(version, Marker);

        public static string WithMarker(string version, string marker) =>
            string.IsNullOrEmpty(marker) ? version : $"{version} ({marker})";

        public static string Format(string? commit, string? date)
        {
            commit = commit?.Trim() ?? "";
            date = date?.Trim() ?? "";
            if (commit.Length == 0)
                return "";
            return date.Length == 0 ? commit : $"{commit}, {date}";
        }
    }
}
