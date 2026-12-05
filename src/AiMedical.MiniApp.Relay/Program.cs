using AiMedical.MiniApp.Relay;

string? hostToken = Environment.GetEnvironmentVariable("RELAY__HOSTPUBLISHTOKEN")
    ?? Environment.GetEnvironmentVariable("AIMED__MINIAPP__HOSTPUBLISHTOKEN");

if (string.IsNullOrWhiteSpace(hostToken) || hostToken.Trim().Length < 24)
{
    throw new InvalidOperationException(
        "RELAY__HOSTPUBLISHTOKEN (minimum 24 characters) must be configured before starting AiMedical.MiniApp.Relay.");
}

var relayOptions = new RelayServerOptions
{
    HostPublishToken = hostToken.Trim(),
    AllowedOrigin = Environment.GetEnvironmentVariable("RELAY__ALLOWEDORIGIN"),
    StaticWebRootPath = Environment.GetEnvironmentVariable("RELAY__STATICWEBROOT"),
};

var app = RelayWebAppFactory.CreateApp(relayOptions, args);
await using (app.ConfigureAwait(false))
{
    await app.RunAsync().ConfigureAwait(false);
}
