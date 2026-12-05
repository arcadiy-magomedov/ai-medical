using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Observability;
using AiMedical.Domain.Ui;
using Microsoft.Extensions.Options;

namespace AiMedical.Bot.Host.MiniApp.Relay;

/// <summary>
/// Outbound HTTPS implementation of <see cref="IMiniAppRelayClient"/> using <c>Authorization: Bearer &lt;HostPublishToken&gt;</c>
/// with zero inbound ports and full credential redaction on transport errors.
/// </summary>
internal sealed class HttpMiniAppRelayClient : IMiniAppRelayClient
{
    private readonly HttpClient _httpClient;
    private readonly IOptions<MiniAppOptions> _options;
    private readonly BotSecretRedactor _redactor;

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpMiniAppRelayClient"/> class.
    /// </summary>
    public HttpMiniAppRelayClient(
        HttpClient httpClient,
        IOptions<MiniAppOptions> options,
        BotSecretRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(redactor);

        _httpClient = httpClient;
        _options = options;
        _redactor = redactor;
    }

    /// <inheritdoc />
    public async Task<string?> ProvisionMailboxAsync(
        string mailboxId,
        RelayProvisionMailboxRequestDto request,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mailboxId);
        ArgumentNullException.ThrowIfNull(request);

        using HttpRequestMessage msg = CreateAuthorizedRequest(
            HttpMethod.Put,
            $"/v1/mailboxes/{Uri.EscapeDataString(mailboxId)}");
        msg.Content = JsonContent.Create(request);

        using HttpResponseMessage resp = await SendRedactedAsync(msg, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return TryReadRelayEpochHeader(resp);
    }

    /// <inheritdoc />
    public async Task DeleteMailboxAsync(string mailboxId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mailboxId);
        using HttpRequestMessage msg = CreateAuthorizedRequest(
            HttpMethod.Delete,
            $"/v1/mailboxes/{Uri.EscapeDataString(mailboxId)}");
        using HttpResponseMessage resp = await SendRedactedAsync(msg, ct).ConfigureAwait(false);
        if ((int)resp.StatusCode != 404)
        {
            resp.EnsureSuccessStatusCode();
        }
    }

    /// <inheritdoc />
    public async Task PublishSurfaceAsync(
        string mailboxId,
        string launchNonceB64,
        RelaySurfacePublishRequestDto request,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mailboxId);
        ArgumentException.ThrowIfNullOrWhiteSpace(launchNonceB64);
        ArgumentNullException.ThrowIfNull(request);

        string path = $"/v1/mailboxes/{Uri.EscapeDataString(mailboxId)}/surface/{Uri.EscapeDataString(launchNonceB64)}";
        using HttpRequestMessage msg = CreateAuthorizedRequest(HttpMethod.Put, path);
        msg.Content = JsonContent.Create(request);

        using HttpResponseMessage resp = await SendRedactedAsync(msg, ct).ConfigureAwait(false);
        if ((int)resp.StatusCode != 404)
        {
            resp.EnsureSuccessStatusCode();
        }
    }

    /// <inheritdoc />
    public async Task PublishAckAsync(
        string mailboxId,
        RelayMailboxAckRequestDto request,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mailboxId);
        ArgumentNullException.ThrowIfNull(request);

        string path = $"/v1/mailboxes/{Uri.EscapeDataString(mailboxId)}/ack";
        using HttpRequestMessage msg = CreateAuthorizedRequest(HttpMethod.Post, path);
        msg.Content = JsonContent.Create(request);

        using HttpResponseMessage resp = await SendRedactedAsync(msg, ct).ConfigureAwait(false);
        if ((int)resp.StatusCode != 404)
        {
            resp.EnsureSuccessStatusCode();
        }
    }

    /// <inheritdoc />
    public async Task<RelayHostPollResponseDto> PollEventsAsync(
        long ackRelaySeq,
        string? knownEpoch,
        int waitSeconds,
        CancellationToken ct)
    {
        int clampedWait = Math.Clamp(waitSeconds, 0, 50);
        string epochParam = string.IsNullOrWhiteSpace(knownEpoch) ? string.Empty : $"&epoch={Uri.EscapeDataString(knownEpoch)}";
        string path = string.Create(
            CultureInfo.InvariantCulture,
            $"/v1/host/events?ackRelaySeq={ackRelaySeq}{epochParam}&waitSeconds={clampedWait}");

        using HttpRequestMessage msg = CreateAuthorizedRequest(HttpMethod.Get, path);
        using HttpResponseMessage resp = await SendRedactedAsync(msg, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        RelayHostPollResponseDto? body = await resp.Content
            .ReadFromJsonAsync<RelayHostPollResponseDto>(cancellationToken: ct)
            .ConfigureAwait(false);
        return body ?? new RelayHostPollResponseDto(TryReadRelayEpochHeader(resp) ?? string.Empty, []);
    }

    private HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string relativePath)
    {
        MiniAppOptions opts = _options.Value;
        string baseUrl = opts.EffectiveRelayBaseUrl
            ?? throw new InvalidOperationException("MiniAppOptions.EffectiveRelayBaseUrl is not configured.");
        string token = opts.HostPublishToken?.Trim()
            ?? throw new InvalidOperationException("MiniAppOptions.HostPublishToken is not configured.");

        var msg = new HttpRequestMessage(method, new Uri(baseUrl + relativePath, UriKind.Absolute));
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return msg;
    }

    private async Task<HttpResponseMessage> SendRedactedAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new HttpRequestException(_redactor.Redact(ex.Message), inner: null, ex.StatusCode);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(_redactor.Redact(ex.Message), ex);
        }
    }

    private static string? TryReadRelayEpochHeader(HttpResponseMessage response) =>
        response.Headers.TryGetValues("X-Relay-Epoch", out IEnumerable<string>? values)
            ? values.FirstOrDefault()
            : null;
}
