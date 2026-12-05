using System.Text.Json;
using AiMedical.Domain.Ui;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AiMedical.MiniApp.Relay;

/// <summary>
/// Builds the hardened ASP.NET Core Minimal API <see cref="WebApplication"/> for <c>AiMedical.MiniApp.Relay</c>,
/// enforcing <c>MaxRequestBodySize = 65,536</c>, strict self-hosted <c>Content-Security-Policy: script-src 'self'</c>,
/// <c>Referrer-Policy: no-referrer</c>, exact-match optional CORS, and <c>web/miniapp/</c> static asset serving (<c>SPEC-13</c> Section 7).
/// </summary>
internal static class RelayWebAppFactory
{
    /// <summary>
    /// Canonical Content-Security-Policy header enforced across all static and API responses (<c>SPEC-13</c> Section 7.1, <c>F3</c>).
    /// </summary>
    public const string StrictCspHeaderValue =
        "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; font-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors https://web.telegram.org https://*.telegram.org;";

    /// <summary>
    /// Creates a configured <see cref="WebApplication"/> bound to <paramref name="options"/>.
    /// </summary>
    public static WebApplication CreateApp(
        RelayServerOptions options,
        string[]? args = null,
        TimeProvider? timeProvider = null,
        string? listenUrls = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(args ?? []);
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = RelayServerOptions.DefaultMaxRequestBodyBytes;
        });

        if (!string.IsNullOrWhiteSpace(listenUrls))
        {
            _ = builder.WebHost.UseUrls(listenUrls);
        }

        TimeProvider clock = timeProvider ?? TimeProvider.System;
        var store = new EphemeralRelayStore(options, clock);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(clock);
        builder.Services.AddSingleton(store);

        WebApplication app = builder.Build();
        ConfigureSecurityHeadersAndCors(app, options, store);
        ConfigureStaticMiniAppAssets(app, options);
        MapRelayEndpoints(app, store);
        return app;
    }

    private static void ConfigureSecurityHeadersAndCors(
        WebApplication app,
        RelayServerOptions options,
        EphemeralRelayStore store)
    {
        app.Use(async (ctx, next) =>
        {
            IHttpMaxRequestBodySizeFeature? sizeFeature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (sizeFeature is { IsReadOnly: false })
            {
                sizeFeature.MaxRequestBodySize = RelayServerOptions.DefaultMaxRequestBodyBytes;
            }

            if (ctx.Request.ContentLength is > RelayServerOptions.DefaultMaxRequestBodyBytes)
            {
                ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            ApplyBaselineSecurityHeaders(ctx, store.RelayEpochId);
            if (TryHandleExactOriginCors(ctx, options.AllowedOrigin))
            {
                return;
            }

            await next(ctx).ConfigureAwait(false);
        });
    }

    private static void ApplyBaselineSecurityHeaders(HttpContext ctx, string relayEpoch)
    {
        IHeaderDictionary headers = ctx.Response.Headers;
        headers["Content-Security-Policy"] = StrictCspHeaderValue;
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Relay-Epoch"] = relayEpoch;

        if (ctx.Request.Path.StartsWithSegments("/v1", StringComparison.Ordinal))
        {
            headers["Cache-Control"] = "no-store";
        }
    }

    private static bool TryHandleExactOriginCors(HttpContext ctx, string? allowedOrigin)
    {
        if (string.IsNullOrWhiteSpace(allowedOrigin))
        {
            return false;
        }

        string expected = allowedOrigin.Trim();
        string? origin = ctx.Request.Headers.Origin.FirstOrDefault();
        ctx.Response.Headers["Vary"] = "Origin";

        if (string.Equals(origin, expected, StringComparison.Ordinal))
        {
            ctx.Response.Headers["Access-Control-Allow-Origin"] = expected;
            ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
            ctx.Response.Headers["Access-Control-Allow-Headers"] = "X-Client-Cap, Content-Type";
        }

        if (HttpMethods.IsOptions(ctx.Request.Method))
        {
            ctx.Response.StatusCode = StatusCodes.Status204NoContent;
            return true;
        }

        return false;
    }

    private static void ConfigureStaticMiniAppAssets(WebApplication app, RelayServerOptions options)
    {
        string? webRoot = ResolveStaticWebRoot(options.StaticWebRootPath);
        if (webRoot is null || !Directory.Exists(webRoot))
        {
            return;
        }

        var fileProvider = new PhysicalFileProvider(Path.GetFullPath(webRoot));
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });
    }

    private static string? ResolveStaticWebRoot(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured))
        {
            return configured;
        }

        string candidateInAppBase = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(candidateInAppBase))
        {
            return candidateInAppBase;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string repoWeb = Path.Combine(dir.FullName, "web", "miniapp");
            if (Directory.Exists(repoWeb))
            {
                return repoWeb;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static void MapRelayEndpoints(WebApplication app, EphemeralRelayStore store)
    {
        app.MapGet("/healthz", () => Results.Json(new { status = "ok", relayEpoch = store.RelayEpochId }));

        app.MapPut("/v1/mailboxes/{mailboxId}", async (string mailboxId, HttpContext ctx) =>
        {
            if (!RequireHostAuth(ctx, store))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            RelayProvisionMailboxRequestDto? body = await ReadBoundedJsonAsync<RelayProvisionMailboxRequestDto>(ctx).ConfigureAwait(false);
            if (body is null)
            {
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            }

            (RelayStoreOutcome outcome, int durableAck) = store.ProvisionMailbox(mailboxId, body);
            return MapStoreOutcome(ctx, outcome, () => Results.Json(new
            {
                mailboxId,
                relayEpoch = store.RelayEpochId,
                durableAckSeq = durableAck,
            }));
        });

        app.MapDelete("/v1/mailboxes/{mailboxId}", (string mailboxId, HttpContext ctx) =>
        {
            if (!RequireHostAuth(ctx, store))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            bool deleted = store.DeleteMailbox(mailboxId);
            return Results.Json(new { deleted, relayEpoch = store.RelayEpochId });
        });

        MapClientAndHostSurfaceEndpoints(app, store);
    }

    private static void MapClientAndHostSurfaceEndpoints(WebApplication app, EphemeralRelayStore store)
    {
        app.MapPost("/v1/mailboxes/{mailboxId}/open", async (string mailboxId, HttpContext ctx) =>
        {
            OpenFrameDto? frame = await ReadBoundedJsonAsync<OpenFrameDto>(ctx).ConfigureAwait(false);
            string? cap = ctx.Request.Headers["X-Client-Cap"].FirstOrDefault();
            RelayStoreOutcome outcome = store.EnqueueOpenHandshake(mailboxId, cap, frame);
            return MapStoreOutcome(ctx, outcome, () => Results.Accepted(value: new { accepted = true, launchNonceB64 = frame!.LaunchNonceB64 }));
        });

        app.MapPut("/v1/mailboxes/{mailboxId}/surface/{launchNonceB64}", async (string mailboxId, string launchNonceB64, HttpContext ctx) =>
        {
            if (!RequireHostAuth(ctx, store))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            RelaySurfacePublishRequestDto? body = await ReadBoundedJsonAsync<RelaySurfacePublishRequestDto>(ctx).ConfigureAwait(false);
            RelayStoreOutcome outcome = body is null
                ? RelayStoreOutcome.InvalidPayload
                : store.PublishSurfaceSlot(mailboxId, launchNonceB64, body);
            return MapStoreOutcome(ctx, outcome, () => Results.Json(new { published = true, relayEpoch = store.RelayEpochId }));
        });

        app.MapGet("/v1/mailboxes/{mailboxId}/surface/{launchNonceB64}", async (string mailboxId, string launchNonceB64, int? waitSeconds, HttpContext ctx) =>
        {
            string? cap = ctx.Request.Headers["X-Client-Cap"].FirstOrDefault();
            (RelayStoreOutcome outcome, SurfaceFrameDto? frame) = await store
                .WaitForSurfaceSlotAsync(mailboxId, launchNonceB64, cap, waitSeconds ?? 10, ctx.RequestAborted)
                .ConfigureAwait(false);
            return MapStoreOutcome(ctx, outcome, () => Results.Json(frame));
        });

        MapEventAndHostPollEndpoints(app, store);
    }

    private static void MapEventAndHostPollEndpoints(WebApplication app, EphemeralRelayStore store)
    {
        app.MapPost("/v1/mailboxes/{mailboxId}/events", async (string mailboxId, HttpContext ctx) =>
        {
            EventFrameDto? frame = await ReadBoundedJsonAsync<EventFrameDto>(ctx).ConfigureAwait(false);
            string? cap = ctx.Request.Headers["X-Client-Cap"].FirstOrDefault();
            (RelayStoreOutcome outcome, RelayMailboxReceiptDto? receipt) = store.EnqueueClientEvent(mailboxId, cap, frame);
            return MapStoreOutcome(ctx, outcome, () => Results.Accepted(value: new
            {
                accepted = true,
                seq = frame!.Seq,
                durableAckSeq = receipt!.DurableAckSeq,
                status = receipt.Status,
            }));
        });

        app.MapPost("/v1/mailboxes/{mailboxId}/ack", async (string mailboxId, HttpContext ctx) =>
        {
            if (!RequireHostAuth(ctx, store))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            RelayMailboxAckRequestDto? body = await ReadBoundedJsonAsync<RelayMailboxAckRequestDto>(ctx).ConfigureAwait(false);
            RelayStoreOutcome outcome = body is null
                ? RelayStoreOutcome.InvalidPayload
                : store.PublishMailboxAck(mailboxId, body);
            return MapStoreOutcome(ctx, outcome, () => Results.Json(new { acked = true, relayEpoch = store.RelayEpochId }));
        });

        app.MapGet("/v1/mailboxes/{mailboxId}/receipt", (string mailboxId, HttpContext ctx) =>
        {
            string? cap = ctx.Request.Headers["X-Client-Cap"].FirstOrDefault();
            (RelayStoreOutcome outcome, RelayMailboxReceiptDto? receipt) = store.ReadMailboxReceipt(mailboxId, cap);
            if (outcome == RelayStoreOutcome.Ok && receipt is not null)
            {
                bool isConflictOrGap = string.Equals(receipt.Outcome, "gap_detected", StringComparison.Ordinal)
                    || string.Equals(receipt.Outcome, "conflict_needs_resync", StringComparison.Ordinal);
                return isConflictOrGap
                    ? Results.Json(receipt, statusCode: StatusCodes.Status409Conflict)
                    : Results.Json(receipt);
            }

            return MapStoreOutcome(ctx, outcome, static () => Results.NoContent());
        });

        app.MapGet("/v1/host/events", async (long? ackRelaySeq, string? epoch, int? waitSeconds, HttpContext ctx) =>
        {
            if (!RequireHostAuth(ctx, store))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            RelayHostPollResponseDto poll = await store
                .PollHostEventsAsync(ackRelaySeq ?? 0L, epoch, waitSeconds ?? 25, ctx.RequestAborted)
                .ConfigureAwait(false);
            return Results.Json(poll);
        });
    }

    private static bool RequireHostAuth(HttpContext ctx, EphemeralRelayStore store) =>
        store.VerifyHostAuthorizationHeader(ctx.Request.Headers.Authorization.FirstOrDefault());

    private static async Task<TPayload?> ReadBoundedJsonAsync<TPayload>(HttpContext ctx)
        where TPayload : class
    {
        try
        {
            return await JsonSerializer
                .DeserializeAsync<TPayload>(ctx.Request.Body, cancellationToken: ctx.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException or IOException)
        {
            return null;
        }
    }

    private static IResult MapStoreOutcome(HttpContext ctx, RelayStoreOutcome outcome, Func<IResult> onOk)
    {
        switch (outcome)
        {
            case RelayStoreOutcome.Ok:
                return onOk();
            case RelayStoreOutcome.Pending:
                return Results.NoContent();
            case RelayStoreOutcome.NotFound:
                return Results.StatusCode(StatusCodes.Status404NotFound);
            case RelayStoreOutcome.Forbidden:
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            case RelayStoreOutcome.BackpressureQuotaExceeded:
                ctx.Response.Headers["Retry-After"] = "5";
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            default:
                return Results.StatusCode(StatusCodes.Status400BadRequest);
        }
    }
}
