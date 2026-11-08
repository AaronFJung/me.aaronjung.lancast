using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unity.WebRTC;
using UnityEngine;

namespace AaronJung.LanCast
{
    internal static class ContentTypes
    {
        public const string HTML = "text/html";
        public const string SDP = "application/sdp";
        public const string Text = "text/plain";
        public const string Json = "application/json";
    }

    internal static class HttpListenerRequestExtensions
    {
        public static async Task<string> ReadBodyAsTextAsync(this HttpListenerRequest request)
        {
            // Disposing the StreamReader disposes the stream under it too, so one using is enough.
            using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
            return await reader.ReadToEndAsync();
        }

        // Compares the media type only, so "application/sdp; charset=utf-8" still counts.
        public static bool IsSdp(this HttpListenerRequest request)
        {
            var mediaType = request.ContentType?.Split(';')[0].Trim();
            return string.Equals(mediaType, ContentTypes.SDP, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static class HttpListenerResponseExtensions
    {
        public static HttpListenerResponse WithStatusCode(this HttpListenerResponse response, HttpStatusCode code)
        {
            response.StatusCode = (int)code;
            return response;
        }

        public static HttpListenerResponse WithText(this HttpListenerResponse response, string textData) => response.WithData(textData, ContentTypes.Text, includeCharsetUTF8: true);

        public static HttpListenerResponse WithSDP(this HttpListenerResponse response, string sdpData) => response.WithData(sdpData, ContentTypes.SDP, includeCharsetUTF8: false);

        public static HttpListenerResponse WithJson(this HttpListenerResponse response, string json) => response.WithData(json, ContentTypes.Json, includeCharsetUTF8: true);

        public static HttpListenerResponse WithHTML(this HttpListenerResponse response, string html) => response.WithData(html, ContentTypes.HTML, includeCharsetUTF8: true);

        public static HttpListenerResponse WithBytes(this HttpListenerResponse response, byte[] data, string contentType)
        {
            response.ContentType = contentType;
            response.ContentLength64 = data.Length;
            response.OutputStream.Write(data, 0, data.Length);

            return response;
        }

        public static HttpListenerResponse WithData(this HttpListenerResponse response, string data, string contentType, bool includeCharsetUTF8 = true)
        {
            Span<byte> buffer = Encoding.UTF8.GetBytes(data);

            response.ContentType = includeCharsetUTF8 ? $"{contentType}; charset=utf-8" : contentType;
            response.ContentLength64 = buffer.Length;
            response.OutputStream.Write(buffer);

            return response;
        }
    }

    // A browser's POST /lancast/offer, with what the HTTP side knows about who sent it.
    internal class OfferRequest
    {
        public string Sdp { get; }

        // The token we gave this browser last time it was approved, if it has one.
        public string Token { get; }

        // The 6 digits the page shows, for the headset's user to compare.
        public string Code { get; }

        public ViewerInfo Viewer { get; }

        public OfferRequest(string sdp, string token, string code, ViewerInfo viewer)
        {
            this.Sdp = sdp;
            this.Token = token;
            this.Code = code;
            this.Viewer = viewer;
        }
    }

    // What GET /lancast/settings answers with, as JSON. Web~/src/App.tsx reads it.
    [Serializable]
    internal class SettingsMessage
    {
        public int v = 1;
        public bool pairing;
        public int pairTimeoutSeconds;
        public int maxCameras;
        public string introName;

        // Whether /lancast/intro.png has an image.
        public bool introImage;
    }

    // Serves the page and answers the browser. Started once and closed once, LanCast makes a new one each time casting turns on.
    internal class LanCastHttpServer : IDisposable
    {
        // How long we wait on Unity to answer an offer. Unity's thread stops when the Quest pauses the app (headset off) so we can't wait forever.
        public const int DefaultOfferTimeoutMilliseconds = 5000;

        // The browser sends this back so a reconnect doesn't ask for approval again.
        public const string TokenHeader = "X-LanCast-Token";

        // The 6 digits the page shows, sent along with its offer so the headset can show the same ones.
        public const string CodeHeader = "X-LanCast-Code";

        // The page is served at the root, so the address is just the headset's IP and port. /lancast/ shows the same page.
        public const string PagePath = "/";
        private const string SettingsPath = "/lancast/settings";
        private const string OfferPath = "/lancast/offer";
        private const string IntroPath = "/lancast/intro.png";

        private readonly int port;
        private readonly HttpListener server;
        private readonly string html;
        private readonly string settingsJson;
        private readonly byte[] introPng;
        private readonly Func<OfferRequest, CancellationToken, Task<string>> onAuthorize;
        private readonly Func<OfferRequest, CancellationToken, Task<string>> onSdpOffer;
        private readonly int authorizeTimeoutMilliseconds;
        private readonly int offerTimeoutMilliseconds;

        private volatile bool closed;

        // onAuthorize: returns the token to hand the browser (null with pairing off), or throws if it's a no. May wait for a human.
        // onSdpOffer: we got a SDP POST request, return the answer string.
        // Both tokens are cancelled if we stop waiting.
        public LanCastHttpServer(
            int port,
            string html,
            string settingsJson,
            byte[] introPng,
            Func<OfferRequest, CancellationToken, Task<string>> onAuthorize,
            Func<OfferRequest, CancellationToken, Task<string>> onSdpOffer,
            int authorizeTimeoutMilliseconds,
            int offerTimeoutMilliseconds = DefaultOfferTimeoutMilliseconds)
        {
            this.port = port;
            this.html = html;
            this.settingsJson = settingsJson;
            this.introPng = introPng;
            this.onAuthorize = onAuthorize;
            this.onSdpOffer = onSdpOffer;
            this.authorizeTimeoutMilliseconds = authorizeTimeoutMilliseconds;
            this.offerTimeoutMilliseconds = offerTimeoutMilliseconds;

            this.server = new HttpListener();

            // One prefix catches every path on the port, we route by path ourselves. "*" is every interface, which the headset needs.
            // Prefixes must end with '/'.
            this.server.Prefixes.Add($"http://*:{port}/");
        }

        // False if it didn't start.
        public bool Start()
        {
            try
            {
                this.server.Start();
            }
            catch (Exception ex)
            {
                // Don't take the whole app down with it. Usually the port is already taken, maybe by the editor's last play session or another app.
                // On Android, a missing INTERNET permission shows up here too (access denied).
                // On Windows, access denied means a URL reservation is needed: netsh http add urlacl url=http://*:PORT/ user=Everyone
                Debug.LogError($"LanCast could not start its HTTP server on port {this.port}, so nobody can connect: {ex}");
                return false;
            }

            // Background so a stuck GetContext() can't keep the app (or the editor) alive.
            new Thread(this.ListenForClients) { IsBackground = true, Name = "LanCast HTTP" }.Start();

            return true;
        }

        private void ListenForClients()
        {
            while (!this.closed)
            {
                HttpListenerContext context;

                try
                {
                    context = this.server.GetContext();
                }
                catch (Exception ex) when (ex is HttpListenerException or InvalidOperationException or ObjectDisposedException)
                {
                    // Closed, we are free to go. Otherwise there was some issue with a connection, ignore.
                    if (this.closed || !this.server.IsListening)
                    {
                        return;
                    }

                    continue;
                }

                _ = Task.Run(() => this.HandleAsync(context));
            }
        }

        // Frees the port, and GetContext() throws so the listening thread ends. Requests already accepted still finish.
        public void Dispose()
        {
            this.closed = true;
            this.server.Close();
        }

        // Runs on a thread pool thread, one per request. Always closes the response.
        public async Task HandleAsync(HttpListenerContext context)
        {
            var request = context.Request;
            var path = request.Url.AbsolutePath;

            try
            {
                if (request.HttpMethod == "GET" && path == SettingsPath)
                {
                    context.Response.WithStatusCode(HttpStatusCode.OK).WithJson(this.settingsJson);
                }
                else if (request.HttpMethod == "GET" && path == IntroPath)
                {
                    if (this.introPng != null)
                    {
                        context.Response.WithStatusCode(HttpStatusCode.OK).WithBytes(this.introPng, "image/png");
                    }
                    else
                    {
                        context.Response.WithStatusCode(HttpStatusCode.NotFound);
                    }
                }
                else if (request.HttpMethod == "GET" && (path == PagePath || path == "/lancast/" || path == "/lancast"))
                {
                    context.Response.WithStatusCode(HttpStatusCode.OK).WithHTML(this.html);
                }
                else if (request.HttpMethod == "POST" && path == OfferPath)
                {
                    if (!request.HasEntityBody)
                    {
                        context.Response.WithStatusCode(HttpStatusCode.BadRequest).WithText("Missing SDP offer");
                    }
                    else if (!request.IsSdp())
                    {
                        context.Response.WithStatusCode(HttpStatusCode.UnsupportedMediaType).WithText($"Expected {ContentTypes.SDP}");
                    }
                    else
                    {
                        await this.HandleOfferAsync(context);
                    }
                }
                else
                {
                    context.Response.WithStatusCode(HttpStatusCode.NotFound);
                }
            }
            catch (Exception ex)
            {
                // A "no" from pairing is normal business, not an error.
                if (ex is PairingException)
                {
                    Debug.Log($"LanCast refused a connection: {ex.Message}");
                }
                else
                {
                    Debug.LogError($"LanCast errored on a connection due to {ex}");
                }

                // Headers have to go before the body, the first write sends them.
                if (ex is PairingException { Failure: PairingFailure.Busy })
                {
                    context.Response.Headers["Retry-After"] = "5";
                }

                // Bad SDP is the browser's fault (400), a stall is a timeout (504), anything else is on us (500). The page shows the message.
                context.Response.WithStatusCode(StatusFor(ex)).WithText(ex.Message);
            }
            finally
            {
                context.Response.Close();
            }
        }

        private static HttpStatusCode StatusFor(Exception e)
        {
            // The page stops retrying on a no, and offers a button after a timeout. Busy is worth retrying soon.
            if (e is PairingException pairing)
            {
                return pairing.Failure switch
                {
                    PairingFailure.Denied => HttpStatusCode.Forbidden,
                    PairingFailure.TimedOut => HttpStatusCode.RequestTimeout,
                    _ => (HttpStatusCode)429
                };
            }

            RTCErrorType? type = e switch
            {
                WebRtcOperationException w => w.RTCError.errorType,
                RTCErrorException r => r.ErrorType,
                _ => null
            };

            if (e is ArgumentException || type == RTCErrorType.SyntaxError || type == RTCErrorType.InvalidParameter)
            {
                return HttpStatusCode.BadRequest;
            }
            if (e is TimeoutException)
            {
                return HttpStatusCode.GatewayTimeout;
            }

            return HttpStatusCode.InternalServerError;
        }

        private async Task HandleOfferAsync(HttpListenerContext context)
        {
            var request = context.Request;
            var viewer = new ViewerInfo(request.RemoteEndPoint?.Address.ToString(), request.UserAgent);
            var offer = new OfferRequest(await request.ReadBodyAsTextAsync(), request.Headers[TokenHeader], request.Headers[CodeHeader], viewer);

            // Waiting for a human takes a while, so this gets its own, longer timeout. Unity answers on its own thread.
            var token = await RunWithTimeoutAsync(cancellation => this.onAuthorize(offer, cancellation), this.authorizeTimeoutMilliseconds, "Nobody answered the pairing request in time. Is the app paused?");

            var answer = await RunWithTimeoutAsync(cancellation => this.onSdpOffer(offer, cancellation), this.offerTimeoutMilliseconds, "Unity didn't answer the offer in time. Is the app paused?");

            if (token != null)
            {
                context.Response.Headers[TokenHeader] = token;
            }

            context.Response.WithStatusCode(HttpStatusCode.OK).WithSDP(answer);
        }

        // If Unity is paused it never answers, so don't wait forever.
        private static async Task<string> RunWithTimeoutAsync(Func<CancellationToken, Task<string>> start, int timeoutMilliseconds, string timeoutMessage)
        {
            using var cancellation = new CancellationTokenSource();

            var task = start(cancellation.Token);

            if (await Task.WhenAny(task, Task.Delay(timeoutMilliseconds)) != task)
            {
                // Tell Unity not to finish something nobody is waiting for, and don't leave its cancellation error unobserved.
                cancellation.Cancel();
                _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

                throw new TimeoutException(timeoutMessage);
            }

            return await task;
        }
    }
}
