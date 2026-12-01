using System.Text.Json.Nodes;
using ChapGiti.Application.Common;
using ChapGiti.Application.Notifications;
using ChapGiti.Infrastructure.Messaging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChapGiti.SqlAcceptanceTests;

// Exists only in the disposable acceptance host with recording transports. Chrome never receives the probe key.
internal static class PresenceBrowserProbe
{
    internal static void Map(WebApplication app, IsolatedDatabase database, SmartNotificationTransports channels, string key)
    {
        app.MapPost("/__fixture/support-presence", async (HttpContext http) =>
        {
            if (http.Request.Headers["X-Fixture-Key"] != key) return Results.NotFound();
            var body = await JsonNode.ParseAsync(http.Request.Body);
            if (!Guid.TryParse(body?["ticket"]?.ToString(), out var ticketId)) return Results.BadRequest();
            var ticket = ticketId.ToString();
            var row = await database.Read("SELECT customer_id FROM dbo.Tickets WHERE id=@p0 AND subject='Smart presence Chrome fixture'", ticket);
            if (row == null) return Results.NotFound();
            var eventKey = "ticket.message:" + (Guid.TryParse(body?["message"]?.ToString(), out var id) ? id.ToString() : "");
            if (body?["drain"]?.GetValue<bool>() == true)
            {
                await database.Write("""
                    UPDATE q SET DueAt=SYSUTCDATETIME() FROM dbo.Notification_Outbox q
                    JOIN dbo.Notifications n ON n.id=q.NotificationId
                    WHERE n.entity_id=@p0 AND n.dedupe_key=@p1 AND q.State IN ('pending','retry')
                    """, ticket, eventKey);
                using var worker = new NotificationWorker(app.Services.GetRequiredService<IServiceScopeFactory>(),
                    app.Services.GetRequiredService<NotificationChannels>(), NullLogger<NotificationWorker>.Instance);
                for (var i = 0; await worker.ProcessOne(default); i++)
                    if (i >= 100) throw new InvalidOperationException("Mock outbox failed to settle");
            }
            var presence = app.Services.GetRequiredService<IConversationPresence>();
            var jobs = await database.Read("""
                SELECT COUNT(*) jobs, COUNT(CASE WHEN q.State IN ('accepted','delivered') THEN 1 END) sent,
                  COUNT(CASE WHEN q.State IN ('pending','retry') THEN 1 END) pending,
                  COUNT(CASE WHEN q.ErrorCode='CONVERSATION_READ' THEN 1 END) seen,
                  COUNT(CASE WHEN q.ErrorCode='RECIPIENT_ACTIVE' THEN 1 END) active,
                  COUNT(CASE WHEN q.ErrorCode='COALESCED' THEN 1 END) coalesced,
                  COUNT(CASE WHEN q.Channel='sms' THEN 1 END) sms
                FROM dbo.Notification_Outbox q JOIN dbo.Notifications n ON n.id=q.NotificationId
                WHERE n.entity_id=@p0 AND n.dedupe_key=@p1
                """, ticket, eventKey);
            var notice = await database.Read("SELECT id FROM dbo.Notifications WHERE entity_kind='ticket' AND entity_id=@p0 AND dedupe_key=@p1", ticket, eventKey);
            return Results.Json(new {
                noticeId = notice?.Str("id"),
                customer = presence.For(new("customer", row.Str("customer_id")), ticket).ToString(),
                admin = presence.For(new("admin", OrderWorkflowFixtures.Administrator), ticket).ToString(),
                jobs, sends = channels.Push.Messages.Count(m => m.Path.EndsWith("/" + ticket, StringComparison.Ordinal))
            });
        });
    }
}
