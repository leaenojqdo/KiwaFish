using System.Collections;

namespace Microsoft.AspNetCore.Http;

/// <summary>
/// Minimal zero-dependency Android equivalent of <c>Microsoft.Extensions.Primitives.StringValues</c>
/// used by <see cref="IHeaderDictionary"/> and <see cref="IQueryCollection"/> contracts in
/// upstream Jellyfin <c>AuthorizationContext</c> without pulling desktop ASP.NET Core packages.
/// </summary>
public readonly struct KiwaFishStringValues : IReadOnlyList<string?>, IEquatable<KiwaFishStringValues>
{
    private readonly string?[]? _values;

    public KiwaFishStringValues(string? value)
    {
        _values = value is null ? null : [value];
    }

    public KiwaFishStringValues(string?[]? values)
    {
        _values = values;
    }

    public static KiwaFishStringValues Empty => default;

    public int Count => _values?.Length ?? 0;

    public string? this[int index] => _values is not null && index >= 0 && index < _values.Length ? _values[index] : null;

    public static implicit operator string?(KiwaFishStringValues values) =>
        values._values is null || values._values.Length == 0
            ? null
            : values._values.Length == 1
                ? values._values[0]
                : string.Join(",", values._values);

    public static implicit operator KiwaFishStringValues(string? value) => new(value);

    public static implicit operator KiwaFishStringValues(string?[]? values) => new(values);

    public static bool IsNullOrEmpty(KiwaFishStringValues values) =>
        values._values is null || values._values.Length == 0 || (values._values.Length == 1 && string.IsNullOrEmpty(values._values[0]));

    public IEnumerator<string?> GetEnumerator()
    {
        if (_values is null)
        {
            yield break;
        }

        foreach (var item in _values)
        {
            yield return item;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(KiwaFishStringValues other) =>
        string.Equals((string?)this, (string?)other, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is KiwaFishStringValues other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode((string?)this ?? string.Empty);

    public override string ToString() => (string?)this ?? string.Empty;
}

/// <summary>
/// Minimal Android-compatible subset of ASP.NET Core <see cref="IHeaderDictionary"/>
/// required by upstream <c>Jellyfin.Server.Implementations.Security.AuthorizationContext</c>.
/// </summary>
public interface IHeaderDictionary : IDictionary<string, KiwaFishStringValues>
{
    long? ContentLength { get; set; }
}

/// <summary>
/// Minimal Android-compatible subset of ASP.NET Core <see cref="IQueryCollection"/>
/// required by upstream <c>Jellyfin.Server.Implementations.Security.AuthorizationContext</c>.
/// </summary>
public interface IQueryCollection : IEnumerable<KeyValuePair<string, KiwaFishStringValues>>
{
    int Count { get; }

    ICollection<string> Keys { get; }

    bool ContainsKey(string key);

    bool TryGetValue(string key, out KiwaFishStringValues value);

    KiwaFishStringValues this[string key] { get; }
}

