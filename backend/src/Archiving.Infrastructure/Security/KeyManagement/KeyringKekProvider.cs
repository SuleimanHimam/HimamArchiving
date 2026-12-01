using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Archiving.Infrastructure.Security.KeyManagement;

/// <summary>
/// KEK versions kept in a sealed keyring file. Subclasses decide how the file is sealed (DPAPI on one
/// machine, a certificate shared by several); the keyring format, the wrapping and the versioning live
/// here once.
///
/// <para>Wrapping is AES-256-GCM with a random 12-byte nonce, and the KEK version id is bound as AAD so a
/// wrapped DEK cannot be replayed against a different KEK version.</para>
///
/// <para>Several application servers may share one keyring file. Two rules keep them consistent: the
/// first-run bootstrap never overwrites a keyring another node has just created, and a KEK version
/// this node has not seen yet (rotated by the other node) triggers one reload from disk before failing.</para>
/// </summary>
public abstract class KeyringKekProvider : IKekProvider
{
    private const int KeyLen = 32;
    private const int NonceLen = 12;
    private const int TagLen = 16;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path;
    private Keyring? _cache;

    protected KeyringKekProvider(string path)
    {
        _path = path;
        var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    public abstract string Name { get; }

    /// <summary>Seals the serialised keyring for storage.</summary>
    protected abstract byte[] Seal(byte[] plaintext);

    /// <summary>Opens a stored keyring. Throws <see cref="CryptographicException"/> when it cannot.</summary>
    protected abstract byte[] Unseal(byte[] sealedBytes);

    public async Task<string> GetActiveKeyIdAsync(CancellationToken ct = default)
        => (await LoadAsync(ct).ConfigureAwait(false)).ActiveKeyId;

    public async Task<byte[]> WrapAsync(string keyId, ReadOnlyMemory<byte> dek, CancellationToken ct = default)
    {
        if (dek.Length != KeyLen) throw new ArgumentException("DEK must be 32 bytes.", nameof(dek));

        var kek = await ResolveAsync(keyId, ct).ConfigureAwait(false);
        try
        {
            // Layout: nonce || ciphertext || tag
            var output = new byte[NonceLen + dek.Length + TagLen];
            RandomNumberGenerator.Fill(output.AsSpan(0, NonceLen));

            using var gcm = new AesGcm(kek, TagLen);
            gcm.Encrypt(
                output.AsSpan(0, NonceLen),
                dek.Span,
                output.AsSpan(NonceLen, dek.Length),
                output.AsSpan(NonceLen + dek.Length, TagLen),
                Encoding.UTF8.GetBytes(keyId));       // bind the version: no cross-version replay
            return output;
        }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    public async Task<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrapped, CancellationToken ct = default)
    {
        if (wrapped.Length != NonceLen + KeyLen + TagLen)
            throw new CryptographicException("Wrapped key is malformed.");

        var kek = await ResolveAsync(keyId, ct).ConfigureAwait(false);
        try
        {
            var dek = new byte[KeyLen];
            using var gcm = new AesGcm(kek, TagLen);
            gcm.Decrypt(
                wrapped.Span[..NonceLen],
                wrapped.Span.Slice(NonceLen, KeyLen),
                wrapped.Span.Slice(NonceLen + KeyLen, TagLen),
                dek,
                Encoding.UTF8.GetBytes(keyId));
            return dek;
        }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    public async Task<string> CreateKeyVersionAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Fresh from disk: another node may have rotated since this one last read the file.
            var ring = await LoadUnlockedAsync(ct).ConfigureAwait(false);
            var next = $"kek-{ring.Keys.Count + 1}";
            ring.Keys[next] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyLen));
            ring.ActiveKeyId = next;
            ring.CreatedUtc[next] = DateTime.UtcNow;
            await SaveAsync(ring, ct).ConfigureAwait(false);
            _cache = ring;
            return next;
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<string>> ListKeyIdsAsync(CancellationToken ct = default)
        => (await LoadAsync(ct).ConfigureAwait(false)).Keys.Keys.ToList();

    public async Task RetireKeyVersionAsync(string keyId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ring = await LoadUnlockedAsync(ct).ConfigureAwait(false);
            if (ring.ActiveKeyId == keyId)
                throw new InvalidOperationException("Refusing to retire the active KEK version. Rotate first.");
            if (!ring.Keys.Remove(keyId)) return;
            ring.CreatedUtc.Remove(keyId);
            await SaveAsync(ring, ct).ConfigureAwait(false);
            _cache = ring;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Re-seals an existing keyring under this provider, keeping every KEK version and the active one.
    /// Used once when moving from a machine-bound keyring to a shared one; documents already wrapped stay
    /// readable because the KEKs themselves do not change.
    /// </summary>
    public static async Task ConvertAsync(KeyringKekProvider from, KeyringKekProvider to, CancellationToken ct = default)
    {
        if (File.Exists(to._path))
            throw new InvalidOperationException($"Refusing to overwrite an existing keyring at {to._path}.");
        if (!File.Exists(from._path))
            throw new FileNotFoundException("Source keyring not found.", from._path);
        var ring = await from.LoadUnlockedAsync(ct).ConfigureAwait(false);
        await to.SaveAsync(ring, ct).ConfigureAwait(false);
    }

    private async Task<byte[]> ResolveAsync(string keyId, CancellationToken ct)
    {
        var ring = await LoadAsync(ct).ConfigureAwait(false);
        if (!ring.Keys.ContainsKey(keyId))
        {
            // Possibly rotated on the other node: read the shared file once more before giving up.
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try { ring = _cache = await LoadUnlockedAsync(ct).ConfigureAwait(false); }
            finally { _gate.Release(); }
        }
        if (!ring.Keys.TryGetValue(keyId, out var b64))
            throw new CryptographicException($"KEK version '{keyId}' is not present in the keyring.");
        return Convert.FromBase64String(b64);
    }

    private async Task<Keyring> LoadAsync(CancellationToken ct)
    {
        if (_cache is not null) return _cache;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return _cache ??= await LoadUnlockedAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<Keyring> LoadUnlockedAsync(CancellationToken ct)
    {
        if (!File.Exists(_path))
        {
            // First run bootstraps its own KEK, so there is no default key anyone can forget to change.
            var ring = new Keyring { ActiveKeyId = "kek-1" };
            ring.Keys["kek-1"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyLen));
            ring.CreatedUtc["kek-1"] = DateTime.UtcNow;
            // Two nodes may bootstrap at the same moment: whoever lands second keeps the first's keyring.
            if (await SaveAsync(ring, ct, overwrite: false).ConfigureAwait(false)) return ring;
        }

        var sealedBytes = await RetryIoAsync(() => File.ReadAllBytesAsync(_path, ct), ct).ConfigureAwait(false);
        var json = Unseal(sealedBytes);
        try
        {
            return JsonSerializer.Deserialize<Keyring>(json)
                   ?? throw new CryptographicException("Keyring is empty or unreadable.");
        }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    /// <returns>False when <paramref name="overwrite"/> is off and a keyring already exists.</returns>
    private async Task<bool> SaveAsync(Keyring ring, CancellationToken ct, bool overwrite = true)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(ring);
        // Per-writer temp name: two nodes writing the shared folder never share a temp file.
        var tmp = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            // Write-then-replace: a crash mid-write must never leave a truncated keyring, which would
            // strand every object in the archive behind an unreadable KEK.
            await File.WriteAllBytesAsync(tmp, Seal(json), ct).ConfigureAwait(false);
            try { await RetryIoAsync(() => { File.Move(tmp, _path, overwrite); return Task.FromResult(true); }, ct).ConfigureAwait(false); }
            catch (IOException) when (!overwrite && File.Exists(_path)) { return false; }
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    /// <summary>
    /// The keyring is shared: another node may be replacing it at the instant this one reads it (or the
    /// reverse), which Windows reports as a sharing violation. That lasts milliseconds, so retry briefly.
    /// A file that already exists (CreateNew semantics) is not retried: that is a real answer.
    /// </summary>
    private static async Task<T> RetryIoAsync<T>(Func<Task<T>> op, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await op().ConfigureAwait(false); }
            catch (IOException ex) when (attempt < 10 && IsSharingViolation(ex))
            {
                await Task.Delay(25 * attempt, ct).ConfigureAwait(false);
            }
        }
    }

    // ERROR_SHARING_VIOLATION (32) and ERROR_LOCK_VIOLATION (33), as HRESULTs.
    private static bool IsSharingViolation(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    private sealed class Keyring
    {
        public string ActiveKeyId { get; set; } = "kek-1";
        public Dictionary<string, string> Keys { get; set; } = [];
        public Dictionary<string, DateTime> CreatedUtc { get; set; } = [];
    }
}
