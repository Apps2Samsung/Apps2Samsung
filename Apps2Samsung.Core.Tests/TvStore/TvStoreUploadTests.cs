using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Apps2Samsung.TvStore;

namespace Apps2Samsung.Core.Tests.TvStore;

public sealed class TvStoreUploadTests : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly int _port;
    private readonly string _file = Path.Combine(Path.GetTempPath(), "a2s-upload-" + Guid.NewGuid().ToString("N") + ".wgt");
    private byte[] _received = Array.Empty<byte>();
    private string _path = "";

    public TvStoreUploadTests()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        _listener.Start();
        File.WriteAllBytes(_file, Encoding.UTF8.GetBytes("PK fake package"));
    }

    public void Dispose()
    {
        _listener.Close();
        File.Delete(_file);
    }

    private static string Hex(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    /// <summary>Answers the next request with <paramref name="status"/> and <paramref name="json"/> (null: the body's real hash).</summary>
    private Task Serve(int status, Func<byte[], string> json) => Task.Run(async () =>
    {
        var ctx = await _listener.GetContextAsync();
        _path = ctx.Request.Url!.PathAndQuery;
        using var ms = new MemoryStream();
        await ctx.Request.InputStream.CopyToAsync(ms);
        _received = ms.ToArray();
        var reply = Encoding.UTF8.GetBytes(json(_received));
        ctx.Response.StatusCode = status;
        await ctx.Response.OutputStream.WriteAsync(reply);
        ctx.Response.Close();
    });

    [Fact]
    public async Task Sends_the_file_and_reads_what_waits_on_the_TV()
    {
        var server = Serve(200, body =>
            "{\"ok\":true,\"upload\":{\"id\":\"abc\",\"name\":\"x.wgt\",\"size\":" + body.Length + ",\"sha256\":\"" + Hex(body) +
            "\",\"ids\":{\"appId\":\"Pkg1234567.App\",\"packageId\":\"Pkg1234567\"}}}");
        var result = await TvStoreUpload.SendAsync("127.0.0.1", _file, port: _port);
        await server;
        Assert.Equal("abc", result.Id);
        Assert.Equal("Pkg1234567.App", result.AppId);
        Assert.Equal("Pkg1234567", result.PackageId);
        Assert.Equal(File.ReadAllBytes(_file), _received);
        Assert.StartsWith("/upload?name=a2s-upload-", _path);
    }

    private static string Waiting(byte[] body, string name, string? usb) =>
        "{\"ok\":true,\"upload\":{\"id\":\"abc\",\"name\":\"" + name + "\",\"size\":" + body.Length + ",\"sha256\":\"" + Hex(body) + "\",\"ids\":{}}" + (usb is null ? "" : ",\"usb\":" + usb) + "}";

    [Theory]
    [InlineData("""{"enabled":true,"drives":1,"tpk":true}""", "x.tpk", false)]   // TV-Store 0.3.67 and newer say they put a .tpk on a drive
    [InlineData("""{"enabled":true,"drives":1}""", "x.tpk", true)]              // 0.3.59 to 0.3.66 do not
    [InlineData("""{"enabled":true,"drives":1}""", "x.wgt", false)]             // a .wgt needs no such word
    [InlineData(null, "x.tpk", false)]                                          // before USB drives at all: said elsewhere as too old
    public async Task A_tpk_on_a_TV_Store_that_does_not_say_it_takes_one(string? usb, string name, bool older)
    {
        var server = Serve(200, body => Waiting(body, name, usb));
        var result = await TvStoreUpload.SendAsync("127.0.0.1", _file, port: _port, usb: true);
        await server;
        Assert.Equal(older, result.TpkOnOlderTvStore);
    }

    [Fact]
    public async Task Without_the_wish_the_address_says_nothing_of_a_drive()
    {
        var server = Serve(200, body => Waiting(body, "x.wgt", """{"enabled":true,"drives":1}"""));
        var result = await TvStoreUpload.SendAsync("127.0.0.1", _file, port: _port);
        await server;
        Assert.DoesNotContain("usb", _path);
        Assert.Equal(TvStoreUsbOffer.NotAsked, TvStoreUpload.UsbOffer(result, asked: false));
    }

    [Theory]
    // What TV-Store answers, the file's name on the TV, and what a head tells its user (#1275).
    [InlineData("""{"enabled":true,"drives":1}""", "x.wgt", TvStoreUsbOffer.Offered)]
    [InlineData("""{"enabled":true,"drives":2}""", "x.wgt", TvStoreUsbOffer.Offered)]
    [InlineData("""{"enabled":true,"drives":0}""", "x.wgt", TvStoreUsbOffer.NoDrive)]
    [InlineData("""{"enabled":false,"drives":0}""", "x.wgt", TvStoreUsbOffer.SwitchedOff)]
    [InlineData("""{"enabled":true,"drives":1}""", "x.tpk", TvStoreUsbOffer.Offered)]
    // A TV-Store from before 0.3.59 says nothing of drives; one that says it in another shape reads the same.
    [InlineData(null, "x.wgt", TvStoreUsbOffer.TvStoreTooOld)]
    [InlineData("""{"enabled":"yes"}""", "x.wgt", TvStoreUsbOffer.TvStoreTooOld)]
    [InlineData("true", "x.wgt", TvStoreUsbOffer.TvStoreTooOld)]
    public async Task The_wish_for_a_USB_drive_goes_in_the_address_and_the_answer_says_what_the_TV_offers(string? usb, string name, TvStoreUsbOffer offer)
    {
        var server = Serve(200, body => Waiting(body, name, usb));
        var result = await TvStoreUpload.SendAsync("127.0.0.1", _file, port: _port, usb: true);
        await server;
        Assert.EndsWith("&usb=1", _path);
        Assert.StartsWith("/upload?name=a2s-upload-", _path);
        Assert.Equal(offer, TvStoreUpload.UsbOffer(result, asked: true));
    }

    [Fact]
    public async Task Install_now_goes_in_the_address_and_the_answer_says_whether_the_TV_takes_it()
    {
        var server = Serve(200, body => Waiting(body, "x.wgt", """{"enabled":true,"drives":1},"install":{"auto":true,"why":null}"""));
        var result = await TvStoreUpload.SendAsync("127.0.0.1", _file, port: _port, usb: true, install: true);
        await server;
        Assert.EndsWith("&usb=1&install=1", _path);
        Assert.True(result.InstallStarts);
        Assert.Null(result.InstallWhyNot);

        server = Serve(200, body => Waiting(body, "x.wgt", """{"enabled":false,"drives":0},"install":{"auto":false,"why":"usb-off"}"""));
        result = await TvStoreUpload.SendAsync("127.0.0.1", _file, port: _port, usb: true, install: true);
        await server;
        Assert.False(result.InstallStarts);
        Assert.Equal("usb-off", result.InstallWhyNot);
    }

    [Fact]
    public async Task Install_now_is_never_asked_without_the_drive()
    {
        var server = Serve(200, body => Waiting(body, "x.wgt", null));
        var result = await TvStoreUpload.SendAsync("127.0.0.1", _file, port: _port, install: true);
        await server;
        Assert.DoesNotContain("install", _path);
        Assert.Null(result.InstallStarts);
    }

    [Fact]
    public async Task The_sender_reads_how_the_install_went()
    {
        var server = Serve(200, _ => """{"ok":true,"result":{"id":"abc","state":"done","target":"usb","confirmed":true,"error":null}}""");
        var end = await TvStoreUpload.WaitForInstallAsync("127.0.0.1", "abc", TimeSpan.FromSeconds(5), port: _port);
        await server;
        Assert.Equal("/upload/result?id=abc", _path);
        Assert.True(end!.Ended);
        Assert.True(end.OnUsb);
        Assert.True(end.Confirmed);

        server = Serve(200, _ => """{"ok":true,"result":{"id":"abc","state":"done","target":"internal","confirmed":null,"error":null}}""");
        end = await TvStoreUpload.ResultAsync("127.0.0.1", "abc", port: _port);
        await server;
        Assert.False(end!.OnUsb);

        // A TV-Store that does not know the question: nothing to read, and no error.
        server = Serve(404, _ => """{"ok":false,"error":"TV-Store knows no such file any more"}""");
        Assert.Null(await TvStoreUpload.ResultAsync("127.0.0.1", "abc", port: _port));
        await server;
    }

    [Fact]
    public async Task A_refusal_says_why()
    {
        var server = Serve(409, _ => """{"ok":false,"error":"the TV is installing the previous file; try again in a minute"}""");
        var ex = await Assert.ThrowsAsync<TvStoreUploadException>(() => TvStoreUpload.SendAsync("127.0.0.1", _file, port: _port));
        await server;
        Assert.Contains("installing the previous file", ex.Message);
    }

    [Fact]
    public async Task A_damaged_copy_on_the_TV_is_an_error()
    {
        var server = Serve(200, _ => """{"ok":true,"upload":{"id":"abc","name":"x.wgt","size":1,"sha256":"00","ids":{}}}""");
        var ex = await Assert.ThrowsAsync<TvStoreUploadException>(() => TvStoreUpload.SendAsync("127.0.0.1", _file, port: _port));
        await server;
        Assert.Contains("damaged", ex.Message);
    }

    [Fact]
    public async Task Nothing_listening_means_not_available()
    {
        _listener.Stop();
        Assert.False(await TvStoreUpload.IsAvailableAsync("127.0.0.1", port: _port));
    }
}
