# Repository Guidelines

## Project Structure & Module Organization

`BackupZCrypt.sln` contains six .NET 10 projects: the five that ship live under `src`, and the test project under `tests`. Repository-wide files (the solution, `Directory.*.props`, `Directory.Build.targets`, `global.json`, `nuget.config`, and `.editorconfig`) stay at the root, alongside `scripts`, `docs`, and `.github`.

- `BackupZCrypt.Domain` holds the archive domain and does no I/O: the algorithm identifiers and the cipher, key-derivation, chunk hash, and compression contracts in `Algorithms`, and the archive format in `Archive` (format constants and cryptographic sizes, manifest model and codec, file naming, key schedule, chunk crypto, and manifest path rules).
- `BackupZCrypt.Application` is organized by feature, each folder keeping its interfaces beside their implementations: `Backup` (the `IBackupOperations` use cases a front end calls, their requests, outcome, and validator), `Manifest`, `Passwords`, `Settings`, the strategy registry, the chunking port and the pooled buffer chunks are handed over in, and the catalog of algorithms a front end offers in `Algorithms`, the chunked backup engine in `Engine`, the file-system ports in `FileSystem`, and what features share (results, messages, path normalization, and progress) in `Common`.
- `BackupZCrypt.Infrastructure` implements the ports, grouped like the ports it serves: `Algorithms`, `FileSystem`, `Passwords` (the Passium generator, strength estimator, and breach checker), and `Settings`.
- `BackupZCrypt.Composition` holds dependency injection.
- `BackupZCrypt.Desktop` is the Avalonia/MVVM client, with UI code split among `Views`, `ViewModels`, `Models`, `Controls`, `Behaviors`, `Converters`, `Animations`, `Styles` (the theme and its embedded IBM Plex Sans font), `Assets` (icon geometries), `Platform` (Avalonia adapters for the clipboard and folder-picker ports the ViewModels own), `Presentation` (localization and display formatting), and `Resources`.
- `BackupZCrypt.Test` centralizes tests in `Unit` and `Integration`; shared fixtures belong in `Common`, including `RepositoryLayout`, the one place that knows which projects live under `src` and `tests` for the tests that read the source tree. Committed on-disk format archives live in `TestData/OnDiskFormatArchives`; `Tools` holds their shared definitions and the explicit-only generator that rewrites them.

A contract lives in the innermost layer whose code consumes it: the cipher, key-derivation, chunk hash, and compression contracts the key schedule and manifest codec use stay in Domain, and every other port (chunking, file system, settings, password strength estimation, breach checking and generation) lives in Application.

Dependency rules, each pinned by a test under `Unit/Architecture`:

- Project references point inward only: Domain references no project, Application references only Domain, Infrastructure references only Application, Composition references Application and Infrastructure, Desktop references Application and Composition, and the test project references all five; `LayerDependencyTests` enforces these rules.
- Inside Application, features depend only downward, with `Algorithms`, `Common`, and `FileSystem` at the bottom and `Engine` below the use-case features; `FeatureDependencyTests` pins these edges and the Application features and Domain areas Infrastructure and Desktop use.
- `DomainPurityTests` keeps Domain free of I/O.
- `DesktopLayeringTests` pins the edges between the Desktop folders and the project root, read from both the compiled code and the `.axaml` markup, keeps `ViewModels`, `Models`, `Presentation`, and `Resources` free of Avalonia, and lets only the root reference Composition.

The screenshots the README shows live in `docs/screenshots`; refresh them there when the interface changes.

Treat `dist`, `bin`, and `obj` as generated output.

## Build, Test, and Development Commands

- `dotnet restore BackupZCrypt.sln` restores centrally versioned NuGet packages: Passium from the GitHub Packages feed mapped in `nuget.config`, which needs a token with `read:packages` (see Prerequisites in `README.md`; CI passes `GITHUB_TOKEN` through `NuGetPackageSourceCredentials_github`), and every other package from nuget.org.
- `dotnet build BackupZCrypt.sln` compiles every project; analyzers, code style, nullable checks, and warnings-as-errors are enabled.
- `dotnet run --project src/BackupZCrypt.Desktop` launches the desktop application locally.
- `dotnet test BackupZCrypt.sln` runs the complete xUnit v3 suite.
- `dotnet run --project tests/BackupZCrypt.Test -- -class "*LayerDependencyTests"` runs a subset: invoked directly, the test executable uses xUnit's console runner (`-class`, `-method`, `-explicit`), while `dotnet test` goes through Microsoft Testing Platform, selected in `global.json`.
- `dotnet format whitespace BackupZCrypt.sln --verify-no-changes` verifies formatting before review.
- `dotnet run --file scripts/render-icon.cs` regenerates `BackupZCrypt.png` and `BackupZCrypt.ico` from `src/BackupZCrypt.Desktop/Resources/BackupZCrypt.svg`; edit the SVG, not the rasters. The sidebar logo is the `AppLogoImage` drawing in `App.axaml` and must be kept in step with the SVG by hand.

Use the .NET 10 SDK or newer. Publishing and distributable packaging are handled by the release workflow, not normal builds.

## Coding Style & Naming Conventions

Follow standard C# formatting with four-space indentation, file-scoped organization where already used, nullable annotations, and implicit usings. Use PascalCase for types, methods, properties, and public members; camelCase for parameters and locals; prefix interfaces with `I`. Keep filenames aligned with their primary type (`ManifestService.cs`) and use descriptive suffixes such as `*Service`, `*Validator`, `*Strategy`, and `*ViewModel`. Add XML documentation to new public APIs. Do not suppress analyzer findings without a narrow, documented reason.

User-facing text needs a property in `src/BackupZCrypt.Desktop/Resources/Strings.cs` (written by hand, not generated) and the same key in both `Strings.resx` and `Strings.es.resx`; `LocalizationParityTests` fails on any missing or orphaned key, message codes included.

## Testing Guidelines

Use xUnit v3 and NSubstitute. Name test classes `TypeNameTests` and test methods after observable behavior. Place isolated tests under `Unit/<Layer>`, mirroring the folder of the type under test, cross-cutting suites under `Unit/Architecture` and `Unit/Format`, and filesystem or end-to-end scenarios under `Integration`. Tests must be deterministic, locale-independent, and own and clean up temporary files. CI requires at least 95% line, branch, and method coverage of the back end (the `Application`, `Composition`, `Domain`, and `Infrastructure` assemblies together) and of the front end (`Desktop`), enforced by `scripts/check-coverage.cs` (see `tests/BackupZCrypt.Test/CodeCoverage.config` and the local gate in `README.md`); cover new behavior, failure paths, archive compatibility, and security-sensitive edge cases. Desktop views, controls, and platform adapters are tested on the UI thread of a headless Avalonia session through `Common/HeadlessUi`, with the settings store, folder picker, and clipboard replaced by `Common/DesktopShell`, so UI tests never touch the user's files. Regenerate the format fixtures only for a deliberate format change with `dotnet run --project tests/BackupZCrypt.Test -- -explicit only -class "*OnDiskFormatFixtureGenerator"`, and review the resulting diff.

## Commit & Pull Request Guidelines

Use Conventional Commits, consistent with history: `feat:`, `fix:`, `perf:`, `refactor:`, `chore:`, `ci:`, or `bump:` for dependency updates, the prefix Dependabot uses for its weekly grouped pull request against `develop`. Mark breaking changes with `!` in the subject; the release workflow reads only commit subjects, so a `BREAKING CHANGE:` footer alone does not bump the major version. Every merge or commit that reaches `master` publishes a release: breaking commits bump major, `feat:` minor, and any other commit patch. Branch from `develop` and open pull requests against `develop`; `master` is reserved for releases. PRs should explain intent and risk, link relevant issues, list verification commands, and include screenshots for Avalonia UI changes. Run build, tests, and the whitespace check before requesting review.

## Security & Configuration

Never commit passwords, keys, plaintext backup data, or user settings. Preserve archive-format compatibility and path-confinement checks; cryptography, manifest, and restore changes require focused regression tests. Update shared package versions only in `Directory.Packages.props`.
