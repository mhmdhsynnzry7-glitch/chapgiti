namespace ChapGiti.Infrastructure.Messaging;

// The outer HttpClient sees the fixed, keyless URI. The primary socket transport has HTTP diagnostic
// spans disabled. Never attach a payload/URI logger beneath this boundary.
internal sealed class ConsoleSmsRequestHandler(string endpoint, Func<string?> getKey, HttpMessageHandler primary) : DelegatingHandler(primary)
{
    internal ConsoleSmsRequestHandler(NotificationChannels options, HttpMessageHandler primary)
        : this(MelipayamakNotificationTransport.SharedEndpoint, () => options.ConsoleKey, primary) { }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var safeUri = request.RequestUri;
        if (safeUri?.AbsoluteUri != endpoint ||
            request.Method != HttpMethod.Post || getKey() is not { Length: > 0 } key)
            throw new HttpRequestException("Console SMS request unavailable.");

        try
        {
            request.RequestUri = new Uri(safeUri.AbsoluteUri + Uri.EscapeDataString(key));
            return await base.SendAsync(request, token);
        }
        catch (OperationCanceledException)
        {
            throw new OperationCanceledException("Console SMS request cancelled.", token);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            throw new HttpRequestException("Console SMS transport failed.");
        }
        finally
        {
            request.RequestUri = safeUri;
        }
    }
}
