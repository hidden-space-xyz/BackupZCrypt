# Contributing to BackupZCrypt

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later
- A GitHub [personal access token (classic)](https://github.com/settings/tokens) with the `read:packages` scope:
  [Passium](https://github.com/hidden-space-xyz/Passium) is restored from the GitHub Packages NuGet feed, which asks
  for credentials even for public packages

Store the token once in your user-level NuGet configuration, never in the repository's `nuget.config`
(`%APPDATA%\NuGet\NuGet.Config` on Windows, `~/.nuget/NuGet/NuGet.Config` on Linux and macOS, where
`--store-password-in-clear-text` is also required because NuGet encrypts passwords only on Windows):

```bash
dotnet nuget add source https://nuget.pkg.github.com/hidden-space-xyz/index.json --name github --username <github-user> --password <token> --configfile <user-level NuGet.Config>
```

## Build, run and test

```bash
git clone https://github.com/hidden-space-xyz/BackupZCrypt.git
cd BackupZCrypt
dotnet build BackupZCrypt.slnx
dotnet run --project src/BackupZCrypt.Desktop
dotnet test --solution BackupZCrypt.slnx
```

The last command runs the unit, integration, UI and architecture tests in a few seconds. The benchmarks are a
separate console application described in [their README](tests/BackupZCrypt.PerformanceTests/README.md).

Building never produces a distributable. The portable packages come only from the
[release workflow](.github/workflows/README.md).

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

Project references point inward only, and architecture tests enforce it. See [AGENTS.md](AGENTS.md) for the
dependency rules and coding conventions.

## Pull requests

1. Fork the repository.
2. Create a feature branch from `develop`.
3. Implement your changes, with XML documentation and tests.
4. Open a pull request against `develop`; `master` only receives release merges.

Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/). Every merge or commit
that reaches `master` publishes a release, whose version derives from every commit since the latest stable
tag: a breaking `!` bumps the major version, `feat:` bumps minor, and any other commit bumps patch.

UI and security improvements are especially welcome.

### Local gate

The complete gate runs when changes land on `master`, immediately before any release. Run its local
equivalents before opening a pull request:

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
