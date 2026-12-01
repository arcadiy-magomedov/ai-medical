using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using AiMedical.Grounding.Configuration;

namespace AiMedical.Grounding.Resilience;

/// <summary>
/// Executes read-only HTTPS GET requests with deterministic <see cref="TimeProvider"/> timeouts,
/// bounded <c>429</c>/<c>503</c> <c>Retry-After</c> backoff, and response size caps.
/// </summary>
internal sealed class GroundingHttpExecutor
{
    private const string DefaultUserAgent = "AiMedical-Grounding/1.0 (zero-phi-consensus-client)";
    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly GroundingConnectorOptions _options;

    public GroundingHttpExecutor(
        HttpClient httpClient,
        TimeProvider timeProvider,
        GroundingConnectorOptions options)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);

        _httpClient = httpClient;
        _timeProvider = timeProvider;
        _options = options;
    }

    public async Task<byte[]> GetBytesWithRetryAsync(
        Uri requestUri,
        string acceptMediaType,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(requestUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(acceptMediaType);
        EnsureHttpsRequestUri(requestUri);

        int maxAttempts = Math.Max(1, _options.MaxRetryAttempts + 1);
        Exception? lastTransientException = null;

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                (byte[]? payload, TimeSpan? retryAfterDelay) = await TryExecuteSingleAttemptAsync(
                    requestUri,
                    acceptMediaType,
                    attempt,
                    maxAttempts,
                    ct).ConfigureAwait(false);

                if (payload is not null)
                {
                    return payload;
                }

                await Task.Delay(retryAfterDelay!.Value, _timeProvider, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                lastTransientException = new TimeoutException(
                    $"Upstream biomedical request to '{requestUri.Host}' exceeded the {_options.PerAttemptTimeout.TotalMilliseconds} ms attempt timeout.",
                    ex);

                if (attempt + 1 < maxAttempts)
                {
                    await Task.Delay(ComputeJitteredBackoff(attempt), _timeProvider, ct).ConfigureAwait(false);
                }
            }
            catch (HttpRequestException ex) when (IsTransientHttpException(ex) && attempt + 1 < maxAttempts)
            {
                lastTransientException = ex;
                await Task.Delay(ComputeJitteredBackoff(attempt), _timeProvider, ct).ConfigureAwait(false);
            }
        }

        throw new HttpRequestException(
            $"Upstream biomedical request to '{requestUri.Host}' failed after {maxAttempts} attempts.",
            lastTransientException);
    }

    private static void EnsureHttpsRequestUri(Uri requestUri)
    {
        if (!requestUri.IsAbsoluteUri || !string.Equals(requestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Grounding connectors strictly require absolute HTTPS URIs, but received scheme '{requestUri.Scheme}'.");
        }
    }

    private async Task<(byte[]? Payload, TimeSpan? RetryDelay)> TryExecuteSingleAttemptAsync(
        Uri requestUri,
        string acceptMediaType,
        int attempt,
        int maxAttempts,
        CancellationToken ct)
    {
        using var attemptCts = new CancellationTokenSource(_options.PerAttemptTimeout, _timeProvider);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, attemptCts.Token);
        using var request = CreateGetRequest(requestUri, acceptMediaType);
        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token)
            .ConfigureAwait(false);

        if (response.IsSuccessStatusCode)
        {
            byte[] bytes = await ReadBoundedContentAsync(response.Content, _options.MaxResponseBytes, linkedCts.Token)
                .ConfigureAwait(false);
            return (bytes, null);
        }

        if (IsTransientStatusCode(response.StatusCode) && attempt + 1 < maxAttempts)
        {
            return (null, ResolveRetryDelay(response.Headers.RetryAfter, attempt));
        }

        throw new HttpRequestException(
            $"Upstream biomedical endpoint '{requestUri.Host}' returned HTTP {(int)response.StatusCode} ({response.StatusCode}).",
            inner: null,
            statusCode: response.StatusCode);
    }

    private static HttpRequestMessage CreateGetRequest(Uri requestUri, string acceptMediaType)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptMediaType));
        request.Headers.UserAgent.TryParseAdd(DefaultUserAgent);
        return request;
    }

    private static bool IsTransientStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout
            or HttpStatusCode.RequestTimeout;

    private static bool IsTransientHttpException(HttpRequestException exception) =>
        exception.StatusCode is null || IsTransientStatusCode(exception.StatusCode.Value);

    private static async Task<byte[]> ReadBoundedContentAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken ct)
    {
        long? declaredLength = content.Headers.ContentLength;
        if (declaredLength.HasValue && declaredLength.Value > maxBytes)
        {
            throw new HttpRequestException($"Upstream response length ({declaredLength.Value} bytes) exceeds configured limit ({maxBytes} bytes).");
        }

        Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var memoryStream = new MemoryStream(
                declaredLength.HasValue && declaredLength.Value >= 0
                    ? (int)Math.Min(declaredLength.Value, maxBytes)
                    : 4096);

            byte[] buffer = new byte[8192];
            int totalRead = 0;

            while (true)
            {
                int bytesRead = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    break;
                }

                totalRead += bytesRead;
                if (totalRead > maxBytes)
                {
                    throw new HttpRequestException($"Upstream response stream exceeded configured limit ({maxBytes} bytes).");
                }

                await memoryStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
            }

            return memoryStream.ToArray();
        }
    }

    private TimeSpan ResolveRetryDelay(RetryConditionHeaderValue? retryAfter, int attempt)
    {
        if (retryAfter is not null)
        {
            if (retryAfter.Delta.HasValue)
            {
                return ClampDelay(retryAfter.Delta.Value);
            }

            if (retryAfter.Date.HasValue)
            {
                TimeSpan delta = retryAfter.Date.Value - _timeProvider.GetUtcNow();
                return ClampDelay(delta);
            }
        }

        return ComputeJitteredBackoff(attempt);
    }

    private TimeSpan ComputeJitteredBackoff(int attempt)
    {
        int shift = Math.Clamp(attempt, 0, 6);
        double baseMilliseconds = Math.Max(10.0, _options.InitialRetryDelay.TotalMilliseconds) * (1 << shift);
        int jitterMilliseconds = RandomNumberGenerator.GetInt32(0, 75);
        TimeSpan candidate = TimeSpan.FromMilliseconds(baseMilliseconds + jitterMilliseconds);
        return ClampDelay(candidate);
    }

    private TimeSpan ClampDelay(TimeSpan candidate)
    {
        if (candidate <= TimeSpan.Zero)
        {
            return TimeSpan.FromMilliseconds(10);
        }

        return candidate > _options.MaxRetryDelay ? _options.MaxRetryDelay : candidate;
    }
}
