namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// The exceptions the operating system raises for the failures the tests inject, carrying the
/// Windows result codes the engine classifies, so the reason a test expects does not depend on the
/// system the tests run on.
/// </summary>
internal static class Faults
{
    internal const string DiskFullMessage = "There is not enough space on the disk.";

    internal const string SharingViolationMessage = "The file is being used by another process.";

    internal const string AccessDeniedMessage = "Access to the path is denied.";

    internal const string DeviceErrorMessage = "The request could not be performed because of an I/O device error.";

    internal static IOException DiskFull()
    {
        return new IOException(DiskFullMessage, unchecked((int)0x80070070));
    }

    internal static IOException SharingViolation()
    {
        return new IOException(SharingViolationMessage, unchecked((int)0x80070020));
    }

    internal static UnauthorizedAccessException AccessDenied()
    {
        return new UnauthorizedAccessException(AccessDeniedMessage);
    }

    internal static IOException DeviceError()
    {
        return new IOException(DeviceErrorMessage, unchecked((int)0x8007045D));
    }
}
