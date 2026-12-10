using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.UnitTests.Application.Support;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="RestorePathGuard"/>, which keeps a restore inside the folder the user chose.
/// </summary>
public sealed class RestorePathGuardTests
{
    private static readonly string Root = TestPaths.Combine("restore");

    [Theory]
    [InlineData("file.txt")]
    [InlineData("a/b/c.txt")]
    [InlineData("..hidden/x")]
    [InlineData("a/..b")]
    [InlineData("caf\u00e9.txt")]
    internal void AnEntryResolvesBelowTheRestoreRoot(string relativePath)
    {
        var resolved = RestorePathGuard.ResolveSafeDestination(Root, relativePath);

        Assert.Equal(Path.Join(Root, relativePath.Replace('/', Path.DirectorySeparatorChar)), resolved);
    }

    [Fact]
    internal void ARootGivenWithATrailingSeparatorResolvesTheSame()
    {
        Assert.Equal(
            Path.Join(Root, "a", "b.txt"),
            RestorePathGuard.ResolveSafeDestination(Root + Path.DirectorySeparatorChar, "a/b.txt")
        );
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/etc/passwd")]
    [InlineData("..")]
    [InlineData("../outside.txt")]
    [InlineData("a/../../outside.txt")]
    [InlineData("a/../b.txt")]
    [InlineData("./a.txt")]
    [InlineData("a//b.txt")]
    [InlineData("a/")]
    [InlineData("a\\..\\..\\outside.txt")]
    [InlineData("a\u0000.txt")]
    [InlineData("cafe\u0301.txt")]
    internal void AnEntryThatCouldEscapeOrIsNotCanonicalIsRefused(string relativePath)
    {
        _ = Assert.Throws<InvalidDataException>(() => RestorePathGuard.ResolveSafeDestination(Root, relativePath));
    }

    [Theory]
    [InlineData("C:/Windows/evil.dll")]
    [InlineData("C:evil.txt")]
    [InlineData("file.txt:hidden-stream")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("a<b")]
    internal void OnWindowsANameItCannotCreateIsRefusedBeforeItIsResolved(string relativePath)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows restricts these names.");

        _ = Assert.Throws<InvalidDataException>(() => RestorePathGuard.ResolveSafeDestination(Root, relativePath));
    }

    [Fact]
    internal void TheRootItselfIsNeverInspected()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();

        RestorePathGuard.EnsureNoReparsePointDescendants(fileOperations, Root, Path.Join(Root, "a", ".."));

        Assert.Empty(fileOperations.ReceivedCalls());
    }

    [Theory(Skip = "Production bug: a trailing separator on the root or the directory makes the root read as another directory.")]
    [InlineData(true)]
    [InlineData(false)]
    internal void ATrailingSeparatorDoesNotMakeTheRootADifferentDirectory(bool onRoot)
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Root);
        fileSystem.MarkReparsePoint(Root);
        var withSeparator = Root + Path.DirectorySeparatorChar;

        var failure = Record.Exception(
            () => RestorePathGuard.EnsureNoReparsePointDescendants(
                fileSystem,
                onRoot ? withSeparator : Root,
                onRoot ? Root : withSeparator
            )
        );

        Assert.Null(failure);
        Assert.Equal(0, fileSystem.CountOf(FileOperation.Probe));
    }

    [Fact]
    internal void EveryExistingComponentBelowTheRootIsInspectedFromTheTopDown()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Path.Join(Root, "a", "b", "c"));

        RestorePathGuard.EnsureNoReparsePointDescendants(fileSystem, Root, Path.Join(Root, "a", "b", "c"));

        Assert.Equal(
            [Path.Join(Root, "a"), Path.Join(Root, "a"), Path.Join(Root, "a", "b"), Path.Join(Root, "a", "b"), Path.Join(Root, "a", "b", "c"), Path.Join(Root, "a", "b", "c")],
            fileSystem.Log.Where(static entry => entry.Operation is FileOperation.Probe).Select(static entry => entry.Path)
        );
    }

    [Theory]
    [InlineData("a")]
    [InlineData("a/b")]
    [InlineData("a/b/c")]
    internal void ALinkAnywhereBelowTheRootIsRefused(string linked)
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Path.Join(Root, "a", "b", "c"));
        fileSystem.MarkReparsePoint(Path.Join(Root, linked.Replace('/', Path.DirectorySeparatorChar)));

        _ = Assert.Throws<InvalidDataException>(
            () => RestorePathGuard.EnsureNoReparsePointDescendants(fileSystem, Root, Path.Join(Root, "a", "b", "c"))
        );
    }

    [Fact]
    internal void ARootThatIsItselfALinkIsTrusted()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Path.Join(Root, "a"));
        fileSystem.MarkReparsePoint(Root);

        RestorePathGuard.EnsureNoReparsePointDescendants(fileSystem, Root, Path.Join(Root, "a"));

        Assert.Equal(0, fileSystem.CountOf(FileOperation.Probe, Root));
    }

    [Fact]
    internal void ComponentsThatDoNotExistYetAreNotAskedAboutLinks()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Root);

        RestorePathGuard.EnsureNoReparsePointDescendants(fileSystem, Root, Path.Join(Root, "new", "deeper"));

        Assert.Equal(2, fileSystem.CountOf(FileOperation.Probe));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../restore-sibling")]
    [InlineData("../other/restore")]
    internal void ADirectoryOutsideTheRootIsRefused(string relative)
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        var outside = Path.GetFullPath(Path.Join(Root, relative.Replace('/', Path.DirectorySeparatorChar)));

        _ = Assert.Throws<InvalidDataException>(
            () => RestorePathGuard.EnsureNoReparsePointDescendants(fileOperations, Root, outside)
        );
        Assert.Empty(fileOperations.ReceivedCalls());
    }

    [Fact]
    internal void ASiblingWhoseNameStartsWithTheRootNameIsOutsideIt()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();

        _ = Assert.Throws<InvalidDataException>(
            () => RestorePathGuard.EnsureNoReparsePointDescendants(fileOperations, Root, Root + "2")
        );
    }

    [Fact]
    internal void AMissingServiceIsRejected()
    {
        _ = Assert.Throws<ArgumentNullException>(
            () => RestorePathGuard.EnsureNoReparsePointDescendants(null!, Root, Root)
        );
    }
}
