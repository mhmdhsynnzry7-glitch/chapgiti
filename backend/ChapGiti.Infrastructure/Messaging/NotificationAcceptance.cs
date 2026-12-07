using Microsoft.Data.SqlClient;

namespace ChapGiti.Infrastructure.Messaging;

public static class NotificationAcceptance
{
    public const string EnvironmentName = "NotificationAcceptance";
    public const string Catalog = "ChapGiti_NotificationAcceptance";
    private const string Connection = @"Server=(localdb)\ChapGitiNotificationAcceptance;Database=ChapGiti_NotificationAcceptance;Integrated Security=true;Encrypt=false;Connect Timeout=10";

    public static bool Enabled(IHostEnvironment? environment) => environment?.EnvironmentName == EnvironmentName;

    public static async Task VerifyTarget(IConfiguration config)
    {
        if (config.GetConnectionString("SqlServer") != Connection ||
            config["urls"] != "http://127.0.0.1:5410" ||
            !Uri.TryCreate(config["Site:Url"], UriKind.Absolute, out var origin) ||
            origin.Scheme != "https" || !origin.IsLoopback || !string.IsNullOrEmpty(origin.UserInfo))
            throw new InvalidOperationException("Notification acceptance requires the dedicated LocalDB catalog and loopback HTTPS site.");
        await using var db = new SqlConnection(Connection);
        await db.OpenAsync();
        await using var command = db.CreateCommand();
        command.CommandText = """
            SELECT CASE WHEN SERVERPROPERTY('IsLocalDB')=1 AND DB_NAME()=@catalog AND
              NOT EXISTS (SELECT 1 FROM sys.databases WHERE database_id>4 AND name<>@catalog)
              THEN 1 ELSE 0 END
            """;
        command.Parameters.AddWithValue("@catalog", Catalog);
        if (!Equals(await command.ExecuteScalarAsync(), 1))
            throw new InvalidOperationException("Notification acceptance SQL identity mismatch.");
    }

    public static bool PhoneAllowed(IConfiguration config, string phone) =>
        config.GetValue<bool>("NOTIFICATIONS_ALLOW_LIVE_TESTS") &&
        System.Text.RegularExpressions.Regex.IsMatch(phone, @"\A09[0-9]{9}\z") &&
        phone == config["NOTIFICATIONS_ACCEPTANCE_PHONE"];

    public static bool DeviceAllowed(IConfiguration config, string device) =>
        config.GetValue<bool>("NOTIFICATIONS_ALLOW_LIVE_TESTS") &&
        Guid.TryParseExact(config["NOTIFICATIONS_ACCEPTANCE_SUBSCRIBER_ID"], "D", out var allowed) &&
        allowed != Guid.Empty && Guid.TryParseExact(device, "D", out var actual) && actual == allowed;
}
