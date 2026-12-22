using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NodaTime;

namespace SCalenderPlus.Application.Push;

/// <summary>Message encryption (RFC 8291 with <c>aes128gcm</c>, RFC 8188) and the server's identification (VAPID, RFC 8292) of web push.</summary>
public static class WebPushCrypto
{
    /// <summary>What every push service accepts, including header and tag (RFC 8291 §4).</summary>
    public const int MaxBodyLength = 4096;

    /// <summary>Length of an uncompressed P-256 point: 0x04, x, y.</summary>
    public const int PublicKeyLength = 65;
    public const int AuthLength = 16;

    private const int SaltLength = 16;
    private const int TagLength = 16;
    private const int HeaderLength = SaltLength + 4 + 1 + PublicKeyLength;

    public const int MaxPayloadLength = MaxBodyLength - HeaderLength - TagLength - 1;

    /// <summary>Encrypts <paramref name="payload"/> for the browser with these keys; a fresh key pair and salt per message.</summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> payload, byte[] p256dh, byte[] auth)
    {
        using var sender = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Encrypt(payload, p256dh, auth, sender, RandomNumberGenerator.GetBytes(SaltLength));
    }

    internal static byte[] Encrypt(ReadOnlySpan<byte> payload, byte[] p256dh, byte[] auth, ECDiffieHellman sender, byte[] salt)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(payload.Length, MaxPayloadLength);
        using var receiver = ECDiffieHellman.Create(PublicKey(p256dh));
        var senderKey = Encode(sender.ExportParameters(includePrivateParameters: false).Q);
        var shared = sender.DeriveRawSecretAgreement(receiver.PublicKey);
        var input = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, auth, [.. "WebPush: info\0"u8, .. p256dh, .. senderKey]);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());

        // One record: header (salt, record size, key id = sender's key), then the payload with the end marker 0x02.
        var body = new byte[HeaderLength + payload.Length + 1 + TagLength];
        salt.CopyTo(body, 0);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(SaltLength), MaxBodyLength);
        body[SaltLength + 4] = PublicKeyLength;
        senderKey.CopyTo(body, SaltLength + 5);
        byte[] plain = [.. payload, 2];
        using var aes = new AesGcm(key, TagLength);
        aes.Encrypt(nonce, plain, body.AsSpan(HeaderLength, plain.Length), body.AsSpan(HeaderLength + plain.Length));
        return body;
    }

    /// <summary>The <c>Authorization</c> header value: a token signed for the push service at <paramref name="endpoint"/>.</summary>
    public static string VapidHeader(Uri endpoint, string subject, string publicKey, string privateKey, Instant now)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        using var key = VapidKey(publicKey, privateKey);
        var claims = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["aud"] = endpoint.GetLeftPart(UriPartial.Authority),
            ["exp"] = (now + Duration.FromHours(12)).ToUnixTimeSeconds(), // at most 24 hours
            ["sub"] = subject,
        });
        var unsigned = $"{Base64Url.EncodeToString("""{"typ":"JWT","alg":"ES256"}"""u8)}.{Base64Url.EncodeToString(claims)}";
        var signature = key.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256);
        return $"vapid t={unsigned}.{Base64Url.EncodeToString(signature)}, k={publicKey}";
    }

    /// <summary>Whether these are a VAPID key pair (base64url).</summary>
    public static bool IsKeyPair(string publicKey, string privateKey)
    {
        try
        {
            using var key = VapidKey(publicKey, privateKey);
            using var other = ECDsa.Create(PublicKey(Base64Url.DecodeFromChars(publicKey)));
            return other.VerifyData("x"u8, key.SignData("x"u8, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256);
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Whether <paramref name="key"/> is a point on P-256.</summary>
    public static bool IsPublicKey(byte[] key)
    {
        try
        {
            using var _ = ECDiffieHellman.Create(PublicKey(key));
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    internal static byte[] Encode(ECPoint point) => [4, .. point.X!, .. point.Y!];

    private static ECDsa VapidKey(string publicKey, string privateKey) =>
        ECDsa.Create(PublicKey(Base64Url.DecodeFromChars(publicKey)) with { D = Base64Url.DecodeFromChars(privateKey) });

    private static ECParameters PublicKey(byte[] key) => key is [4, ..] && key.Length == PublicKeyLength
        ? new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = key[1..33], Y = key[33..] } }
        : throw new CryptographicException("Not an uncompressed P-256 point.");
}
