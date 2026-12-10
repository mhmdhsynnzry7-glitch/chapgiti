using System.Net.Http.Json;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using ChapGiti.Api.Http;
using ChapGiti.Application.Abstractions;
using ChapGiti.Infrastructure;
using ChapGiti.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ChapGiti.SqlAcceptanceTests;

internal sealed class AcceptanceHost(WebApplication app, X509Certificate2? localCertificate) : IAsyncDisposable
{
    internal string? PresenceProbeKey { get; private set; }
    public string Origin => app.Urls.Single();
    public void AllowIsolatedFrontend(string origin) {
        if(!new Uri(origin).IsLoopback)throw new InvalidOperationException("Only a loopback test frontend is permitted.");
        app.Configuration["Site:Url"]=origin;
        if (PresenceProbeKey != null) app.Configuration["Site:TrustProxy"] = origin != Origin ? "true" : "false";
    }
    public IServiceProvider Services=>app.Services;
    public void RequireOwnerApproval(bool required) => app.Configuration["Notifications:RequireDeviceApproval"] = required.ToString();
    public void ConfigureSmsTestOrder(string? code) => app.Configuration["NOTIFICATIONS_SMS_TEST_ORDER_CODE"] = code;
    public HttpClient Client(CookieContainer? cookies=null) {
        var handler = new HttpClientHandler { UseCookies=true, CookieContainer=cookies??new() };
        if (localCertificate != null)
            handler.ServerCertificateCustomValidationCallback = (request, certificate, _, _) =>
                request.RequestUri?.IsLoopback == true && certificate?.Thumbprint == localCertificate.Thumbprint;
        var client = new HttpClient(handler) { BaseAddress=new Uri(Origin) };
        client.DefaultRequestHeaders.Add("Origin",app.Configuration["Site:Url"]);return client;
    }
    public static async Task<AcceptanceHost> Start(IsolatedDatabase database, SmartNotificationTransports? delivery = null, bool notificationAcceptance = false, bool localLive = false)
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName=notificationAcceptance ? "NotificationAcceptance" : "Development",ContentRootPath=AppContext.BaseDirectory,Args=[]});
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?> {
            ["ConnectionStrings:SqlServer"]=database.ConnectionString(),["Site:Url"]="http://127.0.0.1",
            ["OTP_VERIFICATION_ENABLED"]="true",["Otp:Enabled"]="true",["Sms:Enabled"]="false",
            ["Otp:ApiKey"]="isolated-sql-fixture-only-not-a-real-provider-key",
            ["Storage:Root"]=Path.Combine(database.DirectoryPath,"unused-private-storage")
        });
        builder.Logging.ClearProviders();builder.Logging.AddProvider(new SafeErrors());
        X509Certificate2? localCertificate = null;
        if (notificationAcceptance || localLive)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var now = DateTimeOffset.UtcNow;
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, critical: false));
            using var selfSigned = request.CreateSelfSigned(now.AddMinutes(-1), now.AddHours(1));
            localCertificate = X509CertificateLoader.LoadPkcs12(selfSigned.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.UserKeySet);
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0,
                listener => listener.UseHttps(localCertificate)));
        }
        else
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddInfrastructure();builder.Services.AddChapGitiApi();
        // The fixture uses synthetic OTPs and an in-memory/recording transport. It never uses the private runtime key.
        builder.Services.AddSingleton(new ChapGiti.Infrastructure.Messaging.MelipayamakOtpOptions(builder.Configuration));
        builder.Services.AddSingleton<ISmsNotifier, NoSms>();builder.Services.AddSingleton<IOtpSender, NoOtp>();
        if (delivery != null)
        {
            builder.Configuration["NOTIFICATIONS_PROVIDER_MODE"] = "Mock";
            builder.Configuration["NOTIFICATIONS_VERIFIED_ADMIN_PHONE"] = OrderWorkflowFixtures.OtherPhone;
            if (notificationAcceptance || localLive)
            {
                builder.Configuration["NOTIFICATIONS_ALLOW_LIVE_TESTS"] = "true";
                builder.Configuration["NOTIFICATIONS_ACCEPTANCE_PHONE"] = OrderWorkflowFixtures.OtherPhone;
            }
            if (localLive)
            {
                // In this disposable host only, model the marker issued by the real main-database guard.
                builder.Configuration["NOTIFICATIONS_PROVIDER_MODE"] = "Live";
                builder.Configuration["NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY"] = "true";
                builder.Configuration["Notifications:VerifiedLocalRuntime"] = "true";
                builder.Configuration["Notifications:LocalRuntimeStartedAt"] = DateTime.UtcNow.ToString("O");
                builder.Configuration["Notifications:LocalPushWorkerReady"] = "true";
                builder.Configuration["PUSHFA_API_PUBLIC_KEY"] = "fixture-public";
                builder.Configuration["PUSHFA_API_PRIVATE_KEY"] = "fixture-private";
                builder.Configuration["Sms:Enabled"] = "true";
                builder.Configuration["MELIPAYAMAK_NOTIFICATION_API_KEY"] = "fixture-shared-only";
                foreach (var template in Enum.GetNames<ChapGiti.Application.Notifications.OrderSmsTemplate>())
                    builder.Configuration["MELIPAYAMAK_BODY_ID_" + template] = "123456";
            }
            var worker = builder.Services.Single(s => s.ImplementationType == typeof(ChapGiti.Infrastructure.Messaging.NotificationWorker));
            builder.Services.Remove(worker); // Drive each real reservation deterministically, without sleeping.
            Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.RemoveAll<ChapGiti.Application.Notifications.INotificationTransport>(builder.Services);
            builder.Services.AddSingleton<ChapGiti.Application.Notifications.INotificationTransport>(delivery.Push);
            builder.Services.AddSingleton<ChapGiti.Application.Notifications.INotificationTransport>(delivery.Sms);
        }
        var app=builder.Build();
        // Check the very same scoped SqlStore connection used by services before each API operation.
        app.Use(async (context,next)=>{await database.Guard(context.RequestServices.GetRequiredService<SqlStore>());await next(context);});
        var host = new AcceptanceHost(app, localCertificate);
        if (delivery != null)
        {
            host.PresenceProbeKey = Guid.NewGuid().ToString("N");
            PresenceBrowserProbe.Map(app, database, delivery, host.PresenceProbeKey);
        }
        app.MapChapGitiApi();await app.StartAsync();builder.Configuration["Site:Url"]=localLive ? "https://localhost:3000" : app.Urls.Single();
        return host;
    }
    public async ValueTask DisposeAsync(){await app.StopAsync();await app.DisposeAsync();localCertificate?.Dispose();}
    private sealed class NoSms : ISmsNotifier {
        public SmsAvailability Availability=>new(false,false,false);
        public Task Notify(string orderId,string code,string phone,string status,string eventId)=>Task.CompletedTask;
    }
    private sealed class NoOtp : IOtpSender {
        public bool Available=>true;public int CodeLength=>4;
        // Fixed fake transport response; never constructs a provider HTTP client.
        public Task<string> Send(string phone)=>Task.FromResult("0123");
    }
    private sealed class SafeErrors : ILoggerProvider {
        public ILogger CreateLogger(string categoryName)=>new ErrorLogger();public void Dispose(){}
        private sealed class ErrorLogger : ILogger {
            public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
            public bool IsEnabled(LogLevel level)=>level>=LogLevel.Error;
            public void Log<TState>(LogLevel level,EventId id,TState state,Exception? error,Func<TState,Exception?,string> formatter) {
                if (level >= LogLevel.Error && state is IEnumerable<KeyValuePair<string, object?>> fields)
                {
                    var values = fields.ToDictionary(pair => pair.Key, pair => pair.Value);
                    if (values.TryGetValue("ExceptionType", out var type))
                        Console.WriteLine($"TEST_API_FAILURE={type} SQL_NUMBER={values.GetValueOrDefault("SqlNumber")} REQUEST_ID={values.GetValueOrDefault("RequestId")}");
                }
                if(level>=LogLevel.Error&&error!=null)Console.WriteLine("TEST_API_EXCEPTION="+error.GetType().Name+(error is Microsoft.Data.SqlClient.SqlException sql?" SQL_NUMBER="+sql.Number:""));
                if(error is Microsoft.Data.SqlClient.SqlException { Number:1205 })
                {
                    var frames=new System.Diagnostics.StackTrace(error).GetFrames();
                    var trace=frames.Select(frame=>frame.GetMethod()?.DeclaringType?.FullName)
                        .Where(name=>name?.StartsWith("ChapGiti.",StringComparison.Ordinal)==true);
                    Console.WriteLine("SQL_DEADLOCK_CALLS="+string.Join(" -> ",trace));
                }
            }
        }
    }
}

internal sealed class AcceptanceChecks
{
    public List<string> Passed { get; }=[];
    public void Check(bool condition,string label) {
        if(!condition)throw new InvalidOperationException(label);
        lock(Passed){Passed.Add(label);Console.WriteLine("PASS "+label);}
    }
    public Task<JsonNode> SubmitPrintRequest(HttpClient customer, JsonObject request, int expected)
        => Request(customer,"POST","orders",OrderWorkflowApi.Multipart(request,OrderWorkflowFixtures.Pdf()),expected);

    public async Task AcceptFinalConditions(string id, HttpClient admin, HttpClient customer)
    {
        var detail=await Request(admin,"GET","admin/orders/"+id);
        var key=Guid.NewGuid().ToString();
        await Request(admin,"POST","admin/orders/"+id+"/delivery-terms",new {
            idempotencyKey=key, expectedVersion=detail["order"]!["version"]!.GetValue<long>(),
            delivery="Collect the completed order", reviewedFileId=detail["order"]!["approved_file_id"]!.ToString()
        });
        var updated=await Request(customer,"GET","customer/orders/"+id);
        await Request(customer,"POST","customer/orders/"+id+"/delivery-terms/accept",new {
            idempotencyKey=Guid.NewGuid().ToString(), expectedVersion=updated["order"]!["version"]!.GetValue<long>(),termsId=key
        });
    }

    public async Task<JsonNode> Request(HttpClient client,string method,string path,object? body=null,int expected=200) {
        using var request=new HttpRequestMessage(new HttpMethod(method),"/api/"+path);
        if(body!=null)request.Content=body as HttpContent ?? JsonContent.Create(body);
        using var response=await client.SendAsync(request);var result=await response.Content.ReadAsStringAsync();
        if ((int)response.StatusCode != expected && JsonNode.Parse(result) is JsonObject error && error["code"] is JsonValue code)
            Console.WriteLine("SQL API error code: "+code);
        Check((int)response.StatusCode==expected,"SQL API "+method+" "+path+" -> "+expected+" (actual "+(int)response.StatusCode+")");
        return JsonNode.Parse(result)!;
    }
}
