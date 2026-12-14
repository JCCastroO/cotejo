using System.Collections.Concurrent;

namespace Cotejo.Application.Tenancy.Resolution;

/// <summary>
/// Per-instance, in-memory cache of "is this tenant active" (ADR-0014 section 11). Positive entries live
/// <see cref="ActiveTtl"/> (30 s), negative ones (inactive or unknown) <see cref="InactiveTtl"/> (5 s). Invalidation is
/// time-based only: no other instance is told, so a suspension takes effect within <see cref="ActiveTtl"/>. The key is
/// the tenant id and is never logged, tagged or exposed; <see cref="ToString"/> prints nothing about the entries.
/// </summary>
public sealed class TenantStatusCache(TimeProvider time)
{
    /// <summary>How long an active tenant is trusted without a lookup.</summary>
    public static readonly TimeSpan ActiveTtl = TimeSpan.FromSeconds(30);

    /// <summary>How long an unknown, pending or suspended tenant is remembered.</summary>
    public static readonly TimeSpan InactiveTtl = TimeSpan.FromSeconds(5);

    private const int SweepThreshold = 1024;

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    public bool TryGet(Guid tenantId, out bool active)
    {
        active = false;
        if (!_entries.TryGetValue(tenantId, out var entry))
        {
            return false;
        }

        if (time.GetUtcNow() < entry.ExpiresAt)
        {
            active = entry.Active;
            return true;
        }

        _entries.TryRemove(new KeyValuePair<Guid, Entry>(tenantId, entry));
        return false;
    }

    public void Set(Guid tenantId, bool active)
    {
        var now = time.GetUtcNow();
        if (_entries.Count >= SweepThreshold)
        {
            foreach (var pair in _entries.Where(pair => pair.Value.ExpiresAt <= now))
            {
                _entries.TryRemove(pair);
            }
        }

        _entries[tenantId] = new Entry(active, now + (active ? ActiveTtl : InactiveTtl));
    }

    public override string ToString() => nameof(TenantStatusCache);

    private readonly record struct Entry(bool Active, DateTimeOffset ExpiresAt);
}
