using ChapGiti.Domain.Printing;
using ChapGiti.Application.Notifications;
using ChapGiti.Infrastructure.Content;
using ChapGiti.Infrastructure.Messaging;
using ChapGiti.Infrastructure.Persistence;
using ChapGiti.Infrastructure.Persistence.Repositories;
using ChapGiti.Infrastructure.Security;
using ChapGiti.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ChapGiti.Application.Realtime;
using ChapGiti.Infrastructure.Realtime;
using ChapGiti.Infrastructure.Persistence.Ef;
using Microsoft.EntityFrameworkCore;
namespace ChapGiti.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddHttpClient();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(provider => OtpVerificationConfiguration.Read(
            provider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(),
            provider.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>()));
        services.AddSingleton<MelipayamakOtpOptions>();
        services.AddSingleton<IOtpCodeProtector, OtpCodeProtector>();
        services.AddHttpClient<IOtpSender, MelipayamakOtpSender>()
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var options = sp.GetRequiredService<MelipayamakOtpOptions>();
                return new ConsoleSmsRequestHandler(MelipayamakOtpSender.Endpoint, () => options.ApiKey,
                    new SocketsHttpHandler { AllowAutoRedirect = false, ActivityHeadersPropagator = null });
            });
        services.AddScoped<IOtpRepository, OtpRepository>();
        services.AddDbContext<ChapGitiDbContext>((provider, options) => options.UseSqlServer(
            provider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>().GetConnectionString("SqlServer"), sql => sql.UseCompatibilityLevel(150)).AddInterceptors(EfConnectionOptionsInterceptor.Instance));
        services.AddScoped<SqlStore>();
        services.TryAddSingleton<IRealtimeDispatcher, NoRealtimeDispatcher>();
        services.AddScoped<CommittedUpdates>();
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<SqlStore>());
        services.AddScoped<IDatabaseMaintenance, DatabaseMaintenance>();
        services.AddSingleton<IContentDefaults, ContentDefaults>();
        services.AddSingleton<IPrintingReport, Reporting.PrintingReport>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton(provider =>
        {
            var config = provider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
            var count = Math.Clamp(config.GetValue("Support:MaxAttachments",3),1,3);
            var bytes = Math.Clamp(config.GetValue("Uploads:MaxFileBytes", PrivateDocumentFormat.MaxBytes),1024,PrivateDocumentFormat.MaxBytes);
            return new ChapGiti.Application.Features.TicketAttachmentPolicy(count, bytes);
        });
        services.AddSingleton<IPrivateFileStore, PrivateFileStore>();
        services.AddSingleton<IPrivateErrorLog, PrivateErrorLog>();
        services.AddSingleton<NotificationChannels>();
        services.AddScoped<NotificationDeliveryStore>();
        services.AddScoped<INotificationManagement>(p=>p.GetRequiredService<NotificationDeliveryStore>());
        services.AddScoped<INotificationDeliveryQueue>(p=>p.GetRequiredService<NotificationDeliveryStore>());
        services.AddHttpClient<PushfaTransport>().RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler {AllowAutoRedirect=false});
        services.AddHttpClient<MelipayamakNotificationTransport>().RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(sp => new ConsoleSmsRequestHandler(sp.GetRequiredService<NotificationChannels>(),
                new SocketsHttpHandler { AllowAutoRedirect = false, ActivityHeadersPropagator = null }));
        services.AddScoped<INotificationTransport>(p=>p.GetRequiredService<NotificationChannels>().Simulated ? new MockNotificationTransport("push") : p.GetRequiredService<PushfaTransport>());
        services.AddScoped<INotificationTransport>(p=>p.GetRequiredService<NotificationChannels>().Simulated ? new MockNotificationTransport("sms") : p.GetRequiredService<MelipayamakNotificationTransport>());
        services.AddHostedService<NotificationWorker>();
        services.AddScoped<ISmsNotifier, SmsService>();
        services.AddScoped<IAccountRepository, AccountRepository>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<ChapGiti.Application.Orders.IOrderInboxRepository, OrderInboxRepository>();
        services.AddScoped<IOrderQuoteRepository, OrderQuoteRepository>();
        services.AddScoped<IOrderCorrectionRepository, OrderCorrectionRepository>();
        services.AddScoped<IOrderViewRepository, OrderViewRepository>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<ITicketRepository, TicketRepository>();
        services.AddScoped<IAdminOrderRepository, AdminOrderRepository>();
        services.AddScoped<IAdminContentRepository, AdminContentRepository>();
        services.AddScoped<IContentRepository, ContentRepository>();
        services.AddScoped<IPrintCatalogRepository, PrintCatalogRepository>();
        services.AddScoped<ICutTariffRepository, CutTariffRepository>();
        services.AddScoped<IMagazineRepository, MagazineRepository>();
        services.AddScoped<ISessionRepository, SessionRepository>();
        services.AddScoped<IAccessSessionRepository, AccessSessionRepository>();
        services.AddScoped<IUserManagementRepository, UserManagementRepository>();
        services.AddScoped<ICustomerActivityRepository, CustomerActivityRepository>();
        services.AddSingleton(provider =>
        {
            var configuration = provider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
            var value = configuration["Otp:LifetimeSeconds"] ?? "120";
            if (!int.TryParse(value, out var seconds) || seconds is < 60 or > 600)
                throw new InvalidOperationException("Otp:LifetimeSeconds must be between 60 and 600.");
            return new ChapGiti.Application.Authentication.AuthenticationPolicy(seconds);
        });
        return services;
    }
}
