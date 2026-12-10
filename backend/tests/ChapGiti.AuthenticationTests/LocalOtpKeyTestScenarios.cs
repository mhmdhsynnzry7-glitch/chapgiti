using ChapGiti.Application.Common;
using ChapGiti.Infrastructure.Messaging;
using ChapGiti.Infrastructure.Security;
using Microsoft.Extensions.Configuration;

namespace ChapGiti.AuthenticationTests;

internal static class LocalOtpKeyTestScenarios
{
    internal static async Task Run(Action<bool, string> check)
    {
        const string key = "quarantined-fixture-console-key";
        const string phone = "09100000001";
        const string otherPhone = "09100000002";
        const string deadline = "OTP_LOCAL_KEY_TEST_UNTIL_UTC";
        const string sampleCode = "0408";
        var root = Directory.CreateTempSubdirectory("chapgiti-otp-key-test-");
        try
        {
            var reference = Path.Combine(root.FullName, "previous-key");
            check(!MelipayamakOtpOptions.IsReplacement(key, reference), "the fixture key is pinned in the rotation reference");
            var pinned = File.ReadAllBytes(reference);
            var configuration = new ConfigurationManager();
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Otp:Enabled"] = "true",
                ["Otp:CodeLength"] = "4",
                ["Otp:ApiKey"] = key,
                ["OTP_VERIFICATION_ENABLED"] = "true",
                ["Site:Url"] = "https://127.0.0.1:3000",
                ["Notifications:VerifiedLocalRuntime"] = "true",
                ["Notifications:LocalRuntimeStartedAt"] = "2026-01-02T03:04:00.000Z",
                ["NOTIFICATIONS_PROVIDER_MODE"] = "Live",
                ["NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY"] = "true",
                ["NOTIFICATIONS_ALLOW_LIVE_TESTS"] = "true",
                ["NOTIFICATIONS_ACCEPTANCE_PHONE"] = phone
            });

            var development = new TestEnvironment { EnvironmentName = "Development" };
            var clock = new TestClock(new(2026, 1, 2, 3, 5, 0, TimeSpan.Zero));
            var options = new MelipayamakOtpOptions(configuration, development, clock, reference);
            check(!options.Available, "the current quarantined key is blocked by default in ordinary Development");

            foreach (var invalid in new[] { "true", "2026-01-02T03:04:59Z", "2026-01-02T03:19:01Z" })
            {
                configuration[deadline] = invalid;
                check(!options.Available, "unsafe, expired and oversized local windows fail closed");
            }

            configuration[deadline] = "2026-01-02T03:14:00Z";
            check(options.UsingLocalKeyTest && options.CanSend(phone) && !options.CanSend(otherPhone),
                "the explicit bounded local permit admits only the configured destination");
            using var handler = new ProviderHandler { Response = """{"code":"0408","status":"provider test response"}""" };
            using var client = new HttpClient(handler);
            var sender = new MelipayamakOtpSender(client, options, new());
            try
            {
                await sender.Send(otherPhone);
                check(false, "unexpected access to the provider from an unapproved destination");
            }
            catch (UseCaseException error)
            {
                check(error.Kind == ErrorKind.Unavailable && handler.Requests == 0,
                    "an unapproved phone cannot make any provider request in a local key test");
            }
            check(await sender.Send(phone) == sampleCode && handler.Requests == 1, "the OTP adapter uses the provider-issued code with no fallback code");

            var protection = new OtpCodeProtector(options);
            var hash = protection.Hash("challenge", phone, "reset", sampleCode);
            check(protection.Matches(hash, "challenge", phone, "reset", sampleCode) &&
                !protection.Matches(hash, "challenge", phone, "register", sampleCode) &&
                !protection.Matches(hash, "challenge", phone, "reset", "9999") &&
                !protection.Matches(hash, "challenge", otherPhone, "reset", sampleCode),
                "local test codes remain challenge-, phone- and purpose-bound and are compared to the real code");
            var separateRuntime = new MelipayamakOtpOptions(configuration, development, clock, reference);
            var production = new MelipayamakOtpOptions(configuration, new TestEnvironment { EnvironmentName = "Production" }, clock, reference);
            check(!production.UsingLocalKeyTest &&
                new OtpCodeProtector(production).Hash("challenge", phone, "reset", sampleCode) != hash &&
                !new OtpCodeProtector(separateRuntime).Matches(hash, "challenge", phone, "reset", sampleCode),
                "local test hashes use a per-process secret rather than the quarantined provider key, with no change to Production");
            var legacyAcceptance = new MelipayamakOtpOptions(configuration,
                new TestEnvironment { EnvironmentName = NotificationAcceptance.EnvironmentName }, clock, reference);
            check(!legacyAcceptance.Available, "the opt-in does not bypass the separate acceptance profile's rotation rule");

            foreach (var (setting, invalidValue) in new[]
            {
                ("OTP_VERIFICATION_ENABLED", "false"),
                ("Notifications:VerifiedLocalRuntime", "false"),
                ("NOTIFICATIONS_ALLOW_LIVE_TESTS", "false"),
                ("Site:Url", "https://example.test:3000"),
                ("NOTIFICATIONS_ACCEPTANCE_PHONE", "")
            })
            {
                var original = configuration[setting];
                configuration[setting] = invalidValue;
                check(!options.Available, "a local test cannot bypass the guard for " + setting);
                configuration[setting] = original;
            }

            clock.UtcNow = new(2026, 1, 2, 3, 14, 0, TimeSpan.Zero);
            check(!options.Available && !protection.Matches(hash, "challenge", phone, "reset", sampleCode),
                "the local key exception closes at the UTC deadline");
            check(File.ReadAllBytes(reference).SequenceEqual(pinned), "the temporary permission never rewrites the rotation reference");

            File.WriteAllBytes(reference, [1]);
            clock.UtcNow = new(2026, 1, 2, 3, 5, 0, TimeSpan.Zero);
            check(!options.Available, "a broken fingerprint cannot be used to approve the current key");
        }
        finally
        {
            foreach (var file in root.EnumerateFiles()) file.Delete();
            root.Delete();
        }
    }

    private sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
