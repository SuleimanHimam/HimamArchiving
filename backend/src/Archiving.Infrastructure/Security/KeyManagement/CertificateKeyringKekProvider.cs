using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;

namespace Archiving.Infrastructure.Security.KeyManagement;

/// <summary>
/// Keyring sealed with an RSA certificate, so every application server that has the same certificate
/// (with its private key) in <c>LocalMachine\My</c> can open the same keyring file on shared storage.
/// This is what lets a document encrypted on App1 be opened on App2.
///
/// <para>The boundary moves from "this machine" to "this certificate's private key": whoever holds the
/// private key and the keyring file holds every KEK. Import the PFX as non-exportable, grant the service
/// account read on the private key only, and keep the PFX itself offline (it is the recovery copy).</para>
///
/// <para>Sealed layout: <c>"AKR2" || SHA-1 thumbprint (20) || len (2, BE) || RSA-OAEP-SHA256(content key)
/// || nonce (12) || tag (16) || AES-256-GCM(keyring)</c>. The header is authenticated as AAD, and the
/// thumbprint lets a wrong certificate fail with a clear message instead of a padding error.</para>
/// </summary>
public sealed class CertificateKeyringKekProvider : KeyringKekProvider
{
    private static readonly byte[] Magic = "AKR2"u8.ToArray();
    private const int ThumbLen = 20, NonceLen = 12, TagLen = 16, KeyLen = 32;

    private readonly X509Certificate2 _cert;

    public CertificateKeyringKekProvider(IOptions<KmsOptions> options)
        : this(options.Value.KeyringPath, Find(options.Value.CertificateThumbprint)) { }

    public CertificateKeyringKekProvider(string keyringPath, X509Certificate2 certificate) : base(keyringPath)
    {
        using var rsa = certificate.GetRSAPublicKey()
            ?? throw new InvalidOperationException("Kms:CertificateThumbprint must name an RSA certificate.");
        if (rsa.KeySize < 2048)
            throw new InvalidOperationException("The keyring certificate must use an RSA key of at least 2048 bits.");
        if (!certificate.HasPrivateKey)
            throw new InvalidOperationException(
                "The keyring certificate has no private key in this store, or the service account cannot read it.");
        _cert = certificate;
    }

    public override string Name => "CertificateKeyring";

    protected override byte[] Seal(byte[] plaintext)
    {
        var contentKey = RandomNumberGenerator.GetBytes(KeyLen);
        try
        {
            using var rsa = _cert.GetRSAPublicKey()!;
            var wrappedKey = rsa.Encrypt(contentKey, RSAEncryptionPadding.OaepSHA256);

            var headerLen = Magic.Length + ThumbLen + 2 + wrappedKey.Length;
            var output = new byte[headerLen + NonceLen + TagLen + plaintext.Length];
            var span = output.AsSpan();
            Magic.CopyTo(span);
            _cert.GetCertHash().CopyTo(span[Magic.Length..]);
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(Magic.Length + ThumbLen, 2), (ushort)wrappedKey.Length);
            wrappedKey.CopyTo(span[(Magic.Length + ThumbLen + 2)..]);

            var nonce = span.Slice(headerLen, NonceLen);
            RandomNumberGenerator.Fill(nonce);
            using var gcm = new AesGcm(contentKey, TagLen);
            gcm.Encrypt(nonce, plaintext, span[(headerLen + NonceLen + TagLen)..],
                span.Slice(headerLen + NonceLen, TagLen), span[..headerLen]);
            return output;
        }
        finally { CryptographicOperations.ZeroMemory(contentKey); }
    }

    protected override byte[] Unseal(byte[] sealedBytes)
    {
        ReadOnlySpan<byte> s = sealedBytes;
        var fixedHeader = Magic.Length + ThumbLen + 2;
        if (s.Length < fixedHeader + NonceLen + TagLen || !s[..Magic.Length].SequenceEqual(Magic))
            throw new CryptographicException(
                "The keyring is not certificate-sealed. Convert it first (Archiving.Api.exe kms-convert-keyring).");
        if (!s.Slice(Magic.Length, ThumbLen).SequenceEqual(_cert.GetCertHash()))
            throw new CryptographicException(
                $"The keyring was sealed with a different certificate (thumbprint {Convert.ToHexString(s.Slice(Magic.Length, ThumbLen))}).");

        var wrappedLen = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(Magic.Length + ThumbLen, 2));
        var headerLen = fixedHeader + wrappedLen;
        if (s.Length < headerLen + NonceLen + TagLen) throw new CryptographicException("Keyring is truncated.");

        using var rsa = _cert.GetRSAPrivateKey()
            ?? throw new CryptographicException("The service account cannot read the keyring certificate's private key.");
        var contentKey = rsa.Decrypt(s.Slice(fixedHeader, wrappedLen).ToArray(), RSAEncryptionPadding.OaepSHA256);
        try
        {
            var cipher = s[(headerLen + NonceLen + TagLen)..];
            var plain = new byte[cipher.Length];
            using var gcm = new AesGcm(contentKey, TagLen);
            gcm.Decrypt(s.Slice(headerLen, NonceLen), cipher, s.Slice(headerLen + NonceLen, TagLen), plain, s[..headerLen]);
            return plain;
        }
        finally { CryptographicOperations.ZeroMemory(contentKey); }
    }

    /// <summary>Loads the certificate by thumbprint from <c>LocalMachine\My</c>.</summary>
    public static X509Certificate2 Find(string? thumbprint)
    {
        var thumb = new string((thumbprint ?? "").Where(Uri.IsHexDigit).ToArray());
        if (thumb.Length != 40)
            throw new InvalidOperationException("Kms:CertificateThumbprint is required (40 hex characters) when Kms:Provider is CertificateKeyring.");

        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumb, validOnly: false);
        return found.Count > 0
            ? found[0]
            : throw new InvalidOperationException($"Certificate {thumb} is not in LocalMachine\\My on this server.");
    }
}
