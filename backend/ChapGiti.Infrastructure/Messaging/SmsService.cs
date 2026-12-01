using ChapGiti.Application.Notifications;

namespace ChapGiti.Infrastructure.Messaging;

// Existing admin status contract. Business messages are now sent only by the durable worker.
internal sealed class SmsService(NotificationChannels channels) : ISmsNotifier
{
    public SmsAvailability Availability => new(channels.Sms,!string.IsNullOrWhiteSpace(channels.Username) && !string.IsNullOrWhiteSpace(channels.Password),!string.IsNullOrWhiteSpace(channels.BodyId));
}
