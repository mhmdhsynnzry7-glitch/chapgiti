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
        var json = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: token);
        return (response.StatusCode, json as JsonObject);
    }
    public async Task<DeliveryResult> Send(DeliveryEnvelope m, CancellationToken token)
    {
        if (!options.Live || !options.Push || !Guid.TryParse(m.Address, out _) || !Uri.TryCreate(options.Origin, UriKind.Absolute, out var origin) || origin.Scheme != "https")
            return new(DeliveryOutcome.Failed, ErrorCode: "PUSH_NOT_CONFIGURED");
        var url = new Uri(origin, m.Path);
        if (!origin.IsBaseOf(url))
            return new(DeliveryOutcome.Failed, ErrorCode: "INVALID_TARGET");
        var (status, json) = await Post("send-via-subscriber-id", new JsonObject
        {
            ["subscriber_ids"] = new JsonArray(JsonValue.Create(m.Address)),
            ["title"] = m.Title,
            ["body"] = m.Body,
            ["send_time"] = "current",
            ["link_url"] = url.AbsoluteUri,
            ["image_url"] = new Uri(origin, "/brand/chap-giti-symbol.png").AbsoluteUri,
            ["get_delivery_status"] = true,
            ["collapse_id"] = m.CollapseId
        }, token);
        return Classify(status, json, m.Address, options.ReceiptPointer);
    }

    // The web guide documents rejected_recipients, but does not publish a success-receipt
    // example for this batch endpoint. The operator must pin the verified account response path.
    internal static DeliveryResult Classify(HttpStatusCode status, JsonObject? json, string subscriber, string? receiptPointer)
    {
        if (json == null || (int)status >= 500)
            return new(DeliveryOutcome.Unknown, ErrorCode: "PUSH_RESPONSE_UNKNOWN");
        var code = json["error_code"]?.ToString();
        if (json["data"] is JsonObject data && data["rejected_recipients"] is JsonArray rejected)
        {
            var match = rejected.OfType<JsonObject>().FirstOrDefault(r => r["recipient"]?.ToString() == subscriber && r["type"]?.ToString() == "subscriber_id");
            if (match != null)
                return Rejection(match["error_code"]?.ToString(), true);
            if (rejected.Count > 0)
                return new(DeliveryOutcome.Unknown, ErrorCode: "UNMATCHED_RECIPIENT");
        }
        if (status == HttpStatusCode.TooManyRequests && json["errors"]?.ToString() == "true")
            return new(DeliveryOutcome.Retryable, ErrorCode: "PROVIDER_THROTTLED");
        if (json["errors"]?.ToString() == "true")
        {
            var matched = json["data"] is JsonObject detail && detail["recipient"]?.ToString() == subscriber
                && detail["type"]?.ToString() == "subscriber_id";
            var inactive = (status, code) is (HttpStatusCode.NotFound, "SUBSCRIBER_NOT_FOUND")
                or (HttpStatusCode.Gone, "PUSH_TOKEN_EXPIRED")
                or (HttpStatusCode.UnprocessableEntity, "PUSH_NOT_SUBSCRIBED");
            return Rejection(code, matched && inactive);
        }
        if (status != HttpStatusCode.OK || json["errors"]?.ToString() != "false" || string.IsNullOrEmpty(receiptPointer))
            return new(DeliveryOutcome.Unknown, ErrorCode: "PUSH_RESPONSE_UNKNOWN");
        JsonNode? value = json;
        foreach (var part in receiptPointer.Split('/').Skip(1))
            value = value switch
            {
                JsonObject o => o[part],
                JsonArray a when int.TryParse(part, out var i) && i >= 0 && i < a.Count => a[i],
                _ => null
            };
        return Guid.TryParseExact(value?.ToString(), "D", out var receipt) ? new(DeliveryOutcome.Accepted, receipt.ToString("D")) : new(DeliveryOutcome.Unknown, ErrorCode: "PUSH_RECEIPT_UNKNOWN");
    }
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
        if (status != HttpStatusCode.OK || json?["errors"]?.ToString() != "false" || json["data"] is not JsonArray { Count: > 0 } groups || groups[0] is not JsonArray rows)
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
