// Explo, MIT License. See LICENSE.
using Explo.Core;
using Explo.StorageEngine;

namespace Explo.Indexer;

/// <summary>
/// Picks the fastest available backend for a path and runs the scan off the calling thread.
/// Backends registered by the platform layer (e.g. the native MFT engine on Windows) are tried first;
/// the cross-platform managed walk is always the last resort.
/// </summary>
public sealed class IndexService
{
    readonly List<IScanBackend> backends = new();

    public IndexService(IEnumerable<IScanBackend>? platformBackends = null)
    {
        if (platformBackends != null) backends.AddRange(platformBackends);
        backends.Add(new ManagedWalkScanner());
    }

    public IReadOnlyList<IScanBackend> Backends => backends;

    /// <param name="partial">What is found so far, while the scan runs (backends that can tell): see <see cref="IPartialScanBackend"/>.</param>
    /// <param name="platformBackends">False skips the platform backends and uses the managed walk only.</param>
    public Task<StorageIndex> ScanAsync(string root, IProgress<long>? progress = null, CancellationToken ct = default, bool platformBackends = true,
                                        Action<StorageIndex>? partial = null)
    {
        root = Path.GetFullPath(root);
        return Task.Run(() =>
        {
            Exception? last = null;
            foreach (var b in backends)
            {
                if (!platformBackends && b is not ManagedWalkScanner) continue;
                if (!b.CanScan(root)) continue;
                try { return b is IPartialScanBackend p ? p.Scan(root, progress, partial, ct) : b.Scan(root, progress, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    // The drive or share is gone: the next backend would show it as empty.
                    if (!Directory.Exists(root)) throw;
                    last = ex;   // fall through to the next backend
                }
            }
            throw new IOException(L.F("No backend could scan {0}", root), last);
        }, ct);
    }

    /// <summary>Backends registered with <see cref="PlatformServices"/> under <see cref="IScanBackend"/> lists.</summary>
    public static IndexService FromPlatform() => new(PlatformServices.Get<IScanBackend[]>());
}
