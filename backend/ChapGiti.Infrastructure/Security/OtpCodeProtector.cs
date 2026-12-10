using System.Security.Cryptography;
using System.Text;
using ChapGiti.Infrastructure.Messaging;

namespace ChapGiti.Infrastructure.Security;

public sealed class OtpCodeProtector(MelipayamakOtpOptions options) : IOtpCodeProtector
{
    public string Hash(string challengeId, string phone, string purpose, string code)
    {
        var key = options.ProtectionKey(phone) ?? throw new InvalidOperationException("OTP is not configured for this recipient.");
        return Digest(key, challengeId, phone, purpose, code);
    }

    public bool Matches(string expectedHash, string challengeId, string phone, string purpose, string code)
    {
        if (expectedHash.Length != 64 || options.ProtectionKey(phone) is not { } key) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedHash),
            Encoding.ASCII.GetBytes(Digest(key, challengeId, phone, purpose, code)));
    }

    private static string Digest(byte[] key, string challengeId, string phone, string purpose, string code) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(challengeId + "|" + phone + "|" + purpose + "|" + code)));
}
