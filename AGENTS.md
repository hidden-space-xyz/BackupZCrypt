# Repository Guidelines

## Project Structure & Module Organization

`BackupZCrypt.slnx` contains eleven .NET 10 projects: the five that ship live under `src`, and six test projects under `tests`. Repository-wide files (the solution, `Directory.*.props`, `global.json`, `nuget.config`, and `.editorconfig`) stay at the root, alongside `scripts`, `docs`, and `.github`. What only the test projects share stays in `tests`: `Directory.Build.props` and `Directory.Build.targets` (the global `using Xunit`, the coverage extension, and `xunit.runner.json`, which runs every test under the invariant culture and fails tests that raise warnings) and `CodeCoverage.config`.

- `BackupZCrypt.TestUtilities` is the class library every test project shares: `Hosting/TestServices` builds the production composition with a fast stand-in for the key derivation functions, in-memory settings, and an offline breach checker; `FileSystem` holds `TemporaryDirectory` and `DirectorySnapshot`; `Data` holds deterministic content and test passwords; `Fakes` and `Desktop` hold fakes of the ports; `Threading` holds a synchronization context a test drains by hand; and `Repository/RepositoryLayout` is the one place that knows where the projects live, for the tests that read the source tree.
- `BackupZCrypt.UnitTests` (xUnit v3 and NSubstitute) mirrors `src` one folder per project: `Domain`, `Application`, `Infrastructure`, `Composition`, and `Desktop`, which covers only the Avalonia-free `ViewModels`, `Models`, `Presentation`, and `Resources`.
- `BackupZCrypt.IntegrationTests` (xUnit v3) runs the use cases end to end on real folders (`EndToEnd`), injects faults into the file-system port, exercises the file-system and settings adapters on the real operating system (`Infrastructure`), and checks archive-format compatibility (`Format`) against the committed archives in `TestData/OnDiskFormatArchives`; `Tools` holds their shared definitions and the explicit-only generator that rewrites them.
- `BackupZCrypt.UITests` (xUnit v3, Avalonia.Headless, and Microsoft.Extensions.TimeProvider.Testing) tests views, controls, behaviors, converters, animations, and platform adapters on the UI thread of one headless Avalonia session (`Headless/HeadlessSession`), with the services built by `Hosting/DesktopServices`, so UI tests never touch the user's settings, clipboard, or dialogs; they find controls by the `AutomationProperties.AutomationId` the views declare. Avalonia.Headless.XUnit is not used: its 12.x release is binary-incompatible with xUnit v3 4.x.
- `BackupZCrypt.ArchitectureTests` (xUnit v3 and ArchUnitNET) pins the dependency rules below.
- `BackupZCrypt.PerformanceTests` is a BenchmarkDotNet console application, not a test project; its `README.md` explains how to run it.

A contract lives in the innermost layer whose code consumes it: the cipher, key-derivation, chunk hash, and compression contracts the key schedule and manifest codec use stay in Domain, and every other port (chunking, file system, settings, password strength estimation, breach checking and generation) lives in Application.

Dependency rules, each pinned by an ArchUnitNET rule in `BackupZCrypt.ArchitectureTests`, whose tables live in `Support/ArchitectureMap.cs`:

- Project references point inward only: Domain references no project, Application references only Domain, Infrastructure references only Application, Composition references Application and Infrastructure, Desktop references Application and Composition, and a test project references no other test project except `TestUtilities`; `LayerDependencyTests` and `ProjectReferenceTests` enforce these rules.
- Inside Application, features depend only downward: `Algorithms`, `Common`, and `FileSystem` at the bottom, `Manifest`, `Passwords`, and `Settings` above them, then `Engine`, which also uses `Manifest`, and `Backup` on top; `FeatureDependencyTests` pins these edges and the Application features and Domain areas Infrastructure and Desktop use.
- `DomainPurityTests` keeps Domain free of I/O, and `LibraryConfinementTests` keeps each third-party library inside the code that wraps it.
- `DesktopLayeringTests` pins the edges between the Desktop folders and the project root, read from both the compiled code and the `.axaml` markup, keeps `ViewModels`, `Models`, `Presentation`, and `Resources` free of Avalonia, and lets only the root reference Composition.
- `ContractPlacementTests`, `StrategyConventionTests`, `NamingConventionTests`, and `VisibilityTests` pin where contracts live, how strategies and view models are named and placed, and that Infrastructure and `Engine` expose no public types.

The screenshots the README shows live in `docs/screenshots`; refresh them there when the interface changes.

## Build, Test, and Development Commands

- `dotnet restore BackupZCrypt.slnx` restores centrally versioned NuGet packages: Passium from the GitHub Packages feed mapped in `nuget.config`, which needs a token with `read:packages` (see Prerequisites in `CONTRIBUTING.md`; CI passes `GITHUB_TOKEN` through `NuGetPackageSourceCredentials_github`), and every other package from nuget.org.
- `dotnet test --solution BackupZCrypt.slnx` runs every test project.
- `dotnet run --project tests/BackupZCrypt.ArchitectureTests -- -class "*LayerDependencyTests"` runs a subset: invoked directly, a test executable uses xUnit's console runner (`-class`, `-method`, `-explicit`), while `dotnet test` goes through Microsoft Testing Platform, selected in `global.json`.
- `dotnet run -c Release --project tests/BackupZCrypt.PerformanceTests -- --filter "*" --job dry` runs every benchmark once; drop `--job dry` for real measurements.
- `dotnet format whitespace BackupZCrypt.slnx --verify-no-changes` verifies formatting before review.
- `dotnet run --file scripts/render-icon.cs` regenerates `BackupZCrypt.png` and `BackupZCrypt.ico` from `src/BackupZCrypt.Desktop/Resources/BackupZCrypt.svg`; edit the SVG, not the rasters. The sidebar logo is the `AppLogoImage` drawing in `App.axaml` and must be kept in step with the SVG by hand.

Use the .NET 10 SDK or newer. Publishing and distributable packaging are handled by the release workflow, not normal builds.

## Coding Style & Naming Conventions

Add XML documentation to new public APIs. Declare a local with `var` when the right side names its type (`new` or a cast) or is a LINQ query, and with an explicit type otherwise, `foreach` variables included. The editor suggests the explicit types, also on LINQ queries, where `var` stays; the build does not check any of it. Do not suppress analyzer findings without a narrow, documented reason.

User-facing text needs a property in `src/BackupZCrypt.Desktop/Resources/Strings.cs` (written by hand, not generated) and the same key in both `Strings.resx` and `Strings.es.resx`; `StringsTests` fails on any missing or orphaned key, message codes included, and `MessageLocalizerTests` checks that every message code's placeholders match the arguments it is raised with.

## Testing Guidelines

Name test classes `TypeNameTests` and test methods after observable behavior, and put each test in the project for its kind, mirroring the folder of the type under test. Tests must be strict, deterministic, locale-independent, and fast: assert exact outcomes, cover failure paths, archive compatibility, and security-sensitive edge cases, never wait with fixed sleeps, keep data small, use the fast key derivation of `TestServices` except in tests about key derivation or the archive format, and create temporary files only through `TemporaryDirectory`. Unit and integration tests run with `ParallelMode.All`, so a test that touches process-wide state belongs in a collection with parallelization disabled; UI tests run one at a time on the headless dispatcher. A test that documents a known production bug stays skipped with a reason starting `Production bug:` until the bug is fixed. CI requires at least 90% line, branch, and method coverage of the back end (the `Application`, `Composition`, `Domain`, and `Infrastructure` assemblies together) and of the front end (`Desktop`), merged over every test project and enforced by `scripts/check-coverage.cs` (see `tests/CodeCoverage.config` and the local gate in `CONTRIBUTING.md`). Regenerate the format fixtures only for a deliberate format change with `dotnet run --project tests/BackupZCrypt.IntegrationTests -- -explicit only -class "*OnDiskFormatFixtureGenerator"`, and review the resulting diff.

## Commit & Pull Request Guidelines

Use Conventional Commits, consistent with history: `feat:`, `fix:`, `perf:`, `refactor:`, `chore:`, `ci:`, or `bump:` for dependency updates, the prefix Dependabot uses for its weekly grouped pull request against `develop`. Mark breaking changes with `!` in the subject; the release workflow reads only commit subjects, so a `BREAKING CHANGE:` footer alone does not bump the major version. Every merge or commit that reaches `master` publishes a release: breaking commits bump major, `feat:` minor, and any other commit patch. Branch from `develop` and open pull requests against `develop`; `master` is reserved for releases. PRs should explain intent and risk, link relevant issues, list verification commands, and include screenshots for Avalonia UI changes. Run build, tests, and the whitespace check before requesting review.

## Security & Configuration

Never commit passwords, keys, plaintext backup data, or user settings. Preserve archive-format compatibility and path-confinement checks; cryptography, manifest, and restore changes require focused regression tests. Update shared package versions only in `Directory.Packages.props`.
