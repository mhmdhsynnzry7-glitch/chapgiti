using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace ChapGiti.Infrastructure.Messaging;

public sealed class MelipayamakOtpOptions
{
    private static string RotationFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ChapGiti", "NotificationAcceptance", "otp-before-rotation");
    private readonly IConfiguration configuration;
    private readonly IHostEnvironment? environment;
    private readonly string referenceFile;
    private readonly Lazy<byte[]> localProtectionKey = new(() => RandomNumberGenerator.GetBytes(32));

    public MelipayamakOtpOptions(IConfiguration configuration, IHostEnvironment? environment = null)
        : this(configuration, environment, RotationFile) { }

    internal MelipayamakOtpOptions(IConfiguration configuration, IHostEnvironment? environment, string referenceFile)
    {
        this.configuration = configuration;
        this.environment = environment;
        this.referenceFile = referenceFile;
    }

    private static bool ValidKey(string key) => Regex.IsMatch(key, @"\A[a-zA-Z0-9_-]{16,256}\z");

    // This reference belongs to the legacy isolated acceptance profile only.
    internal static bool IsReplacement(string key, string file)
    {
        if (!ValidKey(key)) return false;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (!File.Exists(file))
        {
            // Create once under the Windows user's private profile. An interrupted write fails closed.
            using var initial = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            initial.Write(digest);
            return false;
        }

        var original = File.ReadAllBytes(file);
        return original.Length == digest.Length && !CryptographicOperations.FixedTimeEquals(original, digest);
    }

    public static void RememberPreviousKey(string? key)
    {
        if (!string.IsNullOrWhiteSpace(key)) IsReplacement(key.Trim(), RotationFile);
    }

    private bool Local => environment?.IsDevelopment() == true;
    private bool IsolatedAcceptance => NotificationAcceptance.Enabled(environment);
    public bool RecipientAllowed(string phone) => !(Local || IsolatedAcceptance) || NotificationAcceptance.PhoneAllowed(configuration, phone);
    public bool CanSend(string phone) => RecipientAllowed(phone) && Available;
    public bool Enabled => configuration.GetValue<bool>("Otp:Enabled");
    public string ApiKey => configuration["Otp:ApiKey"]?.Trim() ?? "";
    public int CodeLength => configuration.GetValue<int?>("Otp:CodeLength") ?? 4;
    public bool Available => AvailableWithKey(ApiKey);

    private bool AvailableWithKey(string key)
    {
        if (!Enabled || CodeLength is < 4 or > 10 || !ValidKey(key)) return false;
        if (Local)
            return NotificationAcceptance.LocalLiveAllowed(configuration, environment) &&
                RecipientAllowed(configuration["NOTIFICATIONS_ACCEPTANCE_PHONE"] ?? "") &&
                bool.TryParse(configuration["OTP_VERIFICATION_ENABLED"] ?? configuration["Otp:VerificationEnabled"] ?? "true", out var verification) &&
                verification;

        return !IsolatedAcceptance || IsReplacement(key, referenceFile);
    }

    internal byte[]? ProtectionKey(string phone)
    {
        var key = ApiKey;
        if (!RecipientAllowed(phone) || !AvailableWithKey(key)) return null;

        // Local challenge digests must stay independent of the provider credential.
        return Local ? localProtectionKey.Value
            : HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes("ChapGiti.OTP.v1"));
    }
}
