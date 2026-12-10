using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ChapGiti.Application.Common;
using ChapGiti.Application.Notifications;

namespace ChapGiti.AuthenticationTests;

internal static class NotificationManualApiScenarios
{
    internal static async Task Run(Action<bool,string> check)
    {
        foreach (var local in new[] { false, true })
        {
            var management = new Management(local);
            await using var host = await TestApiHost.Start(notifications: management);
            HttpClient Client()
            {
                var client = new HttpClient(new HttpClientHandler { UseCookies = true }) { BaseAddress = new Uri(host.Origin) };
                client.DefaultRequestHeaders.Add("Origin", host.Origin);
                return client;
            }
            using var admin = Client();
            using var guest = Client();
            using var denied = await guest.GetAsync("/api/admin/notifications/test-orders");
            check(denied.StatusCode == HttpStatusCode.Unauthorized, "test-order selector requires a separate administrator session");
            using var login = await admin.PostAsJsonAsync("/api/auth/login", new { username = "admin", password = AuthFixture.Password });
            check(login.IsSuccessStatusCode, "administrator fixture signs in for notification test commands");
            var orders = await admin.GetFromJsonAsync<JsonArray>("/api/admin/notifications/test-orders");
            check(orders?.Count == 1 && orders[0]!["code"]?.ToString() == "UAT-TEMPLATE-01", "the approved order code is available in the admin selector");

            async Task<HttpResponseMessage> Send(string channel = "sms", Guid? orderId = null, Guid? requestId = null) =>
                await admin.PostAsJsonAsync("/api/admin/notifications/test",
                    new { channel, deviceId = channel == "push" ? (Guid?)Management.Device : null, orderId, requestId });

            for (var i = 0; i < 4; i++)
            {
                using var invalid = await Send(orderId: Guid.NewGuid());
                check(invalid.StatusCode == HttpStatusCode.ServiceUnavailable, "an invalid order is rejected before the send allowance is consumed");
            }
            var key = Guid.NewGuid();
            using var first = await Send(orderId: Management.Order, requestId: key);
            using var replay = await Send(orderId: Management.Order, requestId: key);
            var firstBody = await first.Content.ReadFromJsonAsync<JsonObject>();
            var replayBody = await replay.Content.ReadFromJsonAsync<JsonObject>();
            check(first.IsSuccessStatusCode && replay.IsSuccessStatusCode && firstBody?["testId"]?.ToString() == replayBody?["testId"]?.ToString(),
                "reusing a notification test request key returns the original job");
            var status = await admin.GetFromJsonAsync<JsonObject>("/api/admin/notifications/test/" + firstBody!["testId"]);
            check(status?["accepted"]?.GetValue<bool>() == true && status["delivered"]?.GetValue<bool>() == false &&
                status["providerReceipt"]?.ToString() == "1234567", "an authenticated status distinguishes a provider receipt from delivery");

            var allowance = local ? 10 : 3;
            for (var i = 1; i < allowance; i++)
            {
                using var response = await Send(orderId: Management.Order, requestId: Guid.NewGuid());
                check(response.IsSuccessStatusCode, "valid submissions can use the full independent SMS allowance");
            }
            host.Fixture.Clock.Advance(58);
            using var limited = await Send(orderId: Management.Order, requestId: Guid.NewGuid());
            var detail = await limited.Content.ReadFromJsonAsync<JsonObject>();
            var expected = (local ? 300 : 900) - 58;
            check(limited.StatusCode == HttpStatusCode.TooManyRequests && limited.Headers.RetryAfter?.Delta?.TotalSeconds == expected &&
                detail?["retryAfterSeconds"]?.GetValue<int>() == expected, "the current runtime profile returns the exact retry delay in header and JSON");
            using var push = await Send("push", requestId: Guid.NewGuid());
            check(push.IsSuccessStatusCode, "a full SMS allowance does not consume any Push allowance");
        }
    }

    private sealed class Management(bool local) : INotificationManagement
    {
        internal static readonly Guid Order = Guid.NewGuid();
        internal static readonly Guid Device = Guid.NewGuid();
        private readonly Dictionary<Guid, long> registrations = new();
        public DeliveryConfiguration Configuration => new(true, true, true, null, AuthFixture.Phone,
            SmsTestAvailable: true, AcceptanceProfile: local);
        public Task<IReadOnlyList<NotificationTestOrder>> TestOrders() =>
            Task.FromResult<IReadOnlyList<NotificationTestOrder>>([new(Order.ToString("D"), "UAT-TEMPLATE-01")]);
        public Task<NotificationTestRegistration> TestAdmin(string sessionId, string channel, Guid? deviceId, Guid? requestId, Guid? orderId)
        {
            if (channel == "sms" && orderId != Order)
                throw new UseCaseException(ErrorKind.Unavailable, "Fixture requires the marked order.");
            if (requestId is Guid id && registrations.TryGetValue(id, out var existing))
                return Task.FromResult(new NotificationTestRegistration(existing, false));
            var job = registrations.Count + 1;
            registrations.Add(requestId ?? Guid.NewGuid(), job);
            return Task.FromResult(new NotificationTestRegistration(job, true));
        }
        public Task<NotificationTestStatus?> TestStatus(string sessionId, long id) =>
            Task.FromResult<NotificationTestStatus?>(registrations.ContainsValue(id)
                ? new("sms", "accepted", null, true, false, DateTime.UnixEpoch, "1234567") : null);
        public Task<DeliveryPolicy> Policy() => Task.FromResult(new DeliveryPolicy());
        public Task SavePolicy(DeliveryPolicy policy) => Task.CompletedTask;
        public Task<DateTime?> LastSmsTest() => Task.FromResult<DateTime?>(null);
        public Task<object> Report(bool today = false) => Task.FromResult<object>(Array.Empty<object>());
        public Task<object> Devices(NotificationRecipient recipient, string? browserHash) => Task.FromResult<object>(Array.Empty<object>());
        public Task<bool> CanEnroll(NotificationRecipient recipient) => Task.FromResult(true);
        public Task<Guid> Enroll(string sessionId, string browserHash, Guid subscriber) => throw new NotSupportedException();
        public Task<object> PendingApprovals() => throw new NotSupportedException();
        public Task<bool> Approve(Guid deviceId) => throw new NotSupportedException();
        public Task<bool> Confirm(string sessionId, string browserHash, Guid deviceId, string proof) => throw new NotSupportedException();
        public Task<bool> Revoke(NotificationRecipient recipient, Guid deviceId) => throw new NotSupportedException();
    }
}
