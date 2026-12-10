using ChapGiti.Application.Common;
using ChapGiti.Application.Notifications;
using ChapGiti.Application.Features;
using ChapGiti.Domain.Notifications;
using ChapGiti.Infrastructure.Persistence;
using ChapGiti.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChapGiti.SqlAcceptanceTests;

internal static class LocalNotificationRuntimeAcceptance
{
    internal static async Task Run(IsolatedDatabase database, OrderWorkflowFixtures fixtures, AcceptanceChecks checks, string historicalOrder)
    {
        // Previous profiles exercise enrollment limits in this same disposable fixture.
        await database.Write("UPDATE dbo.Rate_Limits SET expires=0 WHERE [key] LIKE 'notification-enroll:%' OR [key] LIKE 'notification-confirm:%' OR [key] LIKE 'notification-owner-approval:%'");
        const string test = "admin/notifications/test";
        const string devices = "admin/notifications/devices";
        var order = await fixtures.LegacyOrder("review", null, modern: true);
        await database.Write("UPDATE dbo.Orders SET title=N'[UAT-PRE] Synthetic SMS test' WHERE id=@p0", order);
        var code = (await database.Read("SELECT code FROM dbo.Orders WHERE id=@p0", order))!.Str("code");
        var transports = new SmartNotificationTransports(new("push"), new("sms"));
        await using var host = await AcceptanceHost.Start(database, transports, localLive: true);
        using var worker = new NotificationWorker(host.Services.GetRequiredService<IServiceScopeFactory>(),
            host.Services.GetRequiredService<NotificationChannels>(), NullLogger<NotificationWorker>.Instance);
        using var admin = host.Client();
        using var customer = host.Client();
        await checks.Request(admin, "POST", "auth/login", new { username = "admin", password = OrderWorkflowFixtures.Password });
        await checks.Request(customer, "POST", "customer/login", new { phone = OrderWorkflowFixtures.Phone, password = OrderWorkflowFixtures.Password });
        var policy = new DeliveryPolicy { PushEnabled = true, SmsEnabled = true, AdminPhone = OrderWorkflowFixtures.OtherPhone };
        await checks.Request(admin, "PUT", "admin/notifications/settings", policy);
        var local = host.Services.GetRequiredService<NotificationChannels>();
        checks.Check(local.LocalLive && local.Push && local.Sms && !local.Simulated, "verified regular Development enables both explicitly authorized providers");
        var pending = (await database.Read("SELECT COUNT_BIG(*) n FROM dbo.Notification_Outbox WHERE State IN ('pending','retry')"))!.Num("n");
        checks.Check(pending > 0 && !await worker.ProcessOne(default), "local Live worker ignores pre-existing mock and historical jobs");

        await checks.Request(customer, "GET", "admin/notifications/test-orders", expected:401);
        var candidates = (await checks.Request(admin, "GET", "admin/notifications/test-orders")).AsArray();
        checks.Check(candidates.Any(item => item?["id"]?.ToString() == order && item.AsObject().Count == 2) &&
            candidates.All(item => item?["id"]?.ToString() != historicalOrder), "only explicitly marked orders expose their ID and tracking code to the admin selector");
        await checks.Request(admin, "POST", test, new { channel = "sms" }, expected:503);
        await checks.Request(admin, "POST", test, new { channel = "sms", orderId = historicalOrder }, expected:503);
        var key = Guid.NewGuid();
        var request = new { channel = "sms", orderId = order, requestId = key };
        var job = (await checks.Request(admin, "POST", test, request))["testId"]!.GetValue<long>();
        var duplicate = await checks.Request(admin, "POST", test, request);
        checks.Check(duplicate["testId"]!.GetValue<long>() == job, "manual SMS retry with the same selection shares one outbox job");
        await checks.Request(admin, "POST", test, new { channel = "sms", orderId = historicalOrder, requestId = key }, expected:409);
        await database.Write("""
            INSERT dbo.Notification_Outbox (DeviceId,SessionId,Channel,State,Purpose,DispatchKey,CreatedAt,DueAt,ExpiresAt,Attempts)
            SELECT DeviceId,SessionId,Channel,'pending',Purpose,DispatchKey + '/stale',DATEADD(second,-900,CreatedAt),DueAt,ExpiresAt,0
            FROM dbo.Notification_Outbox WHERE Id=@p0
            """, job);
        checks.Check(await worker.ProcessOne(default) && !await worker.ProcessOne(default), "only the fresh local job reaches the worker and previously authorized local jobs are not replayed");
        checks.Check(transports.Sms.Messages.Single() is { } sent && sent.Address == OrderWorkflowFixtures.OtherPhone &&
            sent.Sms == new OrderSms(OrderSmsTemplate.NEW_ORDER, code),
            "real local application path passes only the selected real tracking code and the authorized admin number to its transport");
        var outcome = await checks.Request(admin, "GET", test + "/" + job);
        checks.Check(outcome["providerReceipt"] != null && outcome["accepted"]!.GetValue<bool>() && !outcome["delivered"]!.GetValue<bool>() &&
            outcome["startedAt"]?.ToString().EndsWith("Z", StringComparison.Ordinal) == true, "local test reports provider receipt and UTC attempt time independently of handset delivery");

        // The allowlist in this fixture belongs to the second customer. Use the real
        // publisher, SQL unit of work and worker, with recording transports only.
        var allowedOrder = await fixtures.LegacyOrder("ready", null, modern: true, owner: fixtures.Other);
        var readyCode = (await database.Read("SELECT code FROM dbo.Orders WHERE id=@p0", allowedOrder))!.Str("code");
        async Task PublishReady(string orderId, string owner, string eventId)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<SqlStore>();
            await database.Guard(store);
            await store.Transaction(async () => {
                await scope.ServiceProvider.GetRequiredService<NotificationPublisher>()
                    .Publish(new(NotificationEvent.OrderReady, eventId, orderId, owner));
                return true;
            });
        }
        var readyId = Guid.NewGuid().ToString();
        await PublishReady(allowedOrder, fixtures.Other, readyId);
        await PublishReady(allowedOrder, fixtures.Other, readyId);
        await PublishReady(order, fixtures.Owner, Guid.NewGuid().ToString());
        var skipped = await database.Read("""
            SELECT COUNT(*) n FROM dbo.Notification_Outbox q JOIN dbo.Notifications n ON n.id=q.NotificationId
            WHERE n.entity_id=@p0 AND n.event_type='order.ready' AND q.ErrorCode='NO_REGISTERED_DEVICE' AND q.Attempts=0
            """, allowedOrder);
        checks.Check(skipped!.Num("n")==1, "missing customer device is diagnosed independently of ready SMS");
        checks.Check(await worker.ProcessOne(default) && !await worker.ProcessOne(default) && transports.Sms.Messages.Count == 2 &&
            transports.Sms.Messages.Last().Sms == new OrderSms(OrderSmsTemplate.ORDER_READY, readyCode) &&
            transports.Sms.Messages.Last().Address == OrderWorkflowFixtures.OtherPhone,
            "a newly committed, duplicated ready event sends exactly one real-path ready template to the allowlisted phone without a device");
        var subscriber = Guid.NewGuid();
        await checks.Request(customer, "POST", "customer/notifications/devices", new { subscriberId = subscriber }, expected:403);
        var candidate = (await checks.Request(admin, "POST", devices, new { subscriberId = subscriber }))["id"]!.ToString();
        checks.Check(!await worker.ProcessOne(default), "no local proof challenge is dispatched before administrator approval");
        await checks.Request(admin, "POST", devices + "/" + candidate + "/approve", new {});
        checks.Check(await worker.ProcessOne(default), "approved local push challenge reaches the mock provider");
        var proof = Uri.UnescapeDataString(transports.Push.Messages.Single().Path.Split("&proof=")[1]);
        await checks.Request(admin, "POST", devices + "/" + candidate + "/confirm", new { proof });
        await checks.Request(admin, "POST", test, new { channel = "push", deviceId = candidate });
        checks.Check(await worker.ProcessOne(default) && transports.Push.Messages.Count == 2 &&
            transports.Push.Messages.All(message => message.Address == subscriber.ToString()),
            "local administrator self-test is restricted to their approved device");
        using var allowedCustomer = host.Client();
        await checks.Request(allowedCustomer, "POST", "customer/login", new { phone = OrderWorkflowFixtures.OtherPhone, password = OrderWorkflowFixtures.Password });
        const string customerDevices = "customer/notifications/devices";
        var approvedCustomerSubscriber = Guid.NewGuid();
        var ownDevice = (await checks.Request(allowedCustomer, "POST", customerDevices, new { subscriberId = approvedCustomerSubscriber }))["id"]!.ToString();
        checks.Check(!await worker.ProcessOne(default), "local customer subscription waits for explicit device approval");
        await checks.Request(admin, "POST", devices + "/" + ownDevice + "/approve", new {});
        checks.Check(await worker.ProcessOne(default), "local customer receives the approved device challenge");
        var customerProof = Uri.UnescapeDataString(transports.Push.Messages.Last().Path.Split("&proof=")[1]);
        await checks.Request(customer, "POST", customerDevices + "/" + ownDevice + "/confirm", new { proof = customerProof }, expected:400);
        await checks.Request(allowedCustomer, "POST", customerDevices + "/" + ownDevice + "/confirm", new { proof = customerProof });
        await PublishReady(allowedOrder, fixtures.Other, Guid.NewGuid().ToString());
        checks.Check(await worker.ProcessOne(default) && await worker.ProcessOne(default) &&
            transports.Push.Messages.Last().Address == approvedCustomerSubscriber.ToString() &&
            transports.Push.Messages.Last().Path == "/account/orders/" + allowedOrder,
            "business push targets the authorized customer device and links to the order");
        await checks.Request(allowedCustomer, "POST", "customer/logout");
        await checks.Request(allowedCustomer, "POST", "customer/login", new { phone = OrderWorkflowFixtures.OtherPhone, password = OrderWorkflowFixtures.Password });
        var afterLogout = await checks.Request(allowedCustomer, "GET", customerDevices);
        checks.Check(!afterLogout["devices"]!.AsArray().Any(d => d!["active"]!.GetValue<bool>()), "logout prevents reuse of an old session's device");

    }
}
