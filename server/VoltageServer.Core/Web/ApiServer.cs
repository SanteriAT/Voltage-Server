using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VoltageServer.Data;
using VoltageServer.Security;

namespace VoltageServer.Web;

/// <summary>
/// The HTTPS API the Android app talks to.
/// <list type="number">
/// <item>TLS: the server presents its own certificate (phones pin it) and requires the phone's
/// certificate. Unless a pairing code is active, a connection without a registered phone
/// certificate is refused during the handshake, so nothing else can talk to the server.</item>
/// <item>Pairing: while a code is active, unregistered phones may connect, but only to
/// <c>POST /pair</c>.</item>
/// <item>Accounts: everything except /pair, /health, /auth/* and /drink_images/* also needs
/// "Authorization: Bearer &lt;token&gt;"; writes to /users/{username}/... need that user's token.</item>
/// </list>
/// </summary>
public sealed class ApiServer(Store store, ServerIdentity identity, DeviceRegistry devices, Pairing pairing, string appVersion)
{
    private WebApplication? _app;

    public int Port { get; private set; }
    public bool Running => _app != null;

    /// <summary>The address phones use, without the port ("" if none is set).</summary>
    public Func<string>? PublicAddress { get; set; }

    private RequestDelegate? _pipeline;

    /// <summary>Keeps the whole request pipeline (routing, checks and endpoints), so requests from <see cref="DirectServer"/> use it too.</summary>
    private sealed class Tap(ApiServer owner) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(rest => owner._pipeline = rest);
            next(app);
        };
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature { public bool CanHaveBody => true; }

    /// <summary>One request from <see cref="DirectServer"/>. The certificate is the one the phone proved it holds.</summary>
    internal async Task<(int Status, string? Type, byte[] Body)> HandleAsync(string method, string target, string? token, byte[]? body,
        X509Certificate2 certificate, IPAddress from)
    {
        var (app, pipeline) = (_app, _pipeline);
        if (app == null || pipeline == null) return (503, null, []);
        var query = target.IndexOf('?');
        var path = query < 0 ? target : target[..query];
        if (!path.StartsWith('/') || body?.Length > 64 * 1024) return (400, null, []);
        var decoded = PathString.FromUriComponent(path);
        if (decoded.Value!.Split('/', '\\').Any(p => p is "." or "..")) return (400, null, []);
        var ctx = new DefaultHttpContext { RequestServices = app.Services };
        ctx.Connection.ClientCertificate = certificate;
        ctx.Connection.RemoteIpAddress = from;
        ctx.Request.Method = method;
        ctx.Request.Scheme = "https";
        ctx.Request.Host = new HostString("voltage");
        ctx.Request.Path = decoded;
        if (query >= 0) ctx.Request.QueryString = new QueryString(target[query..]);
        if (!string.IsNullOrEmpty(token)) ctx.Request.Headers.Authorization = "Bearer " + token;
        if (body != null)
        {
            ctx.Request.Body = new MemoryStream(body);
            ctx.Request.ContentLength = body.Length;
            ctx.Request.ContentType = "application/json";
            ctx.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        }
        using var answer = new MemoryStream();
        ctx.Response.Body = answer;
        try
        {
            await pipeline(ctx);
            await ctx.Response.CompleteAsync();
        }
        catch (Exception e) when (e is BadHttpRequestException or IOException) { return (e is BadHttpRequestException b ? b.StatusCode : 500, null, []); }
        return (ctx.Response.StatusCode, ctx.Response.ContentType, answer.ToArray());
    }


    /// <summary>One line per request, e.g. "12:01:33  Pixel 10  PUT /users/alex/ratings/xl  200".</summary>
    public event Action<string>? Log;

    public async Task StartAsync(int port)
    {
        await StopAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        var direct = new DirectServer(identity, devices, pairing, this);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 64 * 1024;
            k.ListenAnyIP(port, listen =>
            {
                listen.Use(tls => async connection =>
                {
                    switch (await DirectServer.IsDirectAsync(connection))
                    {
                        case true: await direct.ServeAsync(connection); break;
                        case false: await tls(connection); break;
                        default: connection.Abort(); break; // connected but said nothing
                    }
                });
                listen.UseHttps(new TlsHandshakeCallbackOptions
                {
                    HandshakeTimeout = TimeSpan.FromSeconds(10),
                    OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = identity.Certificate,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        ClientCertificateRequired = true,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                        RemoteCertificateValidationCallback = (_, cert, _, _) => AcceptPhone(cert),
                    }),
                });
            });
        });
        builder.Services.ConfigureHttpJsonOptions(o =>
            o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never);
        builder.Services.AddSingleton<IStartupFilter>(new Tap(this));
        var app = builder.Build();
        app.Use(async (ctx, next) =>
        {
            var device = devices.Find(ctx.Connection.ClientCertificate);
            var path = ctx.Request.Path.Value ?? "";
            if (device == null && path != "/pair")
            {
                // Only reachable while a pairing code is active; everything but pairing stays closed.
                ctx.Response.StatusCode = 403;
                await ctx.Response.WriteAsJsonAsync(new { error = "This phone isn't paired with the server" });
            }
            else
            {
                if (device != null) { devices.Touch(device); ctx.Items["device"] = device; }
                await next();
            }
            if (!path.StartsWith("/drink_images/"))
                Log?.Invoke($"{DateTime.Now:HH:mm:ss}  {device?.Name ?? ctx.Connection.RemoteIpAddress?.MapToIPv4().ToString()}  {ctx.Request.Method} {path}  {ctx.Response.StatusCode}");
        });
        Map(app);
        await app.StartAsync();
        _app = app;
        Port = port;
    }

    /// <summary>TLS gate: a registered phone, or anyone with no/unknown certificate while pairing is open.</summary>
    private bool AcceptPhone(X509Certificate? cert)
    {
        if (cert != null)
        {
            var c2 = cert as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
            if (devices.Find(c2) != null) return true;
        }
        return pairing.WindowOpen;
    }

    private static string DeviceKey(HttpContext ctx) =>
        (ctx.Items["device"] as PairedDevice)?.Id ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "?";

    public async Task StopAsync()
    {
        if (_app == null) return;
        var app = _app;
        _app = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await app.StopAsync(timeout.Token);
        await app.DisposeAsync();
    }

    // ---- endpoints ---------------------------------------------------------------------------

    private record Credentials(string? Username, string? Password);
    private record RatingBody(double Score, string? Comment);
    private record QuestionAnswer(string? Question, string? Answer);
    private record SetupBody(string? NewPassword, List<QuestionAnswer>? Questions);
    private record RecoveryLookup(string? Username);
    private record RecoveryBody(string? Username, List<string>? Answers, string? NewPassword);
    private record PairBody(string? Code, string? DeviceName);
    private record PasswordBody(string? Password);
    private record ReportBody(string? Author, string? DrinkId, string? Reason);

    /// <summary>Sign-in response: the token plus whether the first-sign-in setup is still needed.</summary>
    private IResult SessionResult(string username, string token)
    {
        var s = store.Status(username);
        return Results.Ok(new { username, token, setupRequired = s.SetupRequired, mustChangePassword = s.MustChangePassword });
    }

    private void Map(WebApplication app)
    {
        // version = API version (what the app checks); appVersion = this release, e.g. "1.0.0".
        // features: what this server can do beyond protocol 3, so newer apps can tell (older servers send none).
        app.MapGet("/health", () => Results.Ok(new { name = "Voltage Server", version = 3, appVersion, features = new[] { "delete-account", "block", "report" } }));

        // Pairing: the TLS connection already carries the phone's certificate (proof it holds the key).
        app.MapPost("/pair", (HttpContext ctx, PairBody body) => Guard(() =>
        {
            var d = pairing.Pair(body.Code ?? "", ctx.Connection.ClientCertificate, body.DeviceName ?? "");
            return Results.Ok(new { deviceId = d.Id, name = d.Name });
        }));

        // A phone unpairs itself.
        app.MapDelete("/pair", (HttpContext ctx) =>
        {
            if (ctx.Items["device"] is not PairedDevice d) return Error("This phone isn't paired with the server", 403);
            devices.Remove(d.Id);
            return Results.NoContent();
        });

        app.MapPost("/auth/register", (Credentials c) => Guard(() =>
        {
            var name = (c.Username ?? "").Trim();
            var token = store.Register(name, c.Password ?? "");
            return SessionResult(name, token);
        }));

        app.MapPost("/auth/login", (HttpContext ctx, Credentials c) => Guard(() =>
        {
            var (name, token) = store.Login(c.Username ?? "", c.Password ?? "", DeviceKey(ctx));
            return SessionResult(name, token);
        }));

        app.MapGet("/auth/me", (HttpContext ctx) => Authed(ctx, me =>
        {
            var s = store.Status(me);
            return Results.Ok(new { username = me, setupRequired = s.SetupRequired, mustChangePassword = s.MustChangePassword });
        }));

        // First sign-in: security questions (and a new password if the current one is temporary).
        app.MapPost("/auth/setup", (HttpContext ctx, SetupBody body) => Authed(ctx, me =>
        {
            store.CompleteSetup(me, body.NewPassword,
                (body.Questions ?? []).Select(q => (q.Question ?? "", q.Answer ?? "")).ToList());
            return SessionResult(me, Token(ctx)!);
        }));

        // Forgot password: 1) fetch the account's questions, 2) answer them and set a new password.
        app.MapPost("/auth/recovery/questions", (RecoveryLookup body) => Guard(() =>
            Results.Ok(new { questions = store.RecoveryQuestions(body.Username ?? "") })));

        app.MapPost("/auth/recovery/reset", (RecoveryBody body) => Guard(() =>
        {
            var (name, token) = store.Recover(body.Username ?? "", body.Answers ?? [], body.NewPassword ?? "");
            return SessionResult(name, token);
        }));

        app.MapPost("/auth/logout", (HttpContext ctx) =>
        {
            store.Logout(Token(ctx) ?? "");
            return Results.NoContent();
        });

        app.MapGet("/drinks", (HttpContext ctx) => Authed(ctx, _ => Results.Ok(store.Drinks().Select(d => new
        {
            d.Id, d.Name, d.Brand, d.Flavor, d.CaffeineMg, d.VolumeMl, d.SugarFree, d.CaffeineFree, d.Color,
            image = store.ImageUrlPath(d),
        }))));

        // Reviews by people the viewer blocked (or who blocked the viewer) are left out for that viewer.
        app.MapGet("/ratings", (HttpContext ctx) => Authed(ctx, me =>
        {
            var hidden = store.HiddenFrom(me);
            return Results.Ok(store.Ratings().Where(r => !hidden.Contains(r.Username)));
        }));

        app.MapGet("/users/{username}/ratings", (HttpContext ctx, string username) =>
            Authed(ctx, me => Results.Ok(store.IsBlockedEitherWay(me, store.Canonical(username)) ? [] : store.RatingsFor(username))));

        app.MapPut("/users/{username}/ratings/{drinkId}", (HttpContext ctx, string username, string drinkId, RatingBody body) =>
            Own(ctx, username, me => Results.Ok(store.SubmitRating(me, drinkId, body.Score, body.Comment ?? ""))));

        app.MapDelete("/users/{username}/ratings/{drinkId}", (HttpContext ctx, string username, string drinkId) =>
            Own(ctx, username, me => { store.DeleteRating(me, drinkId); return Results.NoContent(); }));

        app.MapGet("/users/{username}/friends", (HttpContext ctx, string username) => Authed(ctx, me =>
        {
            var hidden = store.HiddenFrom(me);
            return Results.Ok(store.Friends(username).Where(f => !hidden.Contains(f)));
        }));

        app.MapPut("/users/{username}/friends/{friend}", (HttpContext ctx, string username, string friend) =>
            Own(ctx, username, me => { store.AddFriend(me, friend); return Results.NoContent(); }));

        app.MapDelete("/users/{username}/friends/{friend}", (HttpContext ctx, string username, string friend) =>
            Own(ctx, username, me => { store.RemoveFriend(me, friend); return Results.NoContent(); }));

        app.MapGet("/users", (HttpContext ctx, string? query, string? excluding) => Authed(ctx, me =>
        {
            var hidden = store.HiddenFrom(me);
            return Results.Ok(store.SearchUsers(query ?? "", excluding ?? me).Where(u => !hidden.Contains(u)));
        }));

        // ---- account deletion, blocking, reporting (1.13.0) ----

        // Deletes the signed-in account and everything about it; the password confirms it.
        app.MapPost("/auth/delete", (HttpContext ctx, PasswordBody body) => Authed(ctx, me =>
        {
            store.DeleteOwnAccount(me, body.Password ?? "");
            return Results.NoContent();
        }));

        app.MapGet("/users/{username}/blocks", (HttpContext ctx, string username) =>
            Own(ctx, username, me => Results.Ok(store.Blocked(me))));

        app.MapPut("/users/{username}/blocks/{other}", (HttpContext ctx, string username, string other) =>
            Own(ctx, username, me => { store.Block(me, other); return Results.NoContent(); }));

        app.MapDelete("/users/{username}/blocks/{other}", (HttpContext ctx, string username, string other) =>
            Own(ctx, username, me => { store.Unblock(me, other); return Results.NoContent(); }));

        app.MapGet("/reports/reasons", (HttpContext ctx) => Authed(ctx, _ => Results.Ok(Store.ReportReasons)));

        app.MapPost("/reports", (HttpContext ctx, ReportBody body) => Authed(ctx, me =>
        {
            store.ReportReview(me, body.Author ?? "", body.DrinkId ?? "", body.Reason ?? "");
            return Results.NoContent();
        }));

        app.MapGet("/drink_images/{file}", (string file) =>
        {
            if (file.Contains("..") || file.IndexOfAny(['/', '\\']) >= 0) return Results.NotFound();
            var path = Path.Combine(store.ImageDir, file);
            return File.Exists(path) ? Results.File(path, "image/jpeg") : Results.NotFound();
        });
    }

    private static string? Token(HttpContext ctx)
    {
        var h = ctx.Request.Headers.Authorization.ToString();
        return h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h[7..].Trim() : null;
    }

    private static IResult Error(string message, int status) => Results.Json(new { error = message }, statusCode: status);

    private static IResult Guard(Func<IResult> action)
    {
        try { return action(); }
        catch (StoreException e) { return Error(e.Message, e.Status); }
    }

    private IResult Authed(HttpContext ctx, Func<string, IResult> action)
    {
        var me = store.UserForToken(Token(ctx));
        return me == null ? Error("Please sign in again", 401) : Guard(() => action(me));
    }

    /// <summary>Writes under /users/{username}: only for the signed-in account (any capitalisation of its name).</summary>
    private IResult Own(HttpContext ctx, string username, Func<string, IResult> action) => Authed(ctx, me =>
        me.Equals(username, StringComparison.OrdinalIgnoreCase) ? action(me) : Error("You can only change your own data", 403));
}
