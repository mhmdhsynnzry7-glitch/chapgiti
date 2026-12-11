using System.Net;
using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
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
        foreach (var name in new[] { "quote.declined", "order.correction_rejected", "ticket.created", "ticket.message", "consultation.created", "order.printing", "order.binding", "order.completed", "unknown" })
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
        env.EnvironmentName = NotificationAcceptance.EnvironmentName;
        config["NOTIFICATIONS_ALLOW_LIVE_TESTS"] = "true";
        check((await Send()).Outcome == DeliveryOutcome.Failed && handler.Requests == 0, "unapproved devices cannot reach HTTP");
        check(!channels.CanSendDevice(envelope with { ApprovedSubscriber = Guid.NewGuid() }) &&
            channels.CanSendDevice(envelope with { ApprovedSubscriber = Guid.Parse(device) }), "dispatch approval is bound to the exact subscriber");
        const string fixturePhone = "09000000001";
        config["NOTIFICATIONS_ACCEPTANCE_PHONE"] = fixturePhone;
        var otpOptions = new MelipayamakOtpOptions(config, env);
        check(channels.CanSendPhone(fixturePhone) && !channels.CanSendPhone("09000000002") && !otpOptions.CanSend(fixturePhone), "business SMS allowlist and OTP rotation gate");
        var privateFolder = Directory.CreateTempSubdirectory("chapgiti-rotation-");
        try
        {
            var pin = Path.Combine(privateFolder.FullName, "rotation");
            check(!MelipayamakOtpOptions.IsReplacement("previous-fixture-secret", pin) &&
                !MelipayamakOtpOptions.IsReplacement("previous-fixture-secret", pin) &&
                MelipayamakOtpOptions.IsReplacement("replacement-fixture-secret", pin), "OTP rotation compares credentials without manual attestation");
            File.WriteAllBytes(pin, []);
            check(!MelipayamakOtpOptions.IsReplacement("replacement-fixture-secret", pin), "invalid private rotation record fails closed");
        }
        finally { privateFolder.Delete(true); }
        config["NOTIFICATIONS_ALLOW_LIVE_TESTS"] = "false";
        check(!channels.Live && !otpOptions.CanSend(fixturePhone), "closing acceptance stops all external delivery in that profile");
        env.EnvironmentName = "Development";
        config["Notifications:VerifiedLocalRuntime"] = "true";
        config["NOTIFICATIONS_ALLOW_LIVE_TESTS"] = "true";
        config["Site:Url"] = "http://127.0.0.1:3000";
        check(channels.LocalLive && !channels.Push && channels.Status.AcceptanceProfile, "verified local Development has the manual quota but Push requires secure origin and matching worker");
        config["Site:Url"] = "https://localhost:3000";
        config["Notifications:LocalPushWorkerReady"] = "true";
        check(channels.Push && !channels.OwnerApprovalRequired && !channels.CanSendDevice(new DeliveryEnvelope(
            Guid.NewGuid().ToString(), "fixture", "fixture", "/admin/notification-settings", "fixture")),
            "local Push requires HTTPS and owner proof with an exact approved subscriber");
        config["NOTIFICATIONS_ALLOW_LIVE_TESTS"] = "false";
        check(channels.LocalLive && channels.Push && !channels.TestDeliveryAllowed && !channels.CanTestPhone(fixturePhone),
            "normal signed device and order delivery are independent of manual tests");
        var otherRecipient = new DeliveryEnvelope("09000000002", "fixture", "fixture", "/account", "fixture");
        check(!channels.CanDeliverSms(otherRecipient) && channels.CanDeliverSms(otherRecipient with { VerifiedOrderPhone = otherRecipient.Address }),
            "local transport accepts an order address resolved by the worker, never an arbitrary test destination");
        config["Notifications:VerifiedLocalRuntime"] = "false";
        config["Site:Url"] = "https://example.test";
        config["NOTIFICATIONS_PROVIDER_MODE"] = "Mock";
        check(channels.Simulated && channels.Sms && channels.Push, "mock supplies both local channels");
        env.EnvironmentName = "Production";
        check(!channels.Simulated && !channels.Push, "production cannot select the mock transport");
        config["NOTIFICATIONS_PROVIDER_MODE"] = "Live";
        config["PUSHFA_API_PRIVATE_KEY"] = "";
        check(!channels.Push && (await Send()).Outcome == DeliveryOutcome.Failed && handler.Requests == 0, "missing backend-only private key blocks live HTTP");
        config["PUSHFA_API_PRIVATE_KEY"] = "fixture-private";
        check(channels.Push, "production adapter uses documented contract with both keys and external opt-in");
        static JsonObject Destination(string id, string notification) => new() { ["recipient"] = id, ["type"] = "subscriber_id", ["notification_id"] = notification };
        static JsonObject Refusal(string id) => new() { ["recipient"] = id, ["type"] = "subscriber_id", ["error_code"] = "PUSH_TOKEN_EXPIRED" };
        JsonObject Batch() => new()
        {
            ["message"] = "notification queued for send successfully",
            ["errors"] = false, ["status_code"] = 1,
            ["data"] = new JsonObject
            {
                ["notification_ids"] = new JsonArray(JsonValue.Create(receipt)),
                ["recipients"] = new JsonArray(Destination(device.ToUpperInvariant(), receipt)),
                ["rejected_recipients"] = new JsonArray(Refusal(Guid.NewGuid().ToString("D")))
            }
        };
        handler.Response = Batch().ToJsonString();
        var accepted = await Send();
        var body = JsonNode.Parse(handler.Body!)!;
        check(accepted == new DeliveryResult(DeliveryOutcome.Accepted, receipt), "targeted receipt accepted without claiming device delivery");
        check(handler.Method == HttpMethod.Post && handler.Url == "https://pushfa.com/api/webservices/send-via-subscriber-id" && body["subscriber_ids"]!.AsArray().Single()!.ToString() == device && body["image_url"]!.ToString().EndsWith("/brand/chap-giti-symbol.png"), "official targeted endpoint receives one device and official emblem");
        var before = handler.Requests;
        handler.QueuedResponses.Enqueue((HttpStatusCode.Forbidden, """{"status_code":-1,"errors":true,"error_code":"COLLAPSE_ID_DISABLED","data":[]}"""));
        check((await Send()).Outcome == DeliveryOutcome.Accepted && handler.Requests == before + 2 && !JsonNode.Parse(handler.Body!)!.AsObject().ContainsKey("collapse_id"), "a definite unsupported collapse option retries once with the same targeted payload");
        before = handler.Requests;
        handler.QueuedResponses.Enqueue((HttpStatusCode.ServiceUnavailable, """{"status_code":-1,"errors":true,"error_code":"COLLAPSE_ID_DISABLED"}"""));
        check((await Send()).Outcome == DeliveryOutcome.Unknown && handler.Requests == before + 1, "an ambiguous outage never resends even if it mentions collapse");
        async Task<DeliveryOutcome> EditedBatch(Action<JsonObject> edit)
        {
            var batch = Batch();
            edit(batch);
            handler.Response = batch.ToJsonString();
            return (await Send()).Outcome;
        }
        check(await EditedBatch(b => b["data"]!["recipients"]![0]!["recipient"] = Guid.NewGuid().ToString("D")) == DeliveryOutcome.Unknown, "receipt for a different subscriber is ignored");
        check(await EditedBatch(b => b["data"]!["recipients"]![0]!["type"] = "token") == DeliveryOutcome.Unknown, "non-subscriber address is ignored");
        check(await EditedBatch(b => b["data"]!["notification_ids"]![0] = Guid.NewGuid().ToString("D")) == DeliveryOutcome.Unknown, "contradictory receipt list cannot confirm acceptance");
        check(await EditedBatch(b => b["data"]!["recipients"]!.AsArray().Add(Destination(device, receipt))) == DeliveryOutcome.Unknown, "ambiguous repeated subscriber receipt stays unknown");
        check(await EditedBatch(b => b["data"]!["rejected_recipients"]!.AsArray().Add(Refusal(device))) == DeliveryOutcome.Unknown, "contradictory acceptance and rejection stay unknown");
        check(await EditedBatch(b => b["data"]!["recipients"] = new JsonArray()) == DeliveryOutcome.Unknown, "a receipt ID list without the subscriber mapping is insufficient");
        check(await EditedBatch(b => b["status_code"] = -1) == DeliveryOutcome.Unknown, "contradictory success status is ignored");
        check(await EditedBatch(b => b["errors"] = "false") == DeliveryOutcome.Unknown, "string error flags are malformed");
        handler.Response = """{"status":"success","data":{"notification_id":"unrelated-single-contract"}}""";
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "single-message envelope cannot confirm a batch request");
        handler.Response = """{"errors":true,"status_code":-1}""";
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "incomplete negative response cannot trigger an SMS fallback");
        handler.Response = "{";
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "invalid response JSON stays indeterminate");
        handler.Status = HttpStatusCode.Gone;
        handler.Response = new JsonObject { ["errors"] = true, ["status_code"] = -1, ["error_code"] = "PUSH_TOKEN_EXPIRED",
            ["data"] = new JsonObject { ["recipient"] = device, ["type"] = "subscriber_id" } }.ToJsonString();
        check((await Send()).Outcome == DeliveryOutcome.InvalidDevice, "explicit 410 for the exact subscriber revokes only that device");
        handler.Response = handler.Response.Replace(device, Guid.NewGuid().ToString("D"));
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "a direct failure for a different subscriber cannot authorize SMS fallback");
        handler.Status = HttpStatusCode.UnprocessableEntity;
        var noneValid = new JsonObject {
            ["errors"] = true, ["status_code"] = -1, ["error_code"] = "NO_VALID_RECIPIENTS",
            ["data"] = new JsonObject { ["rejected_recipients"] = new JsonArray(Refusal(device)) }
        };
        handler.Response = noneValid.ToJsonString();
        check((await Send()).Outcome == DeliveryOutcome.InvalidDevice, "all-rejected batch identifies the inactive target from its own failure");
        handler.Response = handler.Response.Replace(device, Guid.NewGuid().ToString("D"));
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "all-rejected batch for an unrelated target cannot authorize fallback");
        handler.Response = """{"status_code":-1,"error_code":"VALIDATION_ERROR","data":[],"errors":{"title":["invalid"]}}""";
        check((await Send()).Outcome == DeliveryOutcome.Failed, "documented structured validation error cannot invalidate a subscription");
        handler.Status = HttpStatusCode.OK;
        handler.Response = """{"errors":false,"data":{}}""";
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "HTTP 200 without a verified receipt stays unknown");
        handler.Response = new JsonObject { ["errors"] = false, ["status_code"] = 1, ["data"] = new JsonObject { ["rejected_recipients"] = new JsonArray(new JsonObject { ["recipient"] = device, ["type"] = "subscriber_id", ["error_code"] = "PUSH_TOKEN_EXPIRED" }) } }.ToJsonString();
        check((await Send()).Outcome == DeliveryOutcome.InvalidDevice, "matched inactive recipient recognized in a successful HTTP response");
        handler.Response = handler.Response.Replace(device, Guid.NewGuid().ToString());
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "unmatched rejection cannot revoke another device");
        handler.Status = HttpStatusCode.ServiceUnavailable;
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "provider outage cannot prove failed delivery");
        handler.Status = HttpStatusCode.RequestTimeout;
        handler.Response = """{"data":{}}""";
        check((await Send()).Outcome == DeliveryOutcome.Unknown, "unconfirmed HTTP timeout does not authorize an SMS or retry");
        handler.Status = HttpStatusCode.TooManyRequests;
        handler.Response = """{"errors":true,"status_code":-1}""";
        check((await Send()).Outcome == DeliveryOutcome.Retryable, "explicit throttling is eligible for bounded retry");
        handler.Status = HttpStatusCode.OK;
        string StatusRow(string id, string? delivered, string status) => new JsonObject {
            ["errors"] = false, ["status_code"] = 1, ["data"] = new JsonArray(new JsonArray(new JsonObject {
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
        await SharedSms(check, config, env, channels);
    }

    private static async Task SharedSms(Action<bool, string> check, IConfiguration config, TestEnvironment env,
        NotificationChannels channels)
    {
        const string fixtureKey = "fixture-console-shared-key";
        const string trackingCode = "CG-AXYZ4-BXYZ5";
        const string receiptId = "9007199254740993";
        var bodyIds = new Dictionary<OrderSmsTemplate, int>
        {
            [OrderSmsTemplate.NEW_ORDER] = 604936,
            [OrderSmsTemplate.QUOTE] = 604937,
            [OrderSmsTemplate.CORRECTION] = 604939,
            [OrderSmsTemplate.FINAL_TERMS] = 604940,
            [OrderSmsTemplate.CUSTOMER_ACTION] = 604941,
            [OrderSmsTemplate.ORDER_READY] = 604942,
            [OrderSmsTemplate.ORDER_REJECTED] = 604943,
        };
        foreach (var (template, id) in bodyIds)
            config["MELIPAYAMAK_BODY_ID_" + template] = id.ToString();
        config["Sms:Enabled"] = "true";
        config["Otp:ApiKey"] = "otp-fixture-only";
        config["MELIPAYAMAK_CONSOLE_API_KEY"] = "fixture-otp-console-key";
        check(!channels.Sms, "OTP credential cannot enable informational SMS");
        config["MELIPAYAMAK_NOTIFICATION_API_KEY"] = fixtureKey;
        var handler = new ProviderHandler();
        using var trace = new HttpTraceEvents();
        using var http = new HttpClient(new ConsoleSmsRequestHandler(channels, handler));
        var sms = new MelipayamakNotificationTransport(http, channels);
        var envelope = new DeliveryEnvelope("09100000001", "private title", "private body", "/account/orders/fixture", "fixture");
        var withTemplate = envelope with { Sms = new(OrderSmsTemplate.QUOTE, trackingCode) };
        var before = handler.Requests;
        check((await sms.Send(envelope, default)).Outcome == DeliveryOutcome.Failed && handler.Requests == before, "SMS without an approved order template and code makes no HTTP request");
        check((await sms.Send(withTemplate with { Address = "invalid" }, default)).Outcome == DeliveryOutcome.Failed && handler.Requests == before, "invalid destination makes no HTTP request");
        check((await sms.Send(withTemplate with { Sms = new(OrderSmsTemplate.QUOTE, "") }, default)).Outcome == DeliveryOutcome.Failed && handler.Requests == before, "missing order code makes no HTTP request");
        config["MELIPAYAMAK_BODY_ID_FINAL_TERMS"] = "invalid";
        check(!channels.Sms && (await sms.Send(withTemplate, default)).Outcome == DeliveryOutcome.Failed && handler.Requests == before, "incomplete seven-template configuration disables live SMS");
        config["MELIPAYAMAK_BODY_ID_FINAL_TERMS"] = bodyIds[OrderSmsTemplate.FINAL_TERMS].ToString();
        env.EnvironmentName = "Development";
        check((await sms.Send(withTemplate, default)).Outcome == DeliveryOutcome.Failed && handler.Requests == before, "development never posts to Console Shared");
        env.EnvironmentName = "Production";

        handler.Response = """{"recId":9007199254740993,"status":""}""";
        foreach (var (template, bodyId) in bodyIds)
        {
            var sent = await sms.Send(envelope with { Sms = new(template, trackingCode) }, default);
            var request = JsonNode.Parse(handler.Body!)!.AsObject();
            check(sent == new DeliveryResult(DeliveryOutcome.Accepted, receiptId) &&
                handler.Method == HttpMethod.Post && handler.Url == "https://console.melipayamak.com/api/send/shared/" + fixtureKey &&
                request.Count == 3 && request["bodyId"]!.GetValue<int>() == bodyId &&
                request["to"]!.ToString() == envelope.Address && request["args"]!.AsArray().Single()!.ToString() == trackingCode,
                "Console Shared sends only destination, configured Body ID and actual order code for " + template);
        }
        config["MELIPAYAMAK_BODY_ID_QUOTE"] = "123456";
        handler.Response = """{"recId":"9007199254740993","status":"accepted"}""";
        check((await sms.Send(withTemplate, default)).Receipt == receiptId &&
            JsonNode.Parse(handler.Body!)!["bodyId"]!.GetValue<int>() == 123456,
            "body ID is configurable and a string receipt is preserved without reinterpreting status text");
        handler.Status = HttpStatusCode.BadRequest;
        handler.Response = """{"status":"کلید کنسول معتبر نیست"}""";
        check(await sms.Send(withTemplate, default) == new DeliveryResult(DeliveryOutcome.Failed, ErrorCode: "SMS_REJECTED"),
            "documented refusal reports a sanitized error");
        handler.Status = HttpStatusCode.Forbidden;
        check((await sms.Send(withTemplate, default)).ErrorCode == "SMS_CREDENTIALS_REFUSED", "Console Shared distinguishes provider authorization refusal");
        handler.Status = HttpStatusCode.PaymentRequired;
        check((await sms.Send(withTemplate, default)).ErrorCode == "SMS_PAYMENT_REQUIRED", "Console Shared distinguishes the HTTP payment refusal");
        handler.Status = HttpStatusCode.ServiceUnavailable;
        check((await sms.Send(withTemplate, default)).Outcome == DeliveryOutcome.Unknown, "ambiguous SMS outage does not authorize retries");
        handler.Status = HttpStatusCode.OK;
        handler.Response = """{"status":"business rejection without receipt"}""";
        check(await sms.Send(withTemplate, default) == new DeliveryResult(DeliveryOutcome.Failed, ErrorCode: "SMS_REJECTED"),
            "documented business error in HTTP 200 is a rejection");
        foreach (var body in new[] { """{"status":""}""", """{"recId":-1}""", """{"recId":"0"}""", """{"recId":12.5}""", "<html>console</html>", "[]" })
        {
            handler.Response = body;
            check((await sms.Send(withTemplate, default)).Outcome == DeliveryOutcome.Unknown, "unconfirmed response is not accepted or retried");
        }
        var count = handler.Requests;
        foreach (var failure in new Exception[] { new HttpRequestException("private URL /" + fixtureKey), new TaskCanceledException("private timeout /" + fixtureKey) })
        {
            handler.Failure = failure;
            check(await sms.Send(withTemplate, default) == new DeliveryResult(DeliveryOutcome.Unknown, ErrorCode: "SMS_RESPONSE_UNKNOWN"),
                "network failure and timeout produce an unknown result without retrying");
        }
        check(handler.Requests == count + 2 && trace.Events.Any(e => e.Contains("/api/send/shared/", StringComparison.Ordinal)) &&
            !trace.Events.Any(e => e.Contains(fixtureKey, StringComparison.Ordinal)),
            "HTTP EventSource starts with the safe path and never receives the key from wire URL or failure");
        check(!channels.TestDeliveryAllowed && !channels.Status.SmsTestAvailable, "live test controls are off without separate operator opt-in");
        check((await sms.Status(receiptId, default)).Outcome == DeliveryOutcome.Unknown, "provider acceptance does not confirm handset delivery");
        check(OrderSmsTemplates.For("order.request_edited", "customer") == null &&
            OrderSmsTemplates.For("order.request_edited", "admin") == OrderSmsTemplate.CUSTOMER_ACTION &&
            OrderSmsTemplates.For("order.correction_requested", "admin") == null, "template routing validates event and recipient role together");
    }

    private sealed class HttpTraceEvents : EventListener
    {
        public ConcurrentQueue<string> Events { get; } = new();

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "System.Net.Http") EnableEvents(source, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs value)
        {
            if (value.Payload != null)
                foreach (var field in value.Payload)
                    if (field is string text) Events.Enqueue(text);
        }
    }
}
