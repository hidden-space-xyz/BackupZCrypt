using ArchUnitNET.Domain;
using ArchUnitNET.Loader;

using Mono.Cecil;

using ReflectionAssembly = System.Reflection.Assembly;

namespace BackupZCrypt.ArchitectureTests.Support;

/// <summary>
/// Loads the five shipping assemblies once and shares the resulting architecture with every rule, since
/// loading is the expensive part of an architecture test.
/// </summary>
internal static class ProjectArchitecture
{
    /// <summary>
    /// The file name of the Desktop assembly, whose assembly name is <c>BackupZCrypt</c>.
    /// </summary>
    private const string DesktopFileName = "BackupZCrypt.dll";

    /// <summary>
    /// The back-end assemblies, loaded straight from the test output.
    /// </summary>
    private static readonly string[] BackEndAssemblies =
    [
        "BackupZCrypt.Domain",
        "BackupZCrypt.Application",
        "BackupZCrypt.Infrastructure",
        "BackupZCrypt.Composition",
    ];

    /// <summary>
    /// The architecture, built on first use by whichever test needs it first.
    /// </summary>
    private static readonly Lazy<Architecture> Loaded = new(Load);

    /// <summary>
    /// Gets the architecture of the shipping code: Domain, Application, Infrastructure, Composition, and Desktop.
    /// </summary>
    internal static Architecture Value => Loaded.Value;

    /// <summary>
    /// Builds the architecture from the back-end assemblies and a loadable copy of the Desktop assembly.
    /// </summary>
    /// <returns>The architecture of the five shipping assemblies.</returns>
    private static Architecture Load()
    {
        var backEnd = BackEndAssemblies.Select(static name => ReflectionAssembly.Load(name)).ToArray();
        var scratch = Directory.CreateTempSubdirectory("BackupZCrypt.ArchitectureTests-");
        try
        {
            WriteLoadableCopy(
                Path.Join(AppContext.BaseDirectory, DesktopFileName),
                Path.Join(scratch.FullName, DesktopFileName)
            );

            return new ArchLoader()
                .LoadAssemblies(backEnd)
                .LoadFilteredDirectory(scratch.FullName, DesktopFileName, SearchOption.TopDirectoryOnly)
                .Build();
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Copies an assembly, giving private accessibility to the members emitted with compiler-controlled
    /// accessibility.
    /// </summary>
    /// <remarks>
    /// Avalonia's XAML compiler emits static constructors with compiler-controlled accessibility, which
    /// ArchUnitNET cannot load. Loading only the <c>BackupZCrypt.Desktop</c> namespaces instead would drop every
    /// nested type, compiled XAML templates included, and with them the dependencies the Desktop rules check.
    /// </remarks>
    /// <param name="source">The assembly to copy.</param>
    /// <param name="destination">The path of the copy.</param>
    private static void WriteLoadableCopy(string source, string destination)
    {
        using var module = ModuleDefinition.ReadModule(source);
        foreach (var type in module.GetTypes())
        {
            foreach (var method in type.Methods)
            {
                if ((method.Attributes & MethodAttributes.MemberAccessMask) is MethodAttributes.CompilerControlled)
                {
                    method.IsPrivate = true;
                }
            }

            foreach (var field in type.Fields)
            {
                if ((field.Attributes & FieldAttributes.FieldAccessMask) is FieldAttributes.CompilerControlled)
                {
                    field.IsPrivate = true;
                }
            }
        }

        module.Write(destination);
    }
}
