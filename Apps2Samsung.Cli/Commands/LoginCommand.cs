using Apps2Samsung.Catalog;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// `login` and `logout` (#1192): Sign in with GitHub through the device flow, for the downloads
/// GitHub only hands to a signed-in user (the build of a pull request). The token is kept in the
/// settings file the desktop app uses, in the field its Settings > Advanced shows.
/// </summary>
public static class LoginCommand
{
    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        var flow = new GitHubDeviceFlow(s.Http);
        if (!flow.IsConfigured)
            return s.Out.Fail("Sign in with GitHub is not in this version yet. Pass a token of your own account with --github-token <token>, or set GITHUB_TOKEN.", Output.Usage);

        var code = await flow.StartAsync(ct);
        if (code is null)
            return s.Out.Fail("GitHub could not be reached for a sign-in. Check the connection, or pass --github-token <token>.");

        s.Out.Notice("GitHub will ask to allow read and write on public repositories: it hands out build files for nothing less. This tool only downloads builds with it.");
        // The code is the one thing the user needs: on stderr-free plain output too, never only in JSON.
        s.Out.Notice($"Open {code.VerificationUri} in a browser, sign in to GitHub and enter this code:");
        s.Out.Notice($"    {code.UserCode}");
        s.Out.Progress($"Waiting for GitHub (the code is valid for {(int)code.ExpiresIn.TotalMinutes} minutes, ctrl+c stops)…");

        var result = await flow.WaitAsync(code, ct);
        switch (result.Status)
        {
            case GitHubSignInStatus.Ok:
                try { s.Desktop.GitHubToken = result.Token!; }
                catch (InvalidOperationException ex) { return s.Out.Fail($"Signed in, but the token could not be kept: {ex.Message}"); }
                return s.Out.Result(new { ok = true, signedIn = true }, new[] { "Signed in to GitHub. `install <pull request>` now downloads its build; `logout` forgets the sign-in." });
            case GitHubSignInStatus.Denied:
                return s.Out.Fail("The sign-in was cancelled on GitHub. Nothing was stored.", Output.Stopped);
            case GitHubSignInStatus.Expired:
                return s.Out.Fail("The code ran out before it was entered. Run `login` again for a new one.", Output.Stopped);
            default:
                return s.Out.Fail($"The sign-in did not finish{(result.Error is null ? "" : $": {result.Error}")}.");
        }
    }

    public static Task<int> LogoutAsync(CliServices s)
    {
        try
        {
            var had = s.Desktop.GitHubToken.Length > 0;
            if (had)
                s.Desktop.GitHubToken = string.Empty;
            return Task.FromResult(s.Out.Result(new { ok = true, signedIn = false },
                new[] { had ? "The GitHub sign-in is forgotten here. The desktop app shares it, so it is gone there too." : "There was no GitHub sign-in to forget." }));
        }
        catch (InvalidOperationException ex)
        {
            return Task.FromResult(s.Out.Fail(ex.Message));
        }
    }
}
