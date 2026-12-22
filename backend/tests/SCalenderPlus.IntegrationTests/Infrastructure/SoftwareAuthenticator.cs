using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace SCalenderPlus.IntegrationTests.Infrastructure;

/// <summary>
/// A WebAuthn authenticator with one ES256 passkey, plus the browser's part of the ceremonies: answers creation and
/// request options with the credential JSON a page would send (no attestation and no transports, which are optional).
/// </summary>
internal sealed class SoftwareAuthenticator(string origin = "https://app.example.test") : IDisposable
{
    private const byte UserPresent = 0x01;
    private const byte UserVerified = 0x04;
    private const byte AttestedCredentialData = 0x40;

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _credentialId = RandomNumberGenerator.GetBytes(16);
    private string? _userHandle;
    private uint _signCount;

    /// <summary>Whether the authenticator checks its user (PIN, biometrics).</summary>
    public bool VerifiesUser { get; init; } = true;

    public string CredentialId => WebEncoders.Base64UrlEncode(_credentialId);

    public JsonObject Create(JsonNode options)
    {
        _userHandle = (string)options["user"]!["id"]!;
        var clientData = ClientData("webauthn.create", options);

        var point = _key.ExportParameters(includePrivateParameters: false).Q;

        // COSE_Key { 1: 2 (EC2), 3: -7 (ES256), -1: 1 (P-256), -2: x, -3: y }
        byte[] publicKey = [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20, .. point.X!, 0x22, 0x58, 0x20, .. point.Y!];
        byte[] authenticatorData =
        [
            .. AuthenticatorData((string)options["rp"]!["id"]!, AttestedCredentialData),
            .. new byte[16], // AAGUID
            0, (byte)_credentialId.Length,
            .. _credentialId,
            .. publicKey,
        ];

        // { "fmt": "none", "attStmt": {}, "authData": bytes }
        byte[] attestationObject =
        [
            0xA3,
            0x63, .. "fmt"u8, 0x64, .. "none"u8,
            0x67, .. "attStmt"u8, 0xA0,
            0x68, .. "authData"u8, 0x58, (byte)authenticatorData.Length, .. authenticatorData,
        ];
        return Credential(new JsonObject
        {
            ["clientDataJSON"] = WebEncoders.Base64UrlEncode(clientData),
            ["attestationObject"] = WebEncoders.Base64UrlEncode(attestationObject),
        });
    }

    public JsonObject Get(JsonNode options)
    {
        var clientData = ClientData("webauthn.get", options);
        var authenticatorData = AuthenticatorData((string)options["rpId"]!);
        var signature = _key.SignData([.. authenticatorData, .. SHA256.HashData(clientData)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return Credential(new JsonObject
        {
            ["clientDataJSON"] = WebEncoders.Base64UrlEncode(clientData),
            ["authenticatorData"] = WebEncoders.Base64UrlEncode(authenticatorData),
            ["signature"] = WebEncoders.Base64UrlEncode(signature),
            ["userHandle"] = _userHandle,
        });
    }

    public void Dispose() => _key.Dispose();

    private byte[] AuthenticatorData(string rpId, byte flags = 0)
    {
        flags |= UserPresent;
        if (VerifiesUser)
        {
            flags |= UserVerified;
        }

        var count = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(count, ++_signCount);
        return [.. SHA256.HashData(Encoding.UTF8.GetBytes(rpId)), flags, .. count];
    }

    private byte[] ClientData(string type, JsonNode options) => Encoding.UTF8.GetBytes(new JsonObject
    {
        ["type"] = type,
        ["challenge"] = (string)options["challenge"]!,
        ["origin"] = origin,
        ["crossOrigin"] = false,
    }.ToJsonString());

    private JsonObject Credential(JsonObject response) => new()
    {
        ["id"] = CredentialId,
        ["rawId"] = CredentialId,
        ["type"] = "public-key",
        ["authenticatorAttachment"] = "platform",
        ["clientExtensionResults"] = new JsonObject(),
        ["response"] = response,
    };
}
