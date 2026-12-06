namespace ChapGiti.Infrastructure.Messaging;

// The outer HttpClient sees the fixed, keyless URI. The primary socket transport has HTTP diagnostic
// spans disabled. Never attach a payload/URI logger beneath this boundary.
internal sealed class ConsoleSmsRequestHandler(NotificationChannels options, HttpMessageHandler primary) : DelegatingHandler(primary)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var safeUri = request.RequestUri;
        if (safeUri?.AbsoluteUri != MelipayamakNotificationTransport.SharedEndpoint ||
            request.Method != HttpMethod.Post || options.ConsoleKey is not { } key)
            throw new HttpRequestException("Console Shared request unavailable.");

        try
        {
            request.RequestUri = new Uri(safeUri.AbsoluteUri + Uri.EscapeDataString(key));
            return await base.SendAsync(request, token);
        }
        catch (OperationCanceledException)
        {
            throw new OperationCanceledException("Console Shared request cancelled.", token);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            throw new HttpRequestException("Console Shared transport failed.");
        }
        finally
        {
            request.RequestUri = safeUri;
        }
    }
}
