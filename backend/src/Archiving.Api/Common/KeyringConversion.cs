using System.Runtime.Versioning;
using Archiving.Infrastructure.Security.KeyManagement;
using Microsoft.Extensions.Options;

namespace Archiving.Api.Common;

/// <summary>
/// One-off command: re-seal a machine-bound DPAPI keyring under the shared certificate, keeping every
/// KEK version, so documents already archived on this server stay readable from both servers.
///
/// <code>Archiving.Api.exe kms-convert-keyring --from C:\ArchivingData\keys\keyring.dat --to \\files\archiving\keys\keyring.dat --thumbprint &lt;40 hex&gt;</code>
///
/// Run it on the server that created the DPAPI keyring (only that machine can open it), with the
/// service stopped. It never overwrites an existing target and never changes the source.
/// </summary>
[SupportedOSPlatform("windows")]
public static class KeyringConversion
{
    public const string Command = "kms-convert-keyring";

    public static async Task<int> RunAsync(string[] args)
    {
        string? Arg(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        var from = Arg("--from");
        var to = Arg("--to");
        var thumb = Arg("--thumbprint");
        if (from is null || to is null || thumb is null)
        {
            Console.Error.WriteLine($"Usage: Archiving.Api.exe {Command} --from <dpapi keyring> --to <new keyring> --thumbprint <certificate thumbprint>");
            return 2;
        }

        try
        {
            var source = new DpapiKeyringKekProvider(Options.Create(new KmsOptions { KeyringPath = from }));
            var target = new CertificateKeyringKekProvider(to, CertificateKeyringKekProvider.Find(thumb));
            await KeyringKekProvider.ConvertAsync(source, target);

            // Prove the result opens and carries the same versions before anyone points the service at it.
            var before = await source.ListKeyIdsAsync();
            var after = await target.ListKeyIdsAsync();
            if (!before.Order().SequenceEqual(after.Order()) ||
                await source.GetActiveKeyIdAsync() != await target.GetActiveKeyIdAsync())
                throw new InvalidOperationException("The converted keyring does not match the source.");

            Console.WriteLine($"Converted {after.Count} KEK version(s) to {to}. Set Kms:Provider = CertificateKeyring, " +
                              $"Kms:KeyringPath = {to} and Kms:CertificateThumbprint on every node, then start the service.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Conversion failed: {ex.Message}");
            return 1;
        }
    }
}
