namespace Apps2Samsung.Cli.Tests;

/// <summary>`catalog --sort added` (#1226).</summary>
public sealed class CatalogSortOptionTests
{
    [Fact]
    public void Sort_takes_an_order()
    {
        var (o, error) = CliOptions.Parse(new[] { "catalog", "--sort", "added" });
        Assert.Null(error);
        Assert.Equal("added", o.Sort);
        Assert.False(o.Popular);
    }

    [Fact]
    public void Sort_needs_a_value()
    {
        var (_, error) = CliOptions.Parse(new[] { "catalog", "--sort" });
        Assert.NotNull(error);
    }

    [Fact]
    public void The_added_day_shows_only_when_asked_for()
    {
        var entry = new Commands.CatalogCommand.Entry("Fresh", "tools", "", false, false, false, false, null, null, null, null, null,
            new[] { new Commands.CatalogCommand.FileInfo("Fresh.wgt", null, "1.0.0", 1024, true, null) }, Added: "2026-12-01");

        foreach (var width in new[] { 60, 140 })
        {
            Assert.DoesNotContain("added 2026-12-01", Render(Views.Catalog(new[] { entry }, width, true), width));
            Assert.Contains("added 2026-12-01", Render(Views.Catalog(new[] { entry }, width, true, added: true), width));
        }
    }

    private static string Render(Spectre.Console.Rendering.IRenderable view, int width)
    {
        var writer = new StringWriter();
        var console = Spectre.Console.AnsiConsole.Create(new Spectre.Console.AnsiConsoleSettings
        {
            Ansi = Spectre.Console.AnsiSupport.No,
            ColorSystem = Spectre.Console.ColorSystemSupport.NoColors,
            Out = new Spectre.Console.AnsiConsoleOutput(writer),
        });
        console.Profile.Width = width;
        console.Write(view);
        return writer.ToString();
    }
}
