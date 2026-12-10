using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChapGiti.Application.Notifications;
using Microsoft.Extensions.Logging;

namespace ChapGiti.Infrastructure.Messaging;

internal sealed class MelipayamakNotificationTransport(HttpClient http, NotificationChannels options, ILogger<MelipayamakNotificationTransport>? log = null) : INotificationTransport
{
    internal const string SharedEndpoint = "https://console.melipayamak.com/api/send/shared/";
    public string Channel => "sms";

    public async Task<DeliveryResult> Send(DeliveryEnvelope message, CancellationToken token)
    {
        if (!options.Live || !options.Sms)
            return new(DeliveryOutcome.Failed, ErrorCode: "SMS_NOT_CONFIGURED");
        if (!options.CanSendPhone(message.Address) || message.Sms is not { } sms || options.BodyId(sms.Template) is not { } bodyId ||
            !Regex.IsMatch(sms.TrackingCode, @"\A[A-Za-z0-9-]{1,20}\z") || !Regex.IsMatch(message.Address, @"\A09[0-9]{9}\z"))
            return new(DeliveryOutcome.Failed, ErrorCode: "SMS_TARGET_INVALID");
        try
        {
            // The transport handler appends the key below the HttpClient logging/telemetry boundary.
            using var response = await http.PostAsJsonAsync(SharedEndpoint, new { bodyId, to = message.Address, args = new[] { sms.TrackingCode } }, token);
            log?.LogInformation("MelliPayamak Console Shared responded with HTTP {StatusCode}", (int)response.StatusCode);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new(DeliveryOutcome.Failed, ErrorCode: "SMS_CREDENTIALS_REFUSED");
            if (response.StatusCode == HttpStatusCode.PaymentRequired)
                return new(DeliveryOutcome.Failed, ErrorCode: "SMS_PAYMENT_REQUIRED");
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
                return new(DeliveryOutcome.Failed, ErrorCode: "SMS_REJECTED");
            if (!response.IsSuccessStatusCode)
                return new(DeliveryOutcome.Unknown, ErrorCode: "SMS_RESPONSE_UNKNOWN");

            var payload = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token);
            if (payload.ValueKind == JsonValueKind.Object)
            {
                var hasId = payload.TryGetProperty("recId", out var id);
                if (TryReceipt(id, out var receipt) && receipt > 0)
                    return new(DeliveryOutcome.Accepted, receipt.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if ((!hasId || TryReceipt(id, out receipt) && receipt <= 0) &&
                    payload.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(status.GetString()))
                    return new(DeliveryOutcome.Failed, ErrorCode: "SMS_REJECTED");
            }
            return new(DeliveryOutcome.Unknown, ErrorCode: "SMS_RECEIPT_UNKNOWN");
        }
        catch (Exception error) when (error is JsonException or HttpRequestException or OperationCanceledException or IOException)
        {
            // A loss of the response does not prove that the provider refused the send.
            return new(DeliveryOutcome.Unknown, ErrorCode: "SMS_RESPONSE_UNKNOWN");
        }
    }

    private static bool TryReceipt(JsonElement id, out long receipt) =>
        long.TryParse(id.ValueKind is JsonValueKind.Number or JsonValueKind.String ? id.ToString() : null,
            System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out receipt);

    public Task<DeliveryResult> Status(string receipt, CancellationToken token) =>
        Task.FromResult(new DeliveryResult(DeliveryOutcome.Unknown, ErrorCode: "SMS_DELIVERY_UNCONFIRMED"));
}
