namespace ChapGiti.Application.Notifications;

public interface IDeviceApproval
{
    string ProtectSubscriber(Guid device, Guid subscriber);
    Guid? ReadSubscriber(Guid device, string encrypted);
    string Create(Guid device, string session);
    bool Valid(Guid device, string session, string proof);
}
