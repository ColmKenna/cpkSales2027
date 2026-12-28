using Microsoft.EntityFrameworkCore;

namespace Sales.Api.Features.Targets;

internal interface ITarget
{
    decimal? ValueTarget { get; set; }
    decimal? UnitsTarget { get; set; }
    DateTimeOffset UpdatedAtUtc { get; set; }
    string UpdatedById { get; set; }
}

/// <summary>Applies just the submitted keys. Blank clears a target, while zero is a value.</summary>
internal static class TargetWriter
{
    internal static (int Saved, int Cleared) Apply<TKey, TTarget>(
        DbSet<TTarget> table,
        IReadOnlyDictionary<TKey, TTarget> existing,
        IEnumerable<(TKey Key, decimal? Value, decimal? Units)> changes,
        Func<TKey, TTarget> create,
        DateTimeOffset now,
        string managerId)
        where TKey : notnull
        where TTarget : class, ITarget
    {
        int saved = 0, cleared = 0;
        foreach (var (key, value, units) in changes)
        {
            existing.TryGetValue(key, out TTarget? target);
            if (value is null && units is null)
            {
                if (target is not null)
                {
                    table.Remove(target);
                    cleared++;
                }
                continue;
            }

            if (target is null)
            {
                target = create(key);
                table.Add(target);
            }
            target.ValueTarget = value;
            target.UnitsTarget = units;
            target.UpdatedAtUtc = now;
            target.UpdatedById = managerId;
            saved++;
        }
        return (saved, cleared);
    }
}
