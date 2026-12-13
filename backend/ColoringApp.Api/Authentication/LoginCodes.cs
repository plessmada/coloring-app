using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;

namespace ColoringApp.Api.Authentication;

internal sealed class LoginCodes(IConfiguration configuration)
{
    private readonly byte[]? key = ReadKey(configuration["Authentication:CodeKey"]);

    public bool IsConfigured => key is not null;

    public static bool TryGetEmail(string? input, out string email)
    {
        email = input?.Trim() ?? "";
        return email.Length is > 0 and <= 254 && !email.Any(char.IsControl) &&
            MailAddress.TryCreate(email, out var address) && address.Address == email &&
            Encoding.UTF8.GetByteCount(email) <= 254 && Encoding.UTF8.GetByteCount(address.User) <= 64;
    }

    public static string Generate() => RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    public static bool IsValidCode(string? code) => code is { Length: 6 } && code.All(char.IsAsciiDigit);

    public byte[] Hash(Guid id, string code)
    {
        Span<byte> message = stackalloc byte[22];
        id.TryWriteBytes(message);
        Encoding.ASCII.GetBytes(code, message[16..]);
        return HMACSHA256.HashData(key!, message);
    }

    private static byte[]? ReadKey(string? value)
    {
        Span<byte> bytes = stackalloc byte[32];
        return value is not null && Convert.TryFromBase64String(value, bytes, out var written) && written == bytes.Length
            ? bytes.ToArray()
            : null;
    }
}
