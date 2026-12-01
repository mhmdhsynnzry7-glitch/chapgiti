namespace ChapGiti.Application.Notifications;

public interface IDeviceApproval
{
    string Create(Guid device, string session);
    bool Valid(Guid device, string session, string proof);
}
