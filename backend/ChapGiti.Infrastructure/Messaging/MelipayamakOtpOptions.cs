using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace ChapGiti.Infrastructure.Messaging;

public sealed class MelipayamakOtpOptions
{
    private enum KeyUse { Blocked, Regular, LocalTest }

    private const string TestDeadlineSetting = "OTP_LOCAL_KEY_TEST_UNTIL_UTC";
    private const string DeadlineFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    private const string StartFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private const DateTimeStyles UtcStyles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
    private static string RotationFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ChapGiti", "NotificationAcceptance", "otp-before-rotation");
    private readonly IConfiguration configuration;
    private readonly IHostEnvironment? environment;
    private readonly TimeProvider clock;
    private readonly string referenceFile;
    private readonly Lazy<byte[]> localProtectionKey = new(() => RandomNumberGenerator.GetBytes(32));

    public MelipayamakOtpOptions(IConfiguration configuration, IHostEnvironment? environment = null, TimeProvider? clock = null)
        : this(configuration, environment, clock ?? TimeProvider.System, RotationFile) { }

    internal MelipayamakOtpOptions(IConfiguration configuration, IHostEnvironment? environment, TimeProvider clock, string referenceFile)
    {
        this.configuration = configuration;
        this.environment = environment;
        this.clock = clock;
        this.referenceFile = referenceFile;
    }

    private static bool ValidKey(string key) => Regex.IsMatch(key, @"\A[a-zA-Z0-9_-]{16,256}\z");

    private static KeyUse CompareWithRotationReference(string key, string file)
    {
        if (!ValidKey(key)) return KeyUse.Blocked;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (!File.Exists(file))
        {
            // Create once under the Windows user's private profile. An interrupted write fails closed.
            using var initial = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            initial.Write(digest);
            return KeyUse.Blocked;
        }

        var original = File.ReadAllBytes(file);
        if (original.Length != digest.Length) return KeyUse.Blocked;
        return CryptographicOperations.FixedTimeEquals(original, digest) ? KeyUse.LocalTest : KeyUse.Regular;
    }

    internal static bool IsReplacement(string key, string file) => CompareWithRotationReference(key, file) == KeyUse.Regular;

    public static void RememberPreviousKey(string? key)
    {
        if (!string.IsNullOrWhiteSpace(key)) CompareWithRotationReference(key.Trim(), RotationFile);
    }

    private bool Local => environment?.IsDevelopment() == true;
    private bool Guarded => Local || NotificationAcceptance.Enabled(environment);
    public bool RecipientAllowed(string phone) => !Guarded || NotificationAcceptance.PhoneAllowed(configuration, phone);
    public bool CanSend(string phone) => RecipientAllowed(phone) && Available;
    public bool Enabled => configuration.GetValue<bool>("Otp:Enabled");
    public string ApiKey => configuration["Otp:ApiKey"]?.Trim() ?? "";
    public int CodeLength => configuration.GetValue<int?>("Otp:CodeLength") ?? 4;
    public bool Available => CurrentKeyUse(ApiKey) != KeyUse.Blocked;
    public bool UsingLocalKeyTest => CurrentKeyUse(ApiKey) == KeyUse.LocalTest;

    private KeyUse CurrentKeyUse(string key)
    {
        if (!Enabled || CodeLength is < 4 or > 10 || !ValidKey(key)) return KeyUse.Blocked;
        if (!Guarded) return KeyUse.Regular;
        if (Local && !NotificationAcceptance.LocalLiveAllowed(configuration, environment)) return KeyUse.Blocked;

        var comparison = CompareWithRotationReference(key, referenceFile);
        return comparison == KeyUse.LocalTest && !TestWindowAllowed() ? KeyUse.Blocked : comparison;
    }

    private bool TestWindowAllowed()
    {
        if (!Local || !RecipientAllowed(configuration["NOTIFICATIONS_ACCEPTANCE_PHONE"] ?? "") ||
            !bool.TryParse(configuration["OTP_VERIFICATION_ENABLED"] ?? configuration["Otp:VerificationEnabled"], out var verification) ||
            !verification)
            return false;

        var now = clock.GetUtcNow();
        return DateTimeOffset.TryParseExact(configuration["Notifications:LocalRuntimeStartedAt"], StartFormat, CultureInfo.InvariantCulture, UtcStyles, out var start) &&
            DateTimeOffset.TryParseExact(configuration[TestDeadlineSetting], DeadlineFormat, CultureInfo.InvariantCulture, UtcStyles, out var deadline) &&
            now >= start && now < deadline && deadline - start <= TimeSpan.FromMinutes(15);
    }

    internal byte[]? ProtectionKey(string phone)
    {
        if (!RecipientAllowed(phone)) return null;
        var key = ApiKey;
        return CurrentKeyUse(key) switch
        {
            // A potentially exposed provider key cannot protect these short codes at rest.
            KeyUse.LocalTest => localProtectionKey.Value,
            KeyUse.Regular => HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes("ChapGiti.OTP.v1")),
            _ => null
        };
    }
}
