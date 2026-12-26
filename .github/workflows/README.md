# GitHub Actions workflow

BackupZCrypt ships through a single gated flow that ends in cross-platform desktop packaging:

```text
push to master
  -> Release build, tests, >= 90% back-end and front-end coverage and formatting
  -> Conventional Commits version resolution
  -> four self-contained portable packages with build provenance
  -> tag and GitHub Release
```

The entry point is [`ci.yml`](ci.yml). It is the only workflow that publishes and calls
[`release.yml`](release.yml) as a reusable workflow, so a release cannot run when validation fails.
The chain deliberately does not cancel an in-progress run, so a release cannot be interrupted halfway
through by a newer push. [`codeql.yml`](codeql.yml) runs on its own and does not gate publishing.

## Quality gate

The `quality` job uses .NET 11 and the Release configuration. It restores the solution and local
tools, builds with the repository analyzers and warnings-as-errors settings, runs every test project of
the solution with Microsoft Testing Platform, creates a Cobertura report from all of them and verifies
whitespace formatting. Those are the unit, integration, UI and architecture tests; the BenchmarkDotNet
suite, which is not a test project, runs each benchmark once in a dry job so that a broken benchmark fails
the gate. NuGet packages are cached by the hash of `Directory.Packages.props`, the project files and the
local tool manifest.

Coverage is required to stay at or above 90% for lines, branches and methods, separately for the
back end (the `Application`, `Composition`, `Domain` and `Infrastructure` assemblies together) and the
front end (the `BackupZCrypt.Desktop` project, whose assembly is named `BackupZCrypt`). The Desktop
views, compiled XAML, behaviors and platform adapters are exercised on the headless Avalonia
platform, which needs no display on the Linux runner. The back end is gated as a whole because
`Infrastructure` holds file-system code that branches on the operating system, so one runner can only
take one side of those branches. The exact filter lives in
[`tests/CodeCoverage.config`](../../tests/CodeCoverage.config).

## CodeQL

Pushes to `develop` or `master` that change anything under `src` or `tests`, the solution, the shared
build files, `global.json` or the workflow itself start CodeQL, which is independent of CI and does not
gate publishing. A newer push to the same branch cancels the scan in progress. Findings never fail the run;
review them in the repository's code scanning alerts or in the `codeql-sarif-csharp` workflow
artifact, retained for 7 days. Only a broken build, analysis or upload fails it.

C# analysis uses the extended security and quality query suites over a full .NET 11 build under
CodeQL tracing, so the analyzed program is the same solution that ships. Results located in `obj/` or
`bin/` (generated code) are dropped before upload.

## Versioning

[`release-version.mjs`](../scripts/release-version.mjs) finds the highest stable `vMAJOR.MINOR.PATCH`
tag and inspects every commit after it. The highest applicable Conventional Commit change wins:

| Commit | Version change |
| --- | --- |
| `type!:` | major |
| `feat:` | minor |
| any other commit | patch |

Scopes such as `feat(ui):` are supported. Every push that brings at least one commit after that tag
publishes a release, even when none of its commits follows Conventional Commits. Only when there is
nothing new since the tag, as in a rerun of the released commit, does the release workflow stop after
its short version job and succeed without creating a tag. The previous tag must be an
ancestor of the commit being built, which prevents an old workflow rerun from moving `latest`
backwards.

## Desktop publication

For a new version, [`release.yml`](release.yml) publishes self-contained, compressed single-file
builds and stamps the calculated version into each executable. The build matrix produces:

| Runtime | Asset |
| --- | --- |
| Windows x64 | `BackupZCrypt-v<version>-win-x64.zip` |
| Linux x64 | `BackupZCrypt-v<version>-linux-x64.tar.gz` |
| macOS Intel | `BackupZCrypt-v<version>-osx-x64.tar.gz` |
| macOS Apple Silicon | `BackupZCrypt-v<version>-osx-arm64.tar.gz` |

The Linux build is started on a virtual display before it is packaged, so a package that cannot open is
never published.

Each build job signs a SLSA build provenance attestation for its package, which anyone can check with
`gh attestation verify <asset> --repo hidden-space-xyz/BackupZCrypt`.

The final job re-runs version resolution to protect against concurrent publication, verifies that all
four packages exist, and creates the tag and GitHub Release with generated notes. Only this final job
receives `contents: write`; build jobs additionally get `id-token: write` and `attestations: write`
to sign provenance, and validation is read-only. The build jobs restore their packages from the feeds and
never from a cache another run wrote.

## Dependency updates

Dependabot ([`dependabot.yml`](../dependabot.yml)) checks NuGet packages and GitHub Actions and opens
one grouped pull request against `develop` every Saturday at 00:00 (Europe/Madrid). Its commits use
the `bump` prefix, which publishes a patch release once it reaches `master`. Actions are pinned to the
commit hash of a release, with its version in a trailing comment that Dependabot reads and updates.

## Cutting a release

1. Merge normal work into `develop` using Conventional Commits.
2. Merge `develop` into `master`.
3. The workflow validates the exact `master` commit and publishes a new version for every merge or
   commit that reaches `master`.

There is no version file to raise. `Directory.Build.props` uses `0.0.0-local` for developer builds;
the release job supplies the calculated stable version to `dotnet publish`.
