using System.Net;
using System.Text;
using System.Web;

namespace Apps2Samsung.Cli.Tests;

/// <summary>
/// The terminal sign-in takes the callback of the attempt it started and no other
/// (GHSA-j94p-cg69-66rf): the state is made per attempt, so a callback carrying the old published
/// constant, or any guess, is turned away while the wait goes on.
/// </summary>
public sealed class BrowserSamsungLoginTests
{
    private const string OldPublishedState = "accountcheckdogeneratedstatetext";

    [Fact]
    public async Task Only_the_callback_with_this_attempts_state_signs_in()
    {
        var shown = new List<string>();
        var urlShown = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var login = new BrowserSamsungLogin(openBrowser: false, TimeSpan.FromSeconds(30), _ => { }, line =>
        {
            shown.Add(line);
            if (line.StartsWith("https://", StringComparison.Ordinal))
                urlShown.TrySetResult(line);
        });

        var signIn = login.LoginAsync();
        var first = await Task.WhenAny(signIn, urlShown.Task);
        if (first == signIn)
            await signIn;   // surfaces why the listener could not start
        var state = HttpUtility.ParseQueryString(new Uri(await urlShown.Task).Query)["state"]!;
        Assert.NotEqual(OldPublishedState, state);

        using var http = new HttpClient();
        var forged = await PostCallbackAsync(http, OldPublishedState, "forged-token", "forged-user");
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.False(signIn.IsCompleted);

        var genuine = await PostCallbackAsync(http, state, "real-token", "real-user");
        Assert.Equal(HttpStatusCode.OK, genuine.StatusCode);

        var auth = await signIn;
        Assert.Equal("real-token", auth.access_token);
        Assert.Equal("real-user", auth.userId);
    }

    private static Task<HttpResponseMessage> PostCallbackAsync(HttpClient http, string state, string token, string user)
    {
        var code = $"{{\"access_token\":\"{token}\",\"token_type\":\"bearer\",\"userId\":\"{user}\",\"inputEmailID\":\"someone@example.invalid\"}}";
        var body = $"state={Uri.EscapeDataString(state)}&code={Uri.EscapeDataString(code)}";
        return http.PostAsync("http://127.0.0.1:4794/signin/callback",
            new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded"));
    }
}
