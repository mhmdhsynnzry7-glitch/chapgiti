using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace ChapGiti.Infrastructure.Messaging;

public sealed class MelipayamakOtpOptions(IConfiguration configuration, IHostEnvironment? environment = null)
{
    private static string RotationFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ChapGiti", "NotificationAcceptance", "otp-before-rotation");
    internal static bool IsReplacement(string key, string file)
    {
        if (!Regex.IsMatch(key, @"\A[a-zA-Z0-9_-]{16,256}\z")) return false;
        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (!File.Exists(file))
        {
            // Create once under the Windows user's private profile. An interrupted write fails closed.
            using var initial = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            initial.Write(digest);
            return false;
        }
        var original = File.ReadAllBytes(file);
        return original.Length == digest.Length && !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(original, digest);
    }

    public static void RememberPreviousKey(string? key)
    {
        if (!string.IsNullOrWhiteSpace(key)) IsReplacement(key.Trim(), RotationFile);
    }

    private bool Local => environment?.IsDevelopment() == true;
    private bool Guarded => Local || NotificationAcceptance.Enabled(environment);
    private bool KeyAllowed => !Guarded ||
        (!Local || NotificationAcceptance.LocalLiveAllowed(configuration, environment)) &&
        IsReplacement(ApiKey, RotationFile);
    public bool CanSend(string phone) => !Guarded ||
        NotificationAcceptance.PhoneAllowed(configuration, phone) && KeyAllowed;
    public bool Enabled => configuration.GetValue<bool>("Otp:Enabled");
    public string ApiKey => configuration["Otp:ApiKey"]?.Trim() ?? "";
    public int CodeLength => configuration.GetValue<int?>("Otp:CodeLength") ?? 4;
    public bool Available => Enabled && KeyAllowed && CodeLength is >= 4 and <= 10 &&
        Regex.IsMatch(ApiKey, "^[a-zA-Z0-9_-]{16,256}$");
}
