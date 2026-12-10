using BackupZCrypt.Application.FileSystem;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// Drive information with a free space the test chooses, so a low-space warning can be raised
/// without filling a real disk; path roots are still computed from the real path.
/// </summary>
/// <param name="availableFreeSpace">The free space every drive reports.</param>
internal sealed class StubSystemStorage(long availableFreeSpace) : ISystemStorageService
{
    public string? GetPathRoot(string fullPath)
    {
        return Path.GetPathRoot(fullPath);
    }

    public long GetAvailableFreeSpace(string rootPath)
    {
        return availableFreeSpace;
    }

    public bool IsDriveReady(string rootPath)
    {
        return true;
    }

    public string? GetDriveFormat(string rootPath)
    {
        return "NTFS";
    }

    internal static Action<IServiceCollection> WithFreeSpace(long availableFreeSpace)
    {
        return services =>
        {
            _ = services.RemoveAll<ISystemStorageService>();
            _ = services.AddSingleton<ISystemStorageService>(new StubSystemStorage(availableFreeSpace));
        };
    }
}
