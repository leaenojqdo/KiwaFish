namespace KiwaFish.Android.Adapters.Storage;

public enum StorageBackendKind
{
    AppPrivatePosix,
    SharedStorageScoped,
    SafLocalTree,
    SafCloudOrVirtual,
    UnmappedResource,
}

public sealed record LibraryStorageCapabilities(
    StorageBackendKind Kind,
    bool IsSeekable,
    bool SupportsRandomRangeReads,
    bool SupportsNativePosixPath,
    bool IsReadOnly,
    bool PermissionValid,
    bool RequiresReauthorization,
    string? Warning = null);

public static class StorageCapabilityClassifier
{
    public static LibraryStorageCapabilities Classify(
        string pathOrUri,
        string? appPrivateRoot = null,
        bool isVirtualDocument = false,
        bool hasPersistentPermission = true,
        bool isLocalSafProvider = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrUri);

        if (pathOrUri.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            if (!hasPersistentPermission)
            {
                return new LibraryStorageCapabilities(
                    Kind: isLocalSafProvider ? StorageBackendKind.SafLocalTree : StorageBackendKind.SafCloudOrVirtual,
                    IsSeekable: false,
                    SupportsRandomRangeReads: false,
                    SupportsNativePosixPath: false,
                    IsReadOnly: true,
                    PermissionValid: false,
                    RequiresReauthorization: true,
                    Warning: "SAF persistent URI permission was revoked; user re-authorization required.");
            }

            if (isVirtualDocument || !isLocalSafProvider)
            {
                return new LibraryStorageCapabilities(
                    Kind: StorageBackendKind.SafCloudOrVirtual,
                    IsSeekable: false,
                    SupportsRandomRangeReads: false,
                    SupportsNativePosixPath: false,
                    IsReadOnly: true,
                    PermissionValid: true,
                    RequiresReauthorization: false,
                    Warning: "Virtual/cloud SAF document may not support random seeking or POSIX paths.");
            }

            return new LibraryStorageCapabilities(
                Kind: StorageBackendKind.SafLocalTree,
                IsSeekable: true,
                SupportsRandomRangeReads: true,
                SupportsNativePosixPath: false,
                IsReadOnly: true,
                PermissionValid: true,
                RequiresReauthorization: false);
        }

        if (pathOrUri.Contains("://", StringComparison.Ordinal))
        {
            return new LibraryStorageCapabilities(
                Kind: StorageBackendKind.UnmappedResource,
                IsSeekable: false,
                SupportsRandomRangeReads: false,
                SupportsNativePosixPath: false,
                IsReadOnly: true,
                PermissionValid: false,
                RequiresReauthorization: false,
                Warning: "URI scheme cannot be mapped to a traditional POSIX path.");
        }

        if (!string.IsNullOrWhiteSpace(appPrivateRoot) &&
            pathOrUri.StartsWith(appPrivateRoot.TrimEnd('/'), StringComparison.Ordinal))
        {
            return new LibraryStorageCapabilities(
                Kind: StorageBackendKind.AppPrivatePosix,
                IsSeekable: true,
                SupportsRandomRangeReads: true,
                SupportsNativePosixPath: true,
                IsReadOnly: false,
                PermissionValid: true,
                RequiresReauthorization: false);
        }

        if (pathOrUri.StartsWith("/storage/emulated/", StringComparison.Ordinal) ||
            pathOrUri.StartsWith("/sdcard/", StringComparison.Ordinal))
        {
            return new LibraryStorageCapabilities(
                Kind: StorageBackendKind.SharedStorageScoped,
                IsSeekable: true,
                SupportsRandomRangeReads: true,
                SupportsNativePosixPath: true,
                IsReadOnly: true,
                PermissionValid: true,
                RequiresReauthorization: false,
                Warning: "Shared storage is subject to Android scoped storage; prefer SAF trees for durable access.");
        }

        return new LibraryStorageCapabilities(
            Kind: StorageBackendKind.AppPrivatePosix,
            IsSeekable: true,
            SupportsRandomRangeReads: true,
            SupportsNativePosixPath: true,
            IsReadOnly: false,
            PermissionValid: true,
            RequiresReauthorization: false);
    }
}
