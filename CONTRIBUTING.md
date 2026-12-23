# Contributing

This guide covers the repository layout, local setup, commands, tests, pull requests and the
[architecture](#architecture); read the latter before changing boundaries between projects. Coding conventions
live in [AGENTS.md](AGENTS.md), the release pipeline in
[.github/workflows/README.md](.github/workflows/README.md), and the cryptographic design in
[SECURITY.md](SECURITY.md#cryptographic-design).

## Repository layout

```text
BackupZCrypt/
├── src/
│   ├── BackupZCrypt.Domain/             Archive format, key schedule and cipher contracts, free of I/O
│   ├── BackupZCrypt.Application/        Use cases, the chunked backup engine and the ports they need
│   ├── BackupZCrypt.Infrastructure/     Encryption, key derivation, compression, chunking, file system, settings
│   ├── BackupZCrypt.Composition/        Dependency injection wiring shared by every front end
│   └── BackupZCrypt.Desktop/            Cross-platform Avalonia UI (MVVM with CommunityToolkit.Mvvm)
├── tests/
│   ├── BackupZCrypt.TestUtilities/      Helpers shared by every test project
│   ├── BackupZCrypt.UnitTests/          xUnit v3 and NSubstitute, one folder per shipping project
│   ├── BackupZCrypt.IntegrationTests/   Real folders end to end, fault injection and on-disk format compatibility
│   ├── BackupZCrypt.UITests/            Views, controls and adapters on headless Avalonia
│   ├── BackupZCrypt.ArchitectureTests/  Layering and conventions as ArchUnitNET rules
│   └── BackupZCrypt.PerformanceTests/   BenchmarkDotNet suite
├── scripts/                             Icon rendering and the coverage gate
└── .github/workflows/                   CI, CodeQL and release pipelines
```

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later
- A GitHub [personal access token (classic)](https://github.com/settings/tokens) with the `read:packages` scope:
  [Passium](https://github.com/hidden-space-xyz/Passium) is restored from the GitHub Packages NuGet feed, which asks
  for credentials even for public packages
- The local .NET tools (ReportGenerator): `dotnet tool restore` installs the version pinned in
  `.config/dotnet-tools.json`

## Local setup

Store the token once in your user-level NuGet configuration, never in the repository's `nuget.config`
(`%APPDATA%\NuGet\NuGet.Config` on Windows, `~/.nuget/NuGet/NuGet.Config` on Linux and macOS, where
`--store-password-in-clear-text` is also required because NuGet encrypts passwords only on Windows):

```bash
dotnet nuget add source https://nuget.pkg.github.com/hidden-space-xyz/index.json --name github --username <github-user> --password <token> --configfile <user-level NuGet.Config>
```

Then clone the repository and start the application:

```bash
git clone https://github.com/hidden-space-xyz/BackupZCrypt.git
cd BackupZCrypt
dotnet run --project src/BackupZCrypt.Desktop
```

Building never produces a distributable. The portable packages come only from the
[release workflow](.github/workflows/README.md#desktop-publication).

## Commands

| Command                                         | Purpose                                                                         |
| ----------------------------------------------- | ------------------------------------------------------------------------------- |
| `dotnet build BackupZCrypt.slnx`                | Build every project with the analyzers and warnings as errors                   |
| `dotnet run --project src/BackupZCrypt.Desktop` | Start the application                                                           |
| `dotnet test --solution BackupZCrypt.slnx`      | Run every test project                                                          |
| `dotnet format whitespace BackupZCrypt.slnx`    | Format the code                                                                 |
| `dotnet run --file scripts/render-icon.cs`      | Regenerate the icons from `src/BackupZCrypt.Desktop/Resources/BackupZCrypt.svg` |

## Tests

`dotnet test --solution BackupZCrypt.slnx` runs the unit, integration, UI and architecture tests in a few
seconds; the UI tests use headless Avalonia, so they need no display. Coverage must reach 90% of lines, branches
and methods, separately for the back end and the front end; the [local gate](#local-gate) measures it.

### Performance tests

The benchmarks are a separate console application described in
[their README](tests/BackupZCrypt.PerformanceTests/README.md).

## Pull requests

Branch from `develop` and open the pull request against it; `master` only receives release merges. CI runs only
on pushes to `master`, so pull requests and `develop` are checked locally (only CodeQL also scans pushes to
`develop`); see [.github/workflows/README.md](.github/workflows/README.md). UI and security improvements are
especially welcome.

Before opening a pull request:

1. Implement the change with XML documentation and tests.
2. Run the [local gate](#local-gate).
3. Update the owning document when behavior, architecture or security changes, and `docs/screenshots` when the
   interface does.
4. Use [Conventional Commits](https://www.conventionalcommits.org/) (`feat:`, `fix:`, `chore:`, and so on); the
   commit types decide the [next release version](.github/workflows/README.md#versioning).

### Local gate

These are the local equivalents of the gate that runs on `master` before every release:

```bash
dotnet restore BackupZCrypt.slnx
dotnet tool restore
dotnet build BackupZCrypt.slnx --configuration Release --no-restore
dotnet test --solution BackupZCrypt.slnx --configuration Release --no-build --no-restore --coverage --coverage-output-format cobertura --coverage-settings tests/CodeCoverage.config --results-directory TestResults/coverage
dotnet reportgenerator "-reports:TestResults/coverage/*.cobertura.xml" -targetdir:TestResults/coverage/report "-reporttypes:JsonSummary;Html"
dotnet run --file scripts/check-coverage.cs -- TestResults/coverage/report/Summary.json 90
dotnet run --project tests/BackupZCrypt.PerformanceTests --configuration Release --no-build -- --filter "*" --job dry
dotnet format whitespace BackupZCrypt.slnx --verify-no-changes
```

## Architecture

The application is layered and its dependencies point inward: the archive format sits at the center, free of
I/O, and the interface and the operating system stay at the edges.

### Project dependencies

| Project                       | Responsibility                                                                                                 | Direct project dependencies |
| ----------------------------- | -------------------------------------------------------------------------------------------------------------- | --------------------------- |
| `BackupZCrypt.Domain`         | The archive format, the key schedule and the contracts of the algorithms they use                              | None                        |
| `BackupZCrypt.Application`    | The use cases, organized by feature, the chunked backup engine and the ports they need                         | Domain                      |
| `BackupZCrypt.Infrastructure` | The implementations of the ports: algorithms, file system, passwords and settings                              | Application                 |
| `BackupZCrypt.Composition`    | The dependency injection wiring shared by every front end                                                      | Application, Infrastructure |
| `BackupZCrypt.Desktop`        | The Avalonia client, built with MVVM; its view models, models, presentation and resources are free of Avalonia | Application, Composition    |

A contract lives in the innermost layer whose code consumes it. Inside Application, features depend only
downward: `Backup` on top, then `Engine`, then `Manifest`, `Passwords` and `Settings`, with `Algorithms`,
`Common` and `FileSystem` at the bottom.

`tests/BackupZCrypt.ArchitectureTests` enforces these boundaries; [AGENTS.md](AGENTS.md) lists each rule with the
test that pins it.

### Archive format

[SECURITY.md](SECURITY.md#cryptographic-design) describes how keys, chunks, packs and the manifest fit together.
The format must stay compatible: the integration tests open the archives committed in
`tests/BackupZCrypt.IntegrationTests/TestData/OnDiskFormatArchives`.
