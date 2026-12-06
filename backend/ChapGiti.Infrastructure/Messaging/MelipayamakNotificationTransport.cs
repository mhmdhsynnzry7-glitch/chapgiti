using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChapGiti.Application.Notifications;

namespace ChapGiti.Infrastructure.Messaging;

internal sealed class MelipayamakNotificationTransport(HttpClient http, NotificationChannels options) : INotificationTransport
{
    private const string SharedEndpoint = "https://console.melipayamak.com/api/send/shared/";
    public string Channel => "sms";

    public async Task<DeliveryResult> Send(DeliveryEnvelope message, CancellationToken token)
    {
        if (!options.Live || !options.Sms || options.ConsoleKey is not { } key)
            return new(DeliveryOutcome.Failed, ErrorCode: "SMS_NOT_CONFIGURED");
        if (message.Sms is not { } sms || options.BodyId(sms.Template) is not { } bodyId ||
            !Regex.IsMatch(sms.TrackingCode, @"\A[A-Za-z0-9-]{1,20}\z") || !Regex.IsMatch(message.Address, @"\A09[0-9]{9}\z"))
            return new(DeliveryOutcome.Failed, ErrorCode: "SMS_TARGET_INVALID");
        try
        {
            // The console key is in the HTTPS path. DI removes HTTP logging and disables redirects.
            var endpoint = SharedEndpoint + Uri.EscapeDataString(key);
            using var response = await http.PostAsJsonAsync(endpoint, new { bodyId, to = message.Address, args = new[] { sms.TrackingCode } }, token);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity)
                return new(DeliveryOutcome.Failed, ErrorCode: "SMS_REJECTED");
            if (!response.IsSuccessStatusCode)
                return new(DeliveryOutcome.Unknown, ErrorCode: "SMS_RESPONSE_UNKNOWN");

            var payload = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token);
            if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("recId", out var id) &&
                id.ValueKind is JsonValueKind.Number or JsonValueKind.String &&
                long.TryParse(id.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var receipt) && receipt > 0)
                return new(DeliveryOutcome.Accepted, receipt.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return new(DeliveryOutcome.Unknown, ErrorCode: "SMS_RECEIPT_UNKNOWN");
        }
        catch (Exception error) when (error is JsonException or HttpRequestException or OperationCanceledException or IOException)
        {
            // A loss of the response does not prove that the provider refused the send.
            return new(DeliveryOutcome.Unknown, ErrorCode: "SMS_RESPONSE_UNKNOWN");
        }
    }

    public Task<DeliveryResult> Status(string receipt, CancellationToken token) =>
        Task.FromResult(new DeliveryResult(DeliveryOutcome.Unknown, ErrorCode: "SMS_DELIVERY_UNCONFIRMED"));
}
