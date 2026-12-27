using System.Globalization;
using System.Security.Cryptography;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Entities.Security;
using Jellyfin.Database.Implementations.Enums;
using KiwaFish.Android.Adapters.Persistence;
using MediaBrowser.Model.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace KiwaFish.Android.Adapters.Users;

public sealed record KiwaFishUserSummary(
    Guid Id,
    string Username,
    bool IsAdministrator,
    bool IsDisabled,
    bool AllowVideoTranscoding,
    bool AllowAudioTranscoding,
    bool AllowRemuxing,
    int ActiveDeviceCount);

public sealed record KiwaFishAuthSession(
    Guid UserId,
    string Username,
    string AccessToken,
    string DeviceId,
    string DeviceName,
    string AppName,
    string AppVersion,
    bool IsAdministrator,
    DateTime IssuedUtc);

/// <summary>
/// Authentic Jellyfin user, credential, permission, and device-session management
/// backed directly by upstream <c>JellyfinDbContext</c> entities (<c>Users</c>,
/// <c>Permissions</c>, <c>Devices</c>) and upstream-compatible PBKDF2-SHA512 hashing.
/// </summary>
public sealed class KiwaFishUserAuthService
{
    public const string DefaultAuthProviderId = "Jellyfin.Server.Implementations.Users.DefaultAuthenticationProvider";
    public const string DefaultPasswordResetProviderId = "Jellyfin.Server.Implementations.Users.DefaultPasswordResetProvider";
    private const string HashMethod = "PBKDF2-SHA512";

    private readonly KiwaFishSqliteStorage _storage;

    public KiwaFishUserAuthService(KiwaFishSqliteStorage storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    public async Task<KiwaFishUserSummary> CreateUserAsync(
        string username,
        string password,
        bool isAdministrator = false,
        bool allowVideoTranscoding = false,
        bool allowAudioTranscoding = false,
        bool allowRemuxing = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        var trimmed = username.Trim();
        var normalized = trimmed.ToUpperInvariant();

        await using var db = _storage.CreateDbContext();
        var exists = await db.Users.AnyAsync(u => u.NormalizedUsername == normalized, cancellationToken).ConfigureAwait(false);
        if (exists)
        {
            throw new InvalidOperationException($"User '{trimmed}' already exists.");
        }

        var user = new User(trimmed, DefaultAuthProviderId, DefaultPasswordResetProviderId)
        {
            Password = string.IsNullOrEmpty(password) ? null : CreateUpstreamCompatibleHash(password).ToString(),
        };

        var defaults = new (PermissionKind Kind, bool Value)[]
        {
            (PermissionKind.IsAdministrator, isAdministrator),
            (PermissionKind.IsDisabled, false),
            (PermissionKind.IsHidden, false),
            (PermissionKind.EnableMediaPlayback, true),
            (PermissionKind.EnableVideoPlaybackTranscoding, allowVideoTranscoding),
            (PermissionKind.EnableAudioPlaybackTranscoding, allowAudioTranscoding),
            (PermissionKind.EnablePlaybackRemuxing, allowRemuxing),
            (PermissionKind.EnableAllFolders, isAdministrator),
            (PermissionKind.EnableAllDevices, true),
            (PermissionKind.EnableAllChannels, true),
            (PermissionKind.EnableContentDownloading, true),
            (PermissionKind.EnableContentDeletion, isAdministrator),
            (PermissionKind.EnableRemoteAccess, true),
            (PermissionKind.EnableSubtitleManagement, isAdministrator),
            (PermissionKind.EnableCollectionManagement, isAdministrator),
        };

        foreach (var (kind, value) in defaults)
        {
            user.Permissions.Add(new Permission(kind, value) { UserId = user.Id });
        }

        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return MapUser(user, 0);
    }

    public async Task<KiwaFishAuthSession> AuthenticateAsync(
        string username,
        string password,
        string deviceId,
        string deviceName = "KiwaFish Client",
        string appName = "Jellyfin Web",
        string appVersion = "12.0.0",
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);

        var normalized = username.Trim().ToUpperInvariant();
        await using var db = _storage.CreateDbContext();
        var user = await db.Users
            .Include(u => u.Permissions)
            .FirstOrDefaultAsync(u => u.NormalizedUsername == normalized, cancellationToken)
            .ConfigureAwait(false);

        if (user is null)
        {
            throw new UnauthorizedAccessException("Invalid username or password.");
        }

        if (GetPermission(user, PermissionKind.IsDisabled))
        {
            throw new UnauthorizedAccessException("User account is disabled.");
        }

        var valid = VerifyPassword(user.Password, password ?? string.Empty);
        if (!valid)
        {
            user.InvalidLoginAttemptCount++;
            user.OnSavingChanges();
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            throw new UnauthorizedAccessException("Invalid username or password.");
        }

        user.InvalidLoginAttemptCount = 0;
        user.LastLoginDate = DateTime.UtcNow;
        user.LastActivityDate = DateTime.UtcNow;
        user.OnSavingChanges();

        var token = GenerateSecureToken();
        var device = new Device(user.Id, appName, appVersion, deviceName, deviceId)
        {
            AccessToken = token,
            IsActive = true,
            DateCreated = DateTime.UtcNow,
            DateModified = DateTime.UtcNow,
            DateLastActivity = DateTime.UtcNow,
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new KiwaFishAuthSession(
            UserId: user.Id,
            Username: user.Username,
            AccessToken: token,
            DeviceId: device.DeviceId,
            DeviceName: device.DeviceName,
            AppName: device.AppName,
            AppVersion: device.AppVersion,
            IsAdministrator: GetPermission(user, PermissionKind.IsAdministrator),
            IssuedUtc: device.DateCreated);
    }

    public async Task<KiwaFishAuthSession?> ValidateTokenAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }

        await using var db = _storage.CreateDbContext();
        var device = await db.Devices
            .Include(d => d.User)
            .ThenInclude(u => u.Permissions)
            .FirstOrDefaultAsync(d => d.AccessToken == accessToken && d.IsActive, cancellationToken)
            .ConfigureAwait(false);

        if (device?.User is null || GetPermission(device.User, PermissionKind.IsDisabled))
        {
            return null;
        }

        device.DateLastActivity = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new KiwaFishAuthSession(
            device.User.Id,
            device.User.Username,
            device.AccessToken,
            device.DeviceId,
            device.DeviceName,
            device.AppName,
            device.AppVersion,
            GetPermission(device.User, PermissionKind.IsAdministrator),
            device.DateCreated);
    }

    public async Task<bool> RevokeTokenAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        await using var db = _storage.CreateDbContext();
        var device = await db.Devices
            .FirstOrDefaultAsync(d => d.AccessToken == accessToken, cancellationToken)
            .ConfigureAwait(false);
        if (device is null)
        {
            return false;
        }

        device.IsActive = false;
        device.DateModified = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task ChangePasswordAsync(Guid userId, string newPassword, CancellationToken cancellationToken = default)
    {
        await using var db = _storage.CreateDbContext();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"User not found: {userId}");

        user.Password = string.IsNullOrEmpty(newPassword) ? null : CreateUpstreamCompatibleHash(newPassword).ToString();
        user.MustUpdatePassword = false;
        user.OnSavingChanges();
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdatePermissionAsync(Guid userId, PermissionKind kind, bool value, CancellationToken cancellationToken = default)
    {
        await using var db = _storage.CreateDbContext();
        var user = await db.Users
            .Include(u => u.Permissions)
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"User not found: {userId}");

        var perm = user.Permissions.FirstOrDefault(p => p.Kind == kind);
        if (perm is null)
        {
            user.Permissions.Add(new Permission(kind, value) { UserId = user.Id });
        }
        else
        {
            perm.Value = value;
            perm.OnSavingChanges();
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KiwaFishUserSummary>> ListUsersAsync(CancellationToken cancellationToken = default)
    {
        await using var db = _storage.CreateDbContext();
        var users = await db.Users
            .Include(u => u.Permissions)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var activeDevices = await db.Devices
            .Where(d => d.IsActive)
            .GroupBy(d => d.UserId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken)
            .ConfigureAwait(false);

        return users
            .Select(u => MapUser(u, activeDevices.GetValueOrDefault(u.Id, 0)))
            .ToList();
    }

    /// <summary>
    /// Byte-for-byte compatible with upstream <c>Emby.Server.Implementations.Cryptography.CryptographyProvider</c>.
    /// </summary>
    public static PasswordHash CreateUpstreamCompatibleHash(ReadOnlySpan<char> password)
    {
        var salt = new byte[Constants.DefaultSaltLength];
        RandomNumberGenerator.Fill(salt);
        var derived = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            Constants.DefaultIterations,
            HashAlgorithmName.SHA512,
            Constants.DefaultOutputLength);

        return new PasswordHash(
            HashMethod,
            derived,
            salt,
            new Dictionary<string, string>
            {
                ["iterations"] = Constants.DefaultIterations.ToString(CultureInfo.InvariantCulture),
            });
    }

    public static bool VerifyPassword(string? storedHash, ReadOnlySpan<char> password)
    {
        if (string.IsNullOrEmpty(storedHash))
        {
            return password.Length == 0;
        }

        var parsed = PasswordHash.Parse(storedHash);
        if (!parsed.Parameters.TryGetValue("iterations", out var iterRaw) ||
            !int.TryParse(iterRaw, CultureInfo.InvariantCulture, out var iterations) ||
            iterations <= 0)
        {
            return false;
        }

        byte[] candidate;
        if (string.Equals(parsed.Id, HashMethod, StringComparison.Ordinal))
        {
            candidate = Rfc2898DeriveBytes.Pbkdf2(password, parsed.Salt, iterations, HashAlgorithmName.SHA512, Constants.DefaultOutputLength);
        }
        else if (string.Equals(parsed.Id, "PBKDF2", StringComparison.Ordinal))
        {
            candidate = Rfc2898DeriveBytes.Pbkdf2(password, parsed.Salt, iterations, HashAlgorithmName.SHA1, 32);
        }
        else
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(parsed.Hash, candidate);
    }

    private static string GenerateSecureToken()
    {
        Span<byte> bytes = stackalloc byte[24];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexStringLower(bytes);
    }

    private static bool GetPermission(User user, PermissionKind kind) =>
        user.Permissions.FirstOrDefault(p => p.Kind == kind)?.Value ?? false;

    private static KiwaFishUserSummary MapUser(User user, int activeDeviceCount) => new(
        Id: user.Id,
        Username: user.Username,
        IsAdministrator: GetPermission(user, PermissionKind.IsAdministrator),
        IsDisabled: GetPermission(user, PermissionKind.IsDisabled),
        AllowVideoTranscoding: GetPermission(user, PermissionKind.EnableVideoPlaybackTranscoding),
        AllowAudioTranscoding: GetPermission(user, PermissionKind.EnableAudioPlaybackTranscoding),
        AllowRemuxing: GetPermission(user, PermissionKind.EnablePlaybackRemuxing),
        ActiveDeviceCount: activeDeviceCount);
}
