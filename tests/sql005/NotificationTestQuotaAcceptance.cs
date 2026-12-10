using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ChapGiti.Application.Notifications;
using ChapGiti.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChapGiti.SqlAcceptanceTests;

internal static class NotificationTestQuotaAcceptance
{
    private const string Route = "admin/notifications/test";

    public static async Task Run(IsolatedDatabase database, AcceptanceChecks checks, string orderCode, AcceptanceHost normal, HttpClient normalAdmin, Guid normalDevice)
    {
        async Task ExpireQuotas(int seconds) => await database.Write(
            "UPDATE dbo.Rate_Limits SET expires=DATEDIFF_BIG(millisecond,CONVERT(datetime2,'19700101'),SYSUTCDATETIME())+@p0 WHERE [key] LIKE 'notification-test-send-%'", seconds * 1000);

        static object Sms(Guid? key = null) => new { channel = "sms", requestId = key ?? Guid.NewGuid() };
        static object Push(Guid device) => new { channel = "push", deviceId = device, requestId = Guid.NewGuid() };
        async Task ExpectLimit(HttpClient client, object body, int minimum, int maximum)
        {
            using var response = await client.PostAsJsonAsync("/api/" + Route, body);
            var json = await response.Content.ReadFromJsonAsync<JsonObject>();
            var seconds = json?["retryAfterSeconds"]?.GetValue<int>();
            checks.Check(response.StatusCode == HttpStatusCode.TooManyRequests && json?["code"]?.ToString() == "RATE_LIMITED" &&
                seconds is int retry && retry >= minimum && retry <= maximum && response.Headers.RetryAfter?.Delta?.TotalSeconds == retry,
                "429 reports the same accurate remaining window in JSON and Retry-After");
        }

        await ExpireQuotas(-5);
        var normalTest = await checks.Request(normalAdmin, "POST", Route, Sms());
        for (var i = 0; i < 2; i++)
            await checks.Request(normalAdmin, "POST", Route, Sms());
        await ExpectLimit(normalAdmin, Sms(), 885, 900);
        for (var i = 0; i < 3; i++)
            await checks.Request(normalAdmin, "POST", Route, Push(normalDevice));
        await ExpectLimit(normalAdmin, Push(normalDevice), 885, 900);
        checks.Check(true, "ordinary profile retains three per channel in fifteen minutes");
        using var anotherAdmin = normal.Client();
        await checks.Request(anotherAdmin, "POST", "auth/login", new { username = "admin", password = OrderWorkflowFixtures.Password });
        var otherTest = await checks.Request(anotherAdmin, "GET", Route + "/" + normalTest["testId"], expected:404);
        checks.Check(otherTest["code"]?.ToString() == "RESOURCE_NOT_FOUND", "a different admin session cannot read the test status");

        await ExpireQuotas(-5);
        var transports = new SmartNotificationTransports(new("push"), new("sms"));
        await using var acceptance = await AcceptanceHost.Start(database, transports, notificationAcceptance: true);
        using var admin = acceptance.Client();
        var policy = new DeliveryPolicy { PushEnabled = true, SmsEnabled = true, AdminPhone = OrderWorkflowFixtures.OtherPhone };
        await checks.Request(admin, "POST", "auth/login", new { username = "admin", password = OrderWorkflowFixtures.Password });
        await checks.Request(admin, "PUT", "admin/notifications/settings", policy);
        for (var i = 0; i < 4; i++)
        {
            await checks.Request(admin, "POST", Route, Sms(), expected:503);
            await checks.Request(admin, "POST", Route, new { channel = "sms", deviceId = Guid.NewGuid() }, expected:400);
        }
        acceptance.ConfigureSmsTestOrder(orderCode);
        var distinctRequest = Guid.NewGuid();
        var repeated = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => checks.Request(admin, "POST", Route, Sms(distinctRequest))));
        var id = repeated[0]["testId"]!.GetValue<long>();
        checks.Check(repeated.All(x => x["testId"]!.GetValue<long>() == id), "three concurrent clicks with one key register exactly one test");
        await checks.Request(anotherAdmin, "GET", Route + "/" + id, expected:404);

        var subscriber = Guid.NewGuid();
        const string devices = "admin/notifications/devices";
        var device = Guid.Parse((await checks.Request(admin, "POST", devices, new { subscriberId = subscriber }))["id"]!.ToString());
        await checks.Request(admin, "POST", devices + "/" + device + "/approve", new {});
        using (var worker = new NotificationWorker(acceptance.Services.GetRequiredService<IServiceScopeFactory>(),
            acceptance.Services.GetRequiredService<NotificationChannels>(), NullLogger<NotificationWorker>.Instance))
        {
            for (var i = 0; i < 60 && await worker.ProcessOne(default); i++) { }
        }
        var challenge = transports.Push.Messages.Single(m => m.Address == subscriber.ToString());
        var proof = Uri.UnescapeDataString(challenge.Path.Split("&proof=")[1]);
        await checks.Request(admin, "POST", devices + "/" + device + "/confirm", new { proof });

        for (var i = 0; i < 9; i++)
            await checks.Request(admin, "POST", Route, Sms());
        await ExpectLimit(admin, Sms(), 280, 300);
        var replay = await checks.Request(admin, "POST", Route, Sms(distinctRequest));
        checks.Check(replay["testId"]!.GetValue<long>() == id, "response-loss replay returns the original job even when SMS quota is full");
        for (var i = 0; i < 10; i++)
            await checks.Request(admin, "POST", Route, Push(device));
        await ExpectLimit(admin, Push(device), 280, 300);
        var tally = await database.Read("SELECT Channel,COUNT_BIG(*) n FROM dbo.Notification_Outbox WHERE Purpose='test' AND SessionId=(SELECT SessionId FROM dbo.Notification_Outbox WHERE Id=@p0) GROUP BY Channel HAVING COUNT_BIG(*)<>10", id);
        checks.Check(tally == null, "exactly ten jobs per channel were queued despite invalid requests, duplicate posts and rate-limited posts");

        await ExpireQuotas(24);
        await ExpectLimit(admin, Sms(), 18, 24);
        await ExpireQuotas(-5);
        await checks.Request(admin, "POST", Route, Sms());
        await checks.Request(admin, "PUT", "admin/notifications/settings", policy with { DailySmsLimit = 0 });
        var cap = await checks.Request(admin, "POST", Route, Sms(), expected:409);
        checks.Check(cap["code"]?.ToString() == "NOTIFICATION_TEST_DAILY_LIMIT", "the daily SMS cap still prevails after the short window resets");

        for (var i = 0; i < 60; i++) await checks.Request(admin, "POST", Route, new { channel = "invalid" }, expected:400);
        await ExpectLimit(admin, new { channel = "invalid" }, 280, 300);
        checks.Check(true, "separate abuse limiter still throttles invalid requests");
    }
}
