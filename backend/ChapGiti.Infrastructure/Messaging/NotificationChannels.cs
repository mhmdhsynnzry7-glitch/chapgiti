using ChapGiti.Application.Notifications;
using Microsoft.Extensions.Hosting;
using System.Text.RegularExpressions;

namespace ChapGiti.Infrastructure.Messaging;

internal sealed class NotificationChannels(IConfiguration config, IHostEnvironment env)
{
    public bool Simulated => !env.IsProduction() && Mode.Equals("Mock", StringComparison.OrdinalIgnoreCase);
    private string Mode => config["NOTIFICATIONS_PROVIDER_MODE"] ?? "Disabled";
    private bool Acceptance => NotificationAcceptance.Enabled(env);
    public bool CanSendPhone(string address) => !Acceptance || NotificationAcceptance.PhoneAllowed(config, address);
    public bool OwnerApprovalRequired => Acceptance || Simulated && config.GetValue<bool>("Notifications:RequireDeviceApproval");
    public bool AcceptanceProfile => Acceptance;
    public bool CanSendDevice(DeliveryEnvelope message) => !Acceptance ||
        Live && Guid.TryParseExact(message.Address, "D", out var subscriber) &&
        subscriber != Guid.Empty && message.ApprovedSubscriber == subscriber;
    public bool Live => (env.IsProduction() || Acceptance && config.GetValue<bool>("NOTIFICATIONS_ALLOW_LIVE_TESTS")) && Mode.Equals("Live", StringComparison.OrdinalIgnoreCase) && config.GetValue<bool>("NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY");
    public string? PublicKey => config["PUSHFA_API_PUBLIC_KEY"];
    public string? PrivateKey => config["PUSHFA_API_PRIVATE_KEY"];
    public string? VerifiedPhone => config["NOTIFICATIONS_VERIFIED_ADMIN_PHONE"] is string p && Regex.IsMatch(p, @"\A09[0-9]{9}\z") ? p : null;
    public string? Origin => config["Site:Url"];
    public string? ConsoleKey => config["MELIPAYAMAK_NOTIFICATION_API_KEY"]?.Trim() is { } key &&
        Regex.IsMatch(key, @"\A[a-zA-Z0-9_-]{16,256}\z") ? key : null;
    // Pending sends must match the installed contract and must never cross from Mock into Live.
    public string SmsDispatchPrefix => Simulated ? "console-shared-v1/mock/" : "console-shared-v1/live/";
    public bool TestDeliveryAllowed => Simulated || Live && config.GetValue<bool>("NOTIFICATIONS_ALLOW_LIVE_TESTS");
    public string? SmsTestOrderCode => config["NOTIFICATIONS_SMS_TEST_ORDER_CODE"];
    public int? BodyId(OrderSmsTemplate template) =>
        int.TryParse(config["MELIPAYAMAK_BODY_ID_" + template], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;
    public bool SmsTemplatesConfigured => Enum.GetValues<OrderSmsTemplate>().All(template => BodyId(template) != null);
    public bool Push => Simulated || Live && !string.IsNullOrWhiteSpace(PublicKey) && !string.IsNullOrWhiteSpace(PrivateKey);
    public bool Sms => Simulated || Live && config.GetValue<bool>("Sms:Enabled") && !string.IsNullOrWhiteSpace(ConsoleKey) && SmsTemplatesConfigured;
    public decimal? UnitCredit(string channel)
    {
        var key = channel == "sms" ? "NOTIFICATIONS_SMS_UNIT_CREDIT" : "NOTIFICATIONS_PUSH_UNIT_CREDIT";
        return decimal.TryParse(config[key], System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && value >= 0 && value <= 1000000 ? value : null;
    }
    public DeliveryConfiguration Status => new(Simulated, Push, Sms, PublicKey, VerifiedPhone, Sms && TestDeliveryAllowed && VerifiedPhone != null && !string.IsNullOrWhiteSpace(SmsTestOrderCode),
        TestDeliveryAllowed, Enum.GetValues<OrderSmsTemplate>().ToDictionary(t => t.ToString(), t => BodyId(t) != null), OwnerApprovalRequired, AcceptanceProfile);
}
