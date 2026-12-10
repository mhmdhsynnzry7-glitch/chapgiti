using ChapGiti.Api.Http;
using ChapGiti.Application.Abstractions;
using ChapGiti.Application.Features;
using ChapGiti.Infrastructure;
using Microsoft.Data.SqlClient;

Console.InputEncoding = new System.Text.UTF8Encoding(false);
Console.OutputEncoding = new System.Text.UTF8Encoding(false);
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;

// Inspect only the packaged assembly. Do not construct a host or load a connection string.
if (args.Contains("--release-metadata"))
{
    if (args is not ["--release-metadata"]) { Environment.ExitCode = 2; return; }
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(ChapGiti.Infrastructure.Persistence.ReleaseMetadata.Read()));
    return;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = [],
    ContentRootPath = AppContext.BaseDirectory
});
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = ChapGiti.Domain.Printing.PrivateDocumentFormat.MultipartLimit);
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options => options.MultipartBodyLengthLimit = ChapGiti.Domain.Printing.PrivateDocumentFormat.MultipartLimit);
if (ChapGiti.Infrastructure.Messaging.NotificationAcceptance.Enabled(builder.Environment))
{
    if (args.Length != 0 && args is not ["--check"] && args is not ["--acceptance-init"])
        throw new InvalidOperationException("NotificationAcceptance does not run maintenance commands.");
    await ChapGiti.Infrastructure.Messaging.NotificationAcceptance.VerifyTarget(builder.Configuration);
    if (args is ["--check"] && builder.Configuration.GetValue<bool>("Notifications:InitializeOtpReference"))
        ChapGiti.Infrastructure.Messaging.MelipayamakOtpOptions.RememberPreviousKey(builder.Configuration["MELIPAYAMAK_CONSOLE_API_KEY"]);
    var otp = new ChapGiti.Infrastructure.Messaging.MelipayamakOtpOptions(builder.Configuration, builder.Environment);
    if (otp.Enabled && !otp.Available)
    {
        Console.Error.WriteLine("MELIPAYAMAK_CONSOLE_API_KEY requires a newly issued valid Console OTP credential.");
        Environment.ExitCode = 1;
        return;
    }
}
// These values are issued by this process after checking the actual SQL connection.
builder.Configuration["Notifications:VerifiedLocalRuntime"] = null;
builder.Configuration["Notifications:LocalRuntimeStartedAt"] = null;
if (args.Contains("--main-development"))
{
    if (!builder.Environment.IsDevelopment() ||
        !MainDevelopmentDatabase.TryPin(builder.Configuration.GetConnectionString("SqlServer"), out var pinned))
    {
        Console.Error.WriteLine("[DATABASE_CONFIG] Normal Development startup requires the existing local default SQL instance and database ChapGiti. Check .env.local and terminal overrides.");
        Environment.ExitCode = 1;
        return;
    }
    try { await MainDevelopmentDatabase.Verify(pinned); }
    catch (SqlException error)
    {
        Console.Error.WriteLine($"[DATABASE_CONNECTION] Local SQL verification failed ({error.Number}).");
        Environment.ExitCode = 1;
        return;
    }
    builder.Configuration["ConnectionStrings:SqlServer"] = pinned;
    builder.Configuration["Notifications:VerifiedLocalRuntime"] = "true";
    builder.Configuration["Notifications:LocalRuntimeStartedAt"] =
        DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
    if (ChapGiti.Infrastructure.Messaging.NotificationAcceptance.LocalLiveRequested(builder.Configuration))
        builder.Configuration["Otp:VerificationEnabled"] = "true";
    var localOtp = new ChapGiti.Infrastructure.Messaging.MelipayamakOtpOptions(builder.Configuration, builder.Environment);
    if (localOtp.UsingLocalKeyTest)
        Console.WriteLine("[LOCAL_OTP] Owner-authorized key test active for the configured test phone until the requested UTC deadline.");
    else if (ChapGiti.Infrastructure.Messaging.NotificationAcceptance.LocalLiveRequested(builder.Configuration) && localOtp.Enabled && !localOtp.Available)
        Console.WriteLine("[LOCAL_OTP] OTP delivery is unavailable. Verify the approved phone and the replacement key or the authorized local test deadline.");
}
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping);
builder.Services.AddInfrastructure();
builder.Services.AddChapGitiApi();
var app = builder.Build();
if (args.Contains("--acceptance-init"))
{
    if (!ChapGiti.Infrastructure.Messaging.NotificationAcceptance.Enabled(builder.Environment) ||
        args is not ["--acceptance-init"])
        throw new InvalidOperationException("Only a fresh dedicated acceptance catalog may be initialized.");
    await using var scope = app.Services.CreateAsyncScope();
    await using var connection = new SqlConnection(builder.Configuration.GetConnectionString("SqlServer"));
    await connection.OpenAsync();
    await using var check = connection.CreateCommand();
    check.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0";
    if (!Equals(await check.ExecuteScalarAsync(),0))
        throw new InvalidOperationException("Acceptance initialization requires an empty catalog.");
    var maintenance = scope.ServiceProvider.GetRequiredService<IDatabaseMaintenance>();
    await maintenance.Migrate();
    await scope.ServiceProvider.GetRequiredService<AccountService>().SetupAdmin("admin@notification-acceptance.invalid","admin",await Console.In.ReadLineAsync() ?? "");
    await maintenance.VerifyStartup();
    await maintenance.VerifyAdministrator();
    return;
}
if (args.Contains("--migrate") || args.Contains("--import-stdin") || args.Contains("--admin-setup") || args.Contains("--check"))
{
    try
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("SqlServer")))
            throw new InvalidOperationException("[DATABASE_CONFIG] Configure ConnectionStrings__SqlServer for the intended database.");
        await using var scope = app.Services.CreateAsyncScope();
        var maintenance = scope.ServiceProvider.GetRequiredService<IDatabaseMaintenance>();
        if (args.Contains("--migrate") || args.Contains("--import-stdin"))
            await maintenance.Migrate();
        if (args.Contains("--import-stdin"))
        {
            await maintenance.Import(await Console.In.ReadToEndAsync());
            Console.WriteLine("SQLite data imported into SQL Server. Existing passwords and file references preserved; old sessions were not imported.");
        }
        else if (args.Contains("--admin-setup"))
        {
            var index = Array.IndexOf(args, "--admin-setup");
            if (args.Length < index + 3)
                throw new InvalidOperationException("Usage: --admin-setup email username (password on stdin).");
            var password = await Console.In.ReadLineAsync() ?? "";
            await scope.ServiceProvider.GetRequiredService<AccountService>().SetupAdmin(args[index + 1], args[index + 2], password);
            Console.WriteLine("Admin account updated; existing sessions revoked.");
        }
        else if (args.Contains("--check"))
        {
            await maintenance.VerifyStartup();
            await maintenance.VerifyAdministrator();
            Console.WriteLine("SQL Server connection, schema and administrator verified.");
        }
        else
            Console.WriteLine("SQL Server migrations applied.");
        return;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error switch
        {
            SqlException sql when sql.Number is -2 or -1 or 2 or 26 or 40 or 53 or 258 or 4060 or 18456 or 10060 or 10061 =>
                $"[DATABASE_CONNECTION] SQL Server error {sql.Number}. Check the configured instance, catalog, credentials and connectivity.",
            SqlException sql => $"SQL Server operation failed ({sql.Number}): {sql.Message}",
            ArgumentException when args.Contains("--check") =>
                "[DATABASE_CONFIG] Invalid SQL connection configuration. Check the connection string keywords and values.",
            _ => error.Message
        });
        Environment.ExitCode = 1;
        return;
    }
}

if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("SqlServer")))
    throw new InvalidOperationException("Configure ConnectionStrings__SqlServer before starting the backend.");
if (!Uri.TryCreate(builder.Configuration["Site:Url"], UriKind.Absolute, out var site) ||
    site.AbsolutePath != "/" || !string.IsNullOrEmpty(site.Query) ||
    !string.IsNullOrEmpty(site.Fragment) || !string.IsNullOrEmpty(site.UserInfo) ||
    site.Scheme is not ("http" or "https"))
    throw new InvalidOperationException("Site:Url must be an HTTP(S) origin.");

// Read-only readiness validation. Applying migrations is an explicit maintenance operation.
await using (var readiness = app.Services.CreateAsyncScope())
    await readiness.ServiceProvider.GetRequiredService<IDatabaseMaintenance>().VerifyStartup();
app.MapChapGitiApi();
await app.RunAsync();
