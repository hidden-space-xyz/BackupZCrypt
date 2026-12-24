namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// Damages archive files on disk the way a failing disk, an interrupted copy, or an attacker would.
/// </summary>
internal static class ArchiveDamage
{
    internal static async Task FlipByteAsync(string path, long offset)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        stream.Position = offset;
        var value = stream.ReadByte();
        Assert.NotEqual(-1, value);
        stream.Position = offset;
        stream.WriteByte((byte)(value ^ 0x5A));
    }

    internal static void Truncate(string path, long length)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
        Assert.True(length < stream.Length, "Truncating must shorten the file.");
        stream.SetLength(length);
    }
}
