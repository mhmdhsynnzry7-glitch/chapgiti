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
                ["NOTIFICATIONS_PROVIDER_MODE"] = "Live",
                ["NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY"] = "true",
                ["NOTIFICATIONS_ALLOW_LIVE_TESTS"] = "true",
                ["NOTIFICATIONS_ACCEPTANCE_PHONE"] = phone
            });

            var development = new TestEnvironment { EnvironmentName = "Development" };
            var options = new MelipayamakOtpOptions(configuration, development, reference);
            check(options.CanSend(phone) && options.CanSend(otherPhone) && !options.CanSend("invalid"),
                "ordinary local OTP accepts valid Iranian mobiles and rejects malformed destinations");
            using var handler = new ProviderHandler { Response = """{"code":"0408","status":"provider test response"}""" };
            using var client = new HttpClient(handler);
            var sender = new MelipayamakOtpSender(client, options, new());
            try
            {
                await sender.Send("invalid");
                check(false, "unexpected access to the provider from an invalid destination");
            }
            catch (UseCaseException error)
            {
                check(error.Kind == ErrorKind.Unavailable && handler.Requests == 0,
                    "an invalid phone cannot make any provider request in ordinary local Development");
            }
            check(await sender.Send(phone) == sampleCode && handler.Requests == 1, "the OTP adapter uses the provider-issued code with no fallback code");

            configuration["NOTIFICATIONS_ALLOW_LIVE_TESTS"]="false";
            configuration["NOTIFICATIONS_ACCEPTANCE_PHONE"]=null;
            check(await sender.Send(otherPhone)==sampleCode && handler.Requests==2,
                "ordinary customer OTP uses the mock Console transport without a test number or manual-send opt-in");
            var protection = new OtpCodeProtector(options);
            var hash = protection.Hash("challenge", phone, "reset", sampleCode);
            check(protection.Matches(hash, "challenge", phone, "reset", sampleCode) &&
                !protection.Matches(hash, "challenge", phone, "register", sampleCode) &&
                !protection.Matches(hash, "challenge", phone, "reset", "9999") &&
                !protection.Matches(hash, "challenge", otherPhone, "reset", sampleCode),
                "local codes remain challenge-, phone- and purpose-bound and are compared to the real code");
            var separateRuntime = new MelipayamakOtpOptions(configuration, development, reference);
            var production = new MelipayamakOtpOptions(configuration, new TestEnvironment { EnvironmentName = "Production" }, reference);
            check(production.CanSend(otherPhone) &&
                new OtpCodeProtector(production).Hash("challenge", phone, "reset", sampleCode) != hash &&
                !new OtpCodeProtector(separateRuntime).Matches(hash, "challenge", phone, "reset", sampleCode),
                "ordinary local hashes use a per-process secret, and Production retains its existing digest and recipient behavior");
            var legacyAcceptance = new MelipayamakOtpOptions(configuration,
                new TestEnvironment { EnvironmentName = NotificationAcceptance.EnvironmentName }, reference);
            check(!legacyAcceptance.Available, "the isolated acceptance profile retains its own rotation rule");

            foreach (var (setting, invalidValue) in new[]
            {
                ("OTP_VERIFICATION_ENABLED", "false"),
                ("Notifications:VerifiedLocalRuntime", "false"),
                ("NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY", "false"),
                ("Site:Url", "https://example.test:3000")
            })
            {
                var original = configuration[setting];
                configuration[setting] = invalidValue;
                check(!options.Available, "ordinary local OTP still enforces " + setting);
                configuration[setting] = original;
            }

            check(File.ReadAllBytes(reference).SequenceEqual(pinned), "ordinary local OTP leaves the legacy rotation reference as found");
            File.WriteAllBytes(reference, [1]);
            check(options.CanSend(phone) && !legacyAcceptance.Available,
                "a malformed legacy pin has no effect on ordinary local OTP and fails closed in isolated acceptance");
            File.Delete(reference);
            check(options.CanSend(phone) && !File.Exists(reference),
                "ordinary local OTP does not initialize or depend on a legacy rotation reference");
        }
        finally
        {
            foreach (var file in root.EnumerateFiles()) file.Delete();
            root.Delete();
        }
    }

}
