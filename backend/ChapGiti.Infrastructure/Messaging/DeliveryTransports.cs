using ChapGiti.Application.Notifications;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ChapGiti.Infrastructure.Messaging;

internal sealed class MockNotificationTransport(string channel) : INotificationTransport
{
    public string Channel => channel;
    public Task<DeliveryResult> Send(DeliveryEnvelope message, CancellationToken cancel) =>
        Task.FromResult(new DeliveryResult(DeliveryOutcome.Accepted, Guid.NewGuid().ToString("D")));
    public Task<DeliveryResult> Status(string receipt, CancellationToken cancel) =>
        Task.FromResult(new DeliveryResult(DeliveryOutcome.Delivered, receipt));
}

internal sealed class PushfaTransport(HttpClient http, NotificationChannels options) : INotificationTransport
{
    public string Channel => "push";
    private async Task<(HttpStatusCode Status, JsonObject? Json)> Post(string endpoint, JsonObject body, CancellationToken token)
    {
        body["api_public_key"] = options.PublicKey;
        body["api_private_key"] = options.PrivateKey;
        using var response = await http.PostAsJsonAsync("https://pushfa.com/api/webservices/" + endpoint, body, token);
        try
        {
            var json = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: token);
            return (response.StatusCode, json as JsonObject);
        }
        catch (System.Text.Json.JsonException)
        {
            return (response.StatusCode, null);
        }
    }
    public async Task<DeliveryResult> Send(DeliveryEnvelope m, CancellationToken token)
    {
        if (!options.Live || !options.Push || !Guid.TryParse(m.Address, out _) || !Uri.TryCreate(options.Origin, UriKind.Absolute, out var origin) || origin.Scheme != "https")
            return new(DeliveryOutcome.Failed, ErrorCode: "PUSH_NOT_CONFIGURED");
        var url = new Uri(origin, m.Path);
        if (!origin.IsBaseOf(url))
            return new(DeliveryOutcome.Failed, ErrorCode: "INVALID_TARGET");
        var payload = new JsonObject
        {
            ["subscriber_ids"] = new JsonArray(JsonValue.Create(m.Address)),
            ["title"] = m.Title,
            ["body"] = m.Body,
            ["send_time"] = "current",
            ["link_url"] = url.AbsoluteUri,
            ["image_url"] = new Uri(origin, "/brand/chap-giti-symbol.png").AbsoluteUri,
            ["get_delivery_status"] = true,
            ["collapse_id"] = m.CollapseId
        };
        const string endpoint = "send-via-subscriber-id";
        var (status, json) = await Post(endpoint, payload, token);
        // Pushfa definitively refuses the entire request if the service lacks this optional feature.
        if (status == HttpStatusCode.Forbidden && json != null && HasStatusCode(json, -1)
            && json["errors"] is JsonValue flag && flag.TryGetValue<bool>(out var errors) && errors
            && json["error_code"]?.ToString() == "COLLAPSE_ID_DISABLED" && json["data"] is (null or JsonArray { Count: 0 } or JsonObject { Count: 0 }))
        {
            payload.Remove("collapse_id");
            (status, json) = await Post(endpoint, payload, token);
        }
        return Classify(status, json, m.Address);
    }

    // The batch response maps each subscriber_id to its own notification_id.
    internal static DeliveryResult Classify(HttpStatusCode status, JsonObject? json, string subscriber)
    {
        if (json == null || (int)status >= 500 || !Guid.TryParseExact(subscriber, "D", out var target) || target == Guid.Empty)
            return Unknown();

        var data = json["data"] as JsonObject;
        var errorCode = json["error_code"] is JsonValue errorValue && errorValue.TryGetValue<string>(out var text) ? text : null;
        if (status == HttpStatusCode.UnprocessableEntity && HasStatusCode(json, -1) && errorCode == "VALIDATION_ERROR" && json["errors"] is JsonObject { Count: > 0 })
            return new(DeliveryOutcome.Failed, ErrorCode: "VALIDATION_ERROR");
        if (json["errors"] is not JsonValue flag || !flag.TryGetValue<bool>(out var errors))
            return Unknown();
        if (errors)
        {
            if (data?.ContainsKey("recipient") == true && !IsSubscriber(data, target))
                return Unknown();
            if (!HasStatusCode(json, -1) || (int)status is >= 300 and < 400)
                return Unknown();
            if (data?.ContainsKey("rejected_recipients") == true)
            {
                if (data["rejected_recipients"] is not JsonArray rejectedRows || data["recipients"] is not (null or JsonArray))
                    return Unknown();
                var failures = Matches(rejectedRows, target);
                if (failures.Length != 1 || Matches(data["recipients"] as JsonArray, target).Length > 0)
                    return Unknown();
                return RecipientRejection(failures[0]);
            }
            if (status == HttpStatusCode.TooManyRequests)
                return new(DeliveryOutcome.Retryable, ErrorCode: "PROVIDER_THROTTLED");
            if (string.IsNullOrWhiteSpace(errorCode))
                return Unknown();
            var inactive = (status, errorCode) is (HttpStatusCode.NotFound, "SUBSCRIBER_NOT_FOUND")
                or (HttpStatusCode.Gone, "PUSH_TOKEN_EXPIRED")
                or (HttpStatusCode.UnprocessableEntity, "PUSH_NOT_SUBSCRIBED");
            return Rejection(errorCode, inactive && data != null && IsSubscriber(data, target));
        }

        if (status != HttpStatusCode.OK || !HasStatusCode(json, 1) || data == null
            || data["recipients"] is not (null or JsonArray) || data["rejected_recipients"] is not (null or JsonArray))
            return Unknown();
        var accepted = Matches(data["recipients"] as JsonArray, target);
        var rejected = Matches(data["rejected_recipients"] as JsonArray, target);
        if (accepted.Length == 0 && rejected.Length == 1)
            return RecipientRejection(rejected[0]);
        if (accepted.Length != 1 || rejected.Length != 0
            || !Guid.TryParseExact(accepted[0]["notification_id"]?.ToString(), "D", out var receipt) || receipt == Guid.Empty
            || data["notification_ids"] is not JsonArray ids || ids.Count(id => Guid.TryParseExact(id?.ToString(), "D", out var value) && value == receipt) != 1)
            return Unknown();
        return new(DeliveryOutcome.Accepted, receipt.ToString("D"));
    }

    private static DeliveryResult RecipientRejection(JsonObject row) =>
        row["error_code"] is JsonValue error && error.TryGetValue<string>(out var code) && !string.IsNullOrWhiteSpace(code)
            ? Rejection(code, true) : Unknown();

    private static bool HasStatusCode(JsonObject json, int expected) =>
        json["status_code"] is JsonValue value && value.TryGetValue<int>(out var code) && code == expected;

    private static bool IsSubscriber(JsonObject item, Guid target) =>
        item["type"]?.ToString() == "subscriber_id" && Guid.TryParseExact(item["recipient"]?.ToString(), "D", out var id) && id == target;

    private static JsonObject[] Matches(JsonArray? items, Guid target) =>
        items?.OfType<JsonObject>().Where(item => IsSubscriber(item, target)).ToArray() ?? [];

    private static DeliveryResult Unknown() => new(DeliveryOutcome.Unknown, ErrorCode: "PUSH_RESPONSE_UNKNOWN");
    private static DeliveryResult Rejection(string? code, bool exact)
    {
        var safe = code is "SUBSCRIBER_NOT_FOUND" or "PUSH_TOKEN_EXPIRED" or "PUSH_NOT_SUBSCRIBED" or "INVALID_PUSH_TOKEN" or "INSUFFICIENT_BALANCE" or "INVALID_API_KEYS" or "NO_MATCHING_DEVICE" or "FREQUENCY_CAP_REACHED" or "MESSAGE_REJECTED" or "FIREBASE_AUTH_ERROR" or "SEND_FAILED" ? code : "PUSH_REJECTED";
        return new(exact && safe is ("SUBSCRIBER_NOT_FOUND" or "PUSH_TOKEN_EXPIRED" or "PUSH_NOT_SUBSCRIBED" or "INVALID_PUSH_TOKEN") ? DeliveryOutcome.InvalidDevice : DeliveryOutcome.Failed, ErrorCode: safe);
    }
    public async Task<DeliveryResult> Status(string receipt, CancellationToken token)
    {
        if (!options.Live || !options.Push || !Guid.TryParseExact(receipt, "D", out _))
            return new(DeliveryOutcome.Unknown, ErrorCode: "PUSH_STATUS_UNKNOWN");
        var (status, json) = await Post("check-notification-status", new JsonObject { ["notification_ids"] = new JsonArray(JsonValue.Create(receipt)) }, token);
        if (status != HttpStatusCode.OK || json == null || !HasStatusCode(json, 1) || json["errors"] is not JsonValue flag || !flag.TryGetValue<bool>(out var errors) || errors || json["data"] is not JsonArray { Count: > 0 } groups || groups[0] is not JsonArray rows)
            return new(DeliveryOutcome.Unknown, ErrorCode: "PUSH_STATUS_UNKNOWN");
        var matches = rows.OfType<JsonObject>().Where(r => string.Equals(r["id"]?.ToString(), receipt, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1)
            return new(DeliveryOutcome.Unknown, ErrorCode: "UNMATCHED_RECEIPT");
        var row = matches[0];
        if (row["status"]?.ToString() == "failed")
        {
            var code = row["failure_code"]?.ToString();
            return Rejection(code, code is "PUSH_TOKEN_EXPIRED" or "INVALID_PUSH_TOKEN");
        }
        return DateTimeOffset.TryParse(row["delivered_at"]?.ToString(), out _) ? new(DeliveryOutcome.Delivered, receipt) : new(DeliveryOutcome.Accepted, receipt);
    }
}

internal sealed class MelipayamakNotificationTransport(HttpClient http, NotificationChannels options) : INotificationTransport
{
    public string Channel => "sms";
    public async Task<DeliveryResult> Send(DeliveryEnvelope m, CancellationToken token)
    {
        if (!options.Live || !options.Sms)
            return new(DeliveryOutcome.Failed, ErrorCode: "SMS_NOT_CONFIGURED");
        var template = !string.IsNullOrWhiteSpace(options.BodyId);
        var fields = new Dictionary<string, string> { ["username"] = options.Username!, ["password"] = options.Password!, ["to"] = m.Address };
        if (template)
        {
            fields["bodyId"] = options.BodyId!;
            fields["text"] = m.Title;
        }
        else
        {
            fields["from"] = options.From!;
            fields["text"] = "چاپ گیتی\n" + m.Title + "\n" + m.Body;
            fields["isFlash"] = "false";
        }
        using var content = new FormUrlEncodedContent(fields);
        using var response = await http.PostAsync("https://rest.payamak-panel.com/api/SendSMS/" + (template ? "BaseServiceNumber" : "SendSMS"), content, token);
        if ((int)response.StatusCode >= 500)
            return new(DeliveryOutcome.Unknown, ErrorCode: "SMS_RESPONSE_UNKNOWN");
        var result = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: token);
        var receipt = result?["Value"]?.ToString();
        if (response.IsSuccessStatusCode && result?["RetStatus"]?.ToString() == "1" && receipt != null && Regex.IsMatch(receipt, "^[0-9]{10,40}$"))
            return new(DeliveryOutcome.Accepted, receipt);
        return result?["RetStatus"] != null && result["RetStatus"]?.ToString() != "1" ? new(DeliveryOutcome.Failed, ErrorCode: "SMS_REJECTED") : new(DeliveryOutcome.Unknown, ErrorCode: "SMS_RECEIPT_UNKNOWN");
    }
    public Task<DeliveryResult> Status(string receipt, CancellationToken token) => Task.FromResult(new DeliveryResult(DeliveryOutcome.Unknown, ErrorCode: "SMS_DELIVERY_UNCONFIRMED"));
}
