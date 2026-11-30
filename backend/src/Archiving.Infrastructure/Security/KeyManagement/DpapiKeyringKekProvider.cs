using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Archiving.Infrastructure.Security.KeyManagement;

/// <summary>
/// KEK store for a self-hosted Windows install, where there is no cloud KMS to call.
///
/// <para>KEK versions live in a keyring file encrypted with DPAPI at <see cref="DataProtectionScope.LocalMachine"/>,
/// so the file is meaningless if copied to another machine — it is bound to this host's master key. That
/// is a real boundary against "someone walked off with the disk", which is the threat a single key sitting
/// in <c>appsettings.json</c> does nothing about. It is <b>not</b> an HSM: an attacker running as the
/// service account on this host can still ask DPAPI to unprotect it. Where that matters, point
/// <c>Kms:Provider</c> at <see cref="ExternalKmsKekProvider"/> and a Vault/HSM instance.</para>
///
/// <para>Machine-bound means single-node: a second application server cannot open this keyring. For two
/// servers behind a load balancer use <see cref="CertificateKeyringKekProvider"/>.</para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiKeyringKekProvider : KeyringKekProvider
{
    private static readonly byte[] Entropy = "Archiving.Kms.Keyring.v1"u8.ToArray();

    public DpapiKeyringKekProvider(IOptions<KmsOptions> options) : base(RequireWindows(options.Value.KeyringPath)) { }

    public override string Name => "DpapiKeyring";

    protected override byte[] Seal(byte[] plaintext) =>
        ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.LocalMachine);

    protected override byte[] Unseal(byte[] sealedBytes) =>
        ProtectedData.Unprotect(sealedBytes, Entropy, DataProtectionScope.LocalMachine);

    private static string RequireWindows(string path) => OperatingSystem.IsWindows()
        ? path
        : throw new PlatformNotSupportedException(
            "The DPAPI keyring provider requires Windows. Set Kms:Provider to ExternalKms on other platforms.");
}
