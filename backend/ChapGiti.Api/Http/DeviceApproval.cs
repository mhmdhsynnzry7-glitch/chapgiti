using ChapGiti.Application.Notifications;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;

namespace ChapGiti.Api.Http;

internal sealed class DeviceApproval(IDataProtectionProvider provider) : IDeviceApproval
{
    private readonly ITimeLimitedDataProtector protector = provider.CreateProtector("ChapGiti.PushDevice.v1").ToTimeLimitedDataProtector();
    public string Create(Guid device, string session) => protector.Protect(device.ToString("D") + "/" + session, TimeSpan.FromMinutes(10));
    public bool Valid(Guid device, string session, string proof)
    {
        try
        {
            return protector.Unprotect(proof) == device.ToString("D") + "/" + session;
        }
        catch (CryptographicException) { return false; }
        catch (FormatException) { return false; }
    }
}
