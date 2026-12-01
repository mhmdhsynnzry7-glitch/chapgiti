using ChapGiti.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ChapGiti.Infrastructure.Messaging;

internal sealed class NotificationWorker(IServiceScopeFactory scopes, NotificationChannels channels, ILogger<NotificationWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!channels.Push && !channels.Sms)
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await ProcessOne(stoppingToken))
                    continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { log.LogWarning("Notification worker paused after {ErrorType}", e.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }
    internal async Task<bool> ProcessOne(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<NotificationDeliveryStore>();
        if (!await store.HasDueWork(token))
            return false;
        var work = await store.Reserve();
        if (work == null)
            return false;
        if (work.Claim == Guid.Empty || !await store.CanSend(work))
            return true;
        var provider = scope.ServiceProvider.GetServices<INotificationTransport>().Single(t => t.Channel == work.Channel);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        DeliveryResult result;
        try
        {
            result = work.Receipt is string id ? await provider.Status(id, timeout.Token) : await provider.Send(work.Message!, timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            result = new(DeliveryOutcome.Unknown, ErrorCode: "OUTCOME_UNKNOWN");
        }
        await store.Finish(work, result);
        return true;
    }
}
