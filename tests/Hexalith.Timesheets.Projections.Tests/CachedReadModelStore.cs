using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.ReadModels.ApprovedTimeLedger;

namespace Hexalith.Timesheets.Projections.Tests;

/// <summary>Caches returned ledger snapshots by key so tests catch in-place dictionary mutation.</summary>
internal sealed class CachedReadModelStore(InMemoryReadModelStore inner) : IReadModelStore, IReadModelBatchStore
{
    private readonly Dictionary<(string Store, string Key), ReadModelEntry<ApprovedTimeLedgerSnapshot>> _snapshots = [];

    /// <inheritdoc />
    public async Task<ReadModelEntry<TValue>> GetAsync<TValue>(
        string storeName,
        string key,
        CancellationToken cancellationToken = default)
        where TValue : class
    {
        if (typeof(TValue) == typeof(ApprovedTimeLedgerSnapshot))
        {
            if (_snapshots.TryGetValue((storeName, key), out ReadModelEntry<ApprovedTimeLedgerSnapshot>? cached))
            {
                return new ReadModelEntry<TValue>((TValue?)(object?)cached.Value, cached.ETag);
            }

            ReadModelEntry<ApprovedTimeLedgerSnapshot> loaded = await inner
                .GetAsync<ApprovedTimeLedgerSnapshot>(storeName, key, cancellationToken).ConfigureAwait(false);
            if (loaded.Value is not null)
            {
                _snapshots[(storeName, key)] = loaded;
            }

            return new ReadModelEntry<TValue>((TValue?)(object?)loaded.Value, loaded.ETag);
        }

        return await inner.GetAsync<TValue>(storeName, key, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<ReadModelEntry<TValue>> GetCompactedAsync<TValue>(
        string storeName,
        string key,
        CancellationToken cancellationToken = default)
        where TValue : class
        => inner.GetCompactedAsync<TValue>(storeName, key, cancellationToken);

    /// <inheritdoc />
    public Task SaveAsync<TValue>(
        string storeName,
        string key,
        TValue value,
        CancellationToken cancellationToken = default)
        where TValue : class
    {
        _snapshots.Remove((storeName, key));
        return inner.SaveAsync(storeName, key, value, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> TrySaveAsync<TValue>(
        string storeName,
        string key,
        TValue value,
        string etag,
        CancellationToken cancellationToken = default)
        where TValue : class
    {
        bool saved = await inner.TrySaveAsync(storeName, key, value, etag, cancellationToken).ConfigureAwait(false);
        if (saved)
        {
            _snapshots.Remove((storeName, key));
        }

        return saved;
    }

    /// <inheritdoc />
    public void ValidateBatch(ReadModelBatch batch) => inner.ValidateBatch(batch);

    /// <inheritdoc />
    public Task<ReadModelBatchResult> ExecuteAsync(
        ReadModelBatch batch,
        CancellationToken cancellationToken = default)
    {
        _snapshots.Clear();
        return inner.ExecuteAsync(batch, cancellationToken);
    }
}
