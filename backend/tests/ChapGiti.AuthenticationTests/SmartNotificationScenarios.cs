using System.Net;
using System.Text.Json.Nodes;
using ChapGiti.Application.Common;
using ChapGiti.Application.Notifications;
using ChapGiti.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;

namespace ChapGiti.AuthenticationTests;

internal static class SmartNotificationScenarios
{
    internal static async Task Run(Action<bool, string> check)
    {
        var policy = new DeliveryPolicy();
        check(!policy.PushEnabled && !policy.SmsEnabled && policy.WaitMinutes == 15, "external consent defaults and delivery window");
        policy = policy with { SmsEnabled = true };
        foreach (var name in DeliveryPolicy.EligibleSmsEvents)
            check(policy.SmsPurpose(name) == (name == "order.ready" ? "direct" : "fallback"), "purpose for " + name);
        foreach (var name in new[] { "ticket.created", "ticket.message", "consultation.created", "order.printing", "order.binding", "order.completed", "unknown" })
            check(policy.SmsPurpose(name) is null, "never SMS for " + name);
        bool Invalid(DeliveryPolicy input)
        {
            try { input.Validate(null); return false; }
            catch (UseCaseException) { return true; }
        }
        check(Invalid(policy with { AdminPhone = "unverified" }), "admin destination must be operator verified");
        check(Invalid(policy with { SmsEvents = ["ticket.message"] }) && Invalid(policy with { DailySmsLimit = -1 }), "policy rejects non-eligible events and invalid cap");

        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var env = new TestEnvironment { EnvironmentName = "Development" };
        var channels = new NotificationChannels(config, env);
        check(channels.UnitCredit("push") is null, "unknown credit tariff has no fabricated estimate");
        config["NOTIFICATIONS_SMS_UNIT_CREDIT"] = "1.25";
        check(channels.UnitCredit("sms") == 1.25m, "approximate credit uses the configured tariff");
        var handler = new ProviderHandler();
        using var http = new HttpClient(handler);
        var provider = new PushfaTransport(http, channels);
        var device = Guid.NewGuid().ToString();
        var receipt = Guid.NewGuid().ToString();
        var envelope = new DeliveryEnvelope(device, "عنوان", "اعلان", "/account", "test");
        async Task<DeliveryResult> Send() => await provider.Send(envelope, default);
        config["NOTIFICATIONS_PROVIDER_MODE"] = "Live";
        config["NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY"] = "true";
        config["PUSHFA_API_PUBLIC_KEY"] = "fixture-public";
        config["PUSHFA_API_PRIVATE_KEY"] = "fixture-private";
        config["Site:Url"] = "https://notifications.example.invalid";
        check((await Send()).Outcome == DeliveryOutcome.Failed && handler.Requests == 0, "Development cannot make live calls even when enabled");
        config["NOTIFICATIONS_PROVIDER_MODE"] = "Mock";
        check(channels.Simulated && channels.Sms && channels.Push, "mock supplies both local channels");
        env.EnvironmentName = "Production";
        check(!channels.Simulated && !channels.Push, "production cannot select the mock transport");
        config["NOTIFICATIONS_PROVIDER_MODE"] = "Live";
        check(!channels.Push && (await Send()).Outcome == DeliveryOutcome.Failed && handler.Requests == 0, "unconfirmed targeted receipt contract blocks outgoing HTTP");
        // A synthetic account contract for this mock only. No path is assumed for a real service.
        config["PUSHFA_RECEIPT_JSON_POINTER"] = "/data/test_receipts/0";
        handler.Response = new JsonObject { ["errors"] = false, ["data"] = new JsonObject { ["test_receipts"] = new JsonArray(JsonValue.Create(receipt)) } }.ToJsonString();
        var accepted = await Send();
        var body = JsonNode.Parse(handler.Body!)!;
        check(accepted == new DeliveryResult(DeliveryOutcome.Accepted, receipt), "targeted receipt accepted without claiming device delivery");
        check(handler.Method == HttpMethod.Post && handler.Url == "https://pushfa.com/api/webservices/send-via-subscriber-id" && body["subscriber_ids"]!.AsArray().Single()!.ToString() == device && body["image_url"]!.ToString().EndsWith("/brand/chap-giti-symbol.png"), "official targeted endpoint receives one device and official emblem");
        handler.Response = """{"errors":false,"data":{}}""";
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "HTTP 200 without a verified receipt stays unknown");
        handler.Response = new JsonObject { ["errors"] = false, ["data"] = new JsonObject { ["rejected_recipients"] = new JsonArray(new JsonObject { ["recipient"] = device, ["type"] = "subscriber_id", ["error_code"] = "PUSH_TOKEN_EXPIRED" }) } }.ToJsonString();
        check((await Send()).Outcome == DeliveryOutcome.InvalidDevice, "matched inactive recipient recognized in a successful HTTP response");
        handler.Response = handler.Response.Replace(device, Guid.NewGuid().ToString());
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "unmatched rejection cannot revoke another device");
        handler.Status = HttpStatusCode.ServiceUnavailable;
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "provider outage cannot prove failed delivery");
        handler.Status = HttpStatusCode.RequestTimeout;
        handler.Response = """{"data":{}}""";
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "unconfirmed HTTP timeout does not authorize an SMS or retry");
        handler.Status = HttpStatusCode.TooManyRequests;
        handler.Response = """{"errors":true}""";
        check((await Send()).Outcome == DeliveryOutcome.Retryable, "explicit throttling is eligible for bounded retry");
        handler.Status = HttpStatusCode.OK;
        string StatusRow(string id, string? delivered, string status) => new JsonObject {
            ["errors"] = false, ["data"] = new JsonArray(new JsonArray(new JsonObject {
                ["id"] = id, ["delivered_at"] = delivered, ["status"] = status, ["is_clicked"] = false, ["failure_code"] = "MESSAGE_REJECTED" })) }.ToJsonString();
        handler.Response = StatusRow(receipt, null, "queued");
        check((await provider.Status(receipt, default)).Outcome == DeliveryOutcome.Accepted, "unclicked queued push is distinct from failure");
        handler.Response = StatusRow(receipt, "2026-01-02T03:04:05Z", "sent");
        check((await provider.Status(receipt, default)).Outcome == DeliveryOutcome.Delivered && handler.Url!.EndsWith("/check-notification-status"), "authenticated polling recognizes matched delivered_at");
        handler.Response = StatusRow(Guid.NewGuid().ToString(), "2026-01-02T03:04:05Z", "sent");
        check((await provider.Status(receipt, default)).Outcome == DeliveryOutcome.Unknown, "foreign receipt is ignored");
        handler.Response = StatusRow(receipt, null, "failed");
        check((await provider.Status(receipt, default)).Outcome == DeliveryOutcome.Failed, "confirmed rejection remains distinct from read state");
        handler.Response = StatusRow(receipt, null, "failed").Replace("MESSAGE_REJECTED", "SUBSCRIBER_NOT_FOUND");
        check((await provider.Status(receipt, default)).Outcome == DeliveryOutcome.Failed, "only documented invalid-token delivery codes revoke a device after status polling");
        config["Sms:Enabled"] = "true";
        config["Otp:ApiKey"] = "otp-fixture-only";
        check(!channels.Sms, "OTP credential cannot enable informational SMS");
        config["Sms:Username"] = "fixture"; config["Sms:Password"] = "fixture-only"; config["Sms:From"] = "fixture-line";
        var sms = new MelipayamakNotificationTransport(http, channels);
        handler.Response = """{"RetStatus":1,"Value":"123456789012"}""";
        check((await sms.Send(envelope, default)).Outcome == DeliveryOutcome.Accepted && handler.Url!.EndsWith("/SendSMS/SendSMS") && !handler.Body!.Contains("otp-fixture"), "mocked informational SMS uses a distinct standard transport");
        handler.Response = """{"RetStatus":0,"Value":"0"}""";
        check((await sms.Send(envelope, default)).Outcome == DeliveryOutcome.Failed, "explicit informational provider rejection is recorded");
    }
}
