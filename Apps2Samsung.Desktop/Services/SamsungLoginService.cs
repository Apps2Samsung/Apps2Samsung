using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Models;
using Apps2Samsung.Samsung;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.Services
{
    public class SamsungLoginService : ISamsungLoginService
    {
        private IWebHost? _callbackServer;

        // This attempt's state: the callback has to hand it back to be accepted.
        private readonly string _state = SamsungOAuth.NewState();

        private string CallbackUrl => SamsungOAuth.LoopbackRedirectUri;

        /// <summary>
        /// The authorize URL of the sign-in that is waiting right now, or null when none is. What
        /// "Copy sign-in link" hands out: the state in it is this attempt's, so only this link
        /// completes on the listener that is waiting.
        /// </summary>
        public static string? ActiveSignInUrl { get; private set; }

        public Action<SamsungAuth>? CallbackReceived;

        /// <summary>
        /// Instance entry point behind the shared <see cref="ISamsungLoginService"/>, so Core services
        /// (e.g. CertificateProvisioningService) can drive the desktop login the same way as mobile.
        /// Delegates to the existing static implementation.
        /// </summary>
        public Task<SamsungAuth> LoginAsync(CancellationToken cancellationToken = default)
            => PerformSamsungLoginAsync(cancellationToken);

        public static Task<SamsungAuth> PerformSamsungLoginAsync()
        {
            return PerformSamsungLoginAsync(CancellationToken.None);
        }

        public static async Task<SamsungAuth> PerformSamsungLoginAsync(CancellationToken cancellationToken)
        {
            var service = new SamsungLoginService();

            var tcs = new TaskCompletionSource<SamsungAuth>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            service.CallbackReceived += auth =>
            {
                tcs.TrySetResult(auth);
            };

            cancellationToken.Register(() =>
            {
                tcs.TrySetCanceled(cancellationToken);
            });

            await service.StartCallbackServer();

            string loginUrl = SamsungOAuth.BuildAuthorizeUrl(service.CallbackUrl, service._state);
            ActiveSignInUrl = loginUrl;

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = loginUrl,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ActiveSignInUrl = null;
                await service.StopCallbackServer();
                throw new InvalidOperationException("Failed to open system browser.", ex);
            }

            try
            {
                return await tcs.Task;
            }
            finally
            {
                ActiveSignInUrl = null;
                await service.StopCallbackServer();
            }
        }

        public async Task StartCallbackServer()
        {
            _callbackServer = new WebHostBuilder()
                .UseKestrel()
                .UseUrls($"http://{Constants.Samsung.LoopbackHost}:{SamsungOAuth.CallbackPort}")
                .Configure(app =>
                {
                    app.Run(async context =>
                    {
                        if (context.Request.Path == SamsungOAuth.CallbackPath &&
                            context.Request.Method == "POST")
                        {
                            string body = await new StreamReader(context.Request.Body).ReadToEndAsync();

                            string? state = null;
                            string? codeEncoded = null;

                            var parts = body.Split('&', StringSplitOptions.RemoveEmptyEntries);

                            foreach (var part in parts)
                            {
                                var kv = part.Split('=', 2);
                                if (kv.Length != 2) continue;

                                if (kv[0] == "state")
                                    state = WebUtility.UrlDecode(kv[1]);

                                if (kv[0] == "code")
                                    codeEncoded = Uri.UnescapeDataString(kv[1]);
                            }

                            // Reject a callback whose state doesn't round-trip (CSRF / stray or forged callback).
                            if (!SamsungOAuth.IsValidState(_state, state))
                            {
                                context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
                                await context.Response.WriteAsync("Invalid login response (state mismatch).");
                                return;
                            }

                            if (string.IsNullOrWhiteSpace(codeEncoded))
                            {
                                context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
                                await context.Response.WriteAsync("Invalid login response (missing code).");
                                return;
                            }

                            try
                            {
                                var auth = JsonSerializer.Deserialize<SamsungAuth>(
                                    codeEncoded,
                                    JsonSerializerOptionsProvider.Default);

                                if (auth != null)
                                {
                                    auth.state = state;
                                    CallbackReceived?.Invoke(auth);

                                    context.Response.StatusCode = (int)HttpStatusCode.OK;
                                    await context.Response.WriteAsync("Login successful. You can close this window.");
                                    return;
                                }
                            }
                            catch (Exception ex)
                            {
                                context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
                                await context.Response.WriteAsync(
                                    $"[CallbackServer] JSON parse error: {ex.Message}\n\nDecoded JSON:\n{codeEncoded}");
                                return;
                            }

                            context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
                            await context.Response.WriteAsync("Invalid login response.");
                            return;
                        }

                        context.Response.StatusCode = (int)HttpStatusCode.NotFound;
                        await context.Response.WriteAsync("Not Found");
                    });
                })
                .Build();

            await _callbackServer.StartAsync();

            Trace.WriteLine(
                $"[SamsungLoginService] Bound to http://{Constants.Samsung.LoopbackHost}:{SamsungOAuth.CallbackPort}");
        }

        public async Task StopCallbackServer()
        {
            if (_callbackServer != null)
            {
                await _callbackServer.StopAsync();
                _callbackServer.Dispose();
                _callbackServer = null;
            }
        }
    }
}
