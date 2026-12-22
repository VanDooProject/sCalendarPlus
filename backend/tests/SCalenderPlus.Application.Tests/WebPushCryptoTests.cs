using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NodaTime;
using SCalenderPlus.Application.Push;

namespace SCalenderPlus.Application.Tests;

public sealed class WebPushCryptoTests
{
    /// <summary>The example of RFC 8291, appendix A.</summary>
    [Fact]
    public void Encrypts_like_the_example_of_the_rfc()
    {
        var senderKey = Decode("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = senderKey[1..33], Y = senderKey[33..] },
            D = Decode("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
        });

        var body = WebPushCrypto.Encrypt(
            "When I grow up, I want to be a watermelon"u8,
            Decode("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"),
            Decode("BTBZMqHH6r4Tts7J_aSIgg"),
            sender,
            Decode("DGv6ra1nlYgDCS1FRnbzlw"));

        Assert.Equal(
            "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            Base64Url.EncodeToString(body));
    }

    [Fact]
    public void Identifies_the_server_with_a_signed_token()
    {
        var (publicKey, privateKey) = NewKeys();
        var now = Instant.FromUtc(2026, 12, 22, 9, 0);

        var header = WebPushCrypto.VapidHeader(new Uri("https://push.example.test:8443/send/secret"), "https://app.example.test", publicKey, privateKey, now);

        Assert.EndsWith($", k={publicKey}", header, StringComparison.Ordinal);
        var token = header["vapid t=".Length..header.IndexOf(',', StringComparison.Ordinal)].Split('.');
        Assert.Equal("ES256", (string?)JsonNode.Parse(Decode(token[0]))!["alg"]);
        var claims = JsonNode.Parse(Decode(token[1]))!;
        Assert.Equal("https://push.example.test:8443", (string?)claims["aud"]);
        Assert.Equal("https://app.example.test", (string?)claims["sub"]);
        Assert.InRange((long)claims["exp"]!, now.ToUnixTimeSeconds() + 1, now.ToUnixTimeSeconds() + 86400);

        var point = Decode(publicKey);
        using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[1..33], Y = point[33..] } });
        Assert.True(key.VerifyData(Encoding.ASCII.GetBytes($"{token[0]}.{token[1]}"), Decode(token[2]), HashAlgorithmName.SHA256));
    }

    [Fact]
    public void Options_need_both_keys_of_a_pair_or_none()
    {
        var (publicKey, privateKey) = NewKeys();
        Assert.True(new WebPushOptions().IsValid());
        Assert.True(new WebPushOptions { VapidPublicKey = publicKey, VapidPrivateKey = privateKey }.IsValid());
        Assert.False(new WebPushOptions { VapidPublicKey = publicKey }.IsValid());
        Assert.False(new WebPushOptions { VapidPrivateKey = privateKey }.IsValid());
        Assert.False(new WebPushOptions { VapidPublicKey = publicKey, VapidPrivateKey = NewKeys().Private }.IsValid());
        Assert.False(new WebPushOptions { VapidPublicKey = "?", VapidPrivateKey = privateKey }.IsValid());
    }

    private static (string Public, string Private) NewKeys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(includePrivateParameters: true);
        return (Base64Url.EncodeToString(WebPushCrypto.Encode(parameters.Q)), Base64Url.EncodeToString(parameters.D));
    }

    private static byte[] Decode(string value) => Base64Url.DecodeFromChars(value);
}
