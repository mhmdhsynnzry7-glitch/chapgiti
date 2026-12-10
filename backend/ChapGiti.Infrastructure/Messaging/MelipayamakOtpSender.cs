using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChapGiti.Application.Common;
using ChapGiti.Application.Authentication;
using Microsoft.Extensions.Logging;

namespace ChapGiti.Infrastructure.Messaging;

public sealed class MelipayamakOtpSender(HttpClient client, MelipayamakOtpOptions options, OtpVerificationPolicy verification,
    ILogger<MelipayamakOtpSender>? logger = null) : IOtpSender
{
    internal const string Endpoint = "https://console.melipayamak.com/api/send/otp/";
    public bool Available => verification.Enabled && options.Available;
    public int CodeLength => options.CodeLength;
    public bool RecipientAllowed(string phone) => options.RecipientAllowed(phone);

    public async Task<string> Send(string phone)
    {
        if (!RecipientAllowed(phone) || !Available)
            throw Unavailable();
        HttpStatusCode? httpStatus = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            // Console OTP contract: https://console.melipayamak.com/send/otp
            // POST {to}; the returned string code is used for verification.
            // This endpoint includes a secret. HTTP-client logging and redirects are disabled in DI.
            using var response = await client.PostAsJsonAsync(Endpoint, new { to = phone }, timeout.Token);
            httpStatus = response.StatusCode;
            if (!response.IsSuccessStatusCode)
                throw Refused(httpStatus, response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "credential-rejected",
                    HttpStatusCode.TooManyRequests => "provider-rate-limited",
                    _ => "provider-http-failure"
                });
            var json = await response.Content.ReadAsStringAsync(timeout.Token);
            if (json.Length > 4096)
                throw Refused(httpStatus, "invalid-provider-response");
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("status", out var status) ||
                status.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
                throw Refused(httpStatus, "invalid-provider-response");
            if (!root.TryGetProperty("code", out var value) || value.ValueKind != JsonValueKind.String)
                throw Refused(httpStatus, "provider-returned-no-code");
            // status is diagnostic text, not a documented boolean or success enum.
            // Its being non-empty does not invalidate a usable provider-issued OTP.
            // HTTP success alone is insufficient: always require the exact code format.
            var code = value.GetString() ?? "";
            if (!Regex.IsMatch(code, "\\A[0-9]{" + CodeLength + "}\\z"))
                throw Refused(httpStatus, "invalid-code-format");
            LogOutcome(httpStatus, "provider-issued-code");
            return code;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException)
        {
            // Do not propagate request URLs, API keys or response bodies into logs.
            throw Refused(httpStatus, error is JsonException ? "invalid-provider-response" : "transport-failure");
        }
    }

    private UseCaseException Refused(HttpStatusCode? status, string outcome)
    {
        LogOutcome(status, outcome);
        return Unavailable();
    }

    private void LogOutcome(HttpStatusCode? status, string outcome) =>
        logger?.LogInformation("MelliPayamak Console OTP result {Outcome}, HTTP {StatusCode}", outcome, (int?)status);

    private static UseCaseException Unavailable() =>
        new(ErrorKind.Unavailable, "ارسال کد در حال حاضر امکان‌پذیر نیست. کمی بعد دوباره تلاش کنید یا با رمز عبور وارد شوید.");
}
