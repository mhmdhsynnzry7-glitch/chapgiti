using ChapGiti.Application.Notifications;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;

namespace ChapGiti.Api.Http;

internal sealed class DeviceApproval(IDataProtectionProvider provider) : IDeviceApproval
{
    private readonly ITimeLimitedDataProtector protector = provider.CreateProtector("ChapGiti.PushDevice.v1").ToTimeLimitedDataProtector();
    private ITimeLimitedDataProtector Pending(Guid device) => provider.CreateProtector("ChapGiti.AcceptanceSubscriber.v1", device.ToString("N")).ToTimeLimitedDataProtector();

    public string ProtectSubscriber(Guid device, Guid subscriber) =>
        Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(Pending(device).Protect(subscriber.ToByteArray(), TimeSpan.FromMinutes(10)));

    public Guid? ReadSubscriber(Guid device, string encrypted)
    {
        try
        {
            var bytes = Pending(device).Unprotect(Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(encrypted), out _);
            return bytes.Length == 16 ? new Guid(bytes) : null;
        }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }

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
