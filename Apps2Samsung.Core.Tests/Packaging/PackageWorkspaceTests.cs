using System.IO.Compression;
using Apps2Samsung.Helpers.Core;

namespace Apps2Samsung.Tests.Packaging;

public class PackageWorkspaceTests
{
    private const string Original = "window.CONFIG = { token: \"\" };";

    /// <summary>A package whose entries carry the given timestamp, the way a build stamps them.</summary>
    private static string MakeWgt(DateTimeOffset stamped)
    {
        var dir = Path.Combine(Path.GetTempPath(), "a2s-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var wgt = Path.Combine(dir, "App.wgt");
        using var zip = ZipFile.Open(wgt, ZipArchiveMode.Create);
        foreach (var (name, text) in new[] { ("config.xml", "<widget/>"), ("shell-config.js", Original) })
        {
            var entry = zip.CreateEntry(name);
            entry.LastWriteTime = stamped;
            using var w = new StreamWriter(entry.Open());
            w.Write(text);
        }
        return wgt;
    }

    private static string Read(string wgt, string name)
    {
        using var zip = ZipFile.OpenRead(wgt);
        using var r = new StreamReader(zip.GetEntry(name)!.Open());
        return r.ReadToEnd();
    }

    // #1208: a build stamped on a UTC runner unpacks in the future west of UTC, so the file a
    // patcher just wrote was the oldest in the tree and the edit was thrown away.
    [Fact]
    public void An_edit_counts_when_the_package_is_stamped_in_the_future()
    {
        var wgt = MakeWgt(DateTimeOffset.Now.AddHours(8));

        using (var ws = PackageWorkspace.Extract(wgt))
        {
            File.WriteAllText(Path.Combine(ws.Root, "shell-config.js"), "window.CONFIG = { token: \"abc\" };");
            Assert.True(ws.HasChanges);
            Assert.True(ws.RepackIfChanged());
        }

        Assert.Contains("abc", Read(wgt, "shell-config.js"));
    }

    [Fact]
    public void An_untouched_package_is_left_as_downloaded()
    {
        var wgt = MakeWgt(DateTimeOffset.Now.AddDays(-30));
        var before = File.ReadAllBytes(wgt);

        using (var ws = PackageWorkspace.Extract(wgt))
        {
            Assert.False(ws.HasChanges);
            Assert.False(ws.RepackIfChanged());
        }

        Assert.Equal(before, File.ReadAllBytes(wgt));
    }

    [Fact]
    public void Writing_a_file_back_unchanged_is_not_a_change()
    {
        var wgt = MakeWgt(DateTimeOffset.Now.AddDays(-30));

        using var ws = PackageWorkspace.Extract(wgt);
        File.WriteAllText(Path.Combine(ws.Root, "shell-config.js"), Original);

        Assert.False(ws.HasChanges);
    }

    [Fact]
    public void Added_and_removed_files_count()
    {
        var wgt = MakeWgt(DateTimeOffset.Now.AddDays(-30));

        using (var ws = PackageWorkspace.Extract(wgt))
        {
            File.WriteAllText(Path.Combine(ws.Root, "extra.js"), "");
            Assert.True(ws.HasChanges);
        }

        using (var ws = PackageWorkspace.Extract(wgt))
        {
            File.Delete(Path.Combine(ws.Root, "config.xml"));
            Assert.True(ws.HasChanges);
        }
    }
}
