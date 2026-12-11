<p>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/hidden-space-xyz/hidden-space-xyz/main/assets/dark/hero-backupzcrypt.svg" />
    <img src="https://raw.githubusercontent.com/hidden-space-xyz/hidden-space-xyz/main/assets/light/hero-backupzcrypt.svg" width="100%" alt="BackupZCrypt. Encrypted backups only your password can open." />
  </picture>
</p>

<p align="center">
  <img alt=".NET" src="https://img.shields.io/badge/.NET_10-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" />
  <img alt="Windows" src="https://img.shields.io/badge/Windows-0078D6?style=for-the-badge&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9IjAgMCAyNCAyNCI%2BPHBhdGggZmlsbD0iI2ZmZiIgZD0iTTAgMy40NDkgOS43NSAyLjF2OS40NTFIMG0xMC45NDktOS42MDJMMjQgMHYxMS40SDEwLjk0OU0wIDEyLjZoOS43NXY5LjQ1MUwwIDIwLjY5OU0xMC45NDkgMTIuNkgyNFYyNGwtMTIuOS0xLjgwMSIvPjwvc3ZnPgo%3D" />
  <img alt="Linux" src="https://img.shields.io/badge/Linux-FCC624?style=for-the-badge&logo=linux&logoColor=black" />
  <img alt="macOS" src="https://img.shields.io/badge/macOS-000000?style=for-the-badge&logo=apple&logoColor=white" />
  <img alt="License" src="https://img.shields.io/badge/GPL--3.0-red?style=for-the-badge&logo=gnu&logoColor=white" />
</p>

<p align="center">
  <img alt="Release" src="https://img.shields.io/github/v/release/hidden-space-xyz/BackupZCrypt?style=for-the-badge&label=Release&color=2EA44F&logo=github&logoColor=white" />
  <img alt="CI" src="https://img.shields.io/github/actions/workflow/status/hidden-space-xyz/BackupZCrypt/ci.yml?style=for-the-badge&label=CI&logo=githubactions&logoColor=white" />
  <a href="https://github.com/hidden-space-xyz/BackupZCrypt/actions/workflows/codeql.yml">
    <img alt="CodeQL" src="https://img.shields.io/github/actions/workflow/status/hidden-space-xyz/BackupZCrypt/codeql.yml?branch=develop&style=for-the-badge&label=CodeQL&logo=github&logoColor=white" />
  </a>
</p>

<p align="center">
  <a href="https://sonarcloud.io/summary/overall?id=hidden-space-xyz_BackupZCrypt">
    <img alt="Security" src="https://img.shields.io/badge/dynamic/xml?url=https%3A%2F%2Fsonarcloud.io%2Fapi%2Fproject_badges%2Fmeasure%3Fproject%3Dhidden-space-xyz_BackupZCrypt%26metric%3Dsecurity_rating&query=%2F%2F%2A%5Blocal-name%28%29%3D%27text%27%5D%5Blast%28%29%5D&label=Security&style=for-the-badge&logo=sonarqubecloud&logoColor=white&color=126ED3" />
  </a>
  <a href="https://sonarcloud.io/summary/overall?id=hidden-space-xyz_BackupZCrypt">
    <img alt="Reliability" src="https://img.shields.io/badge/dynamic/xml?url=https%3A%2F%2Fsonarcloud.io%2Fapi%2Fproject_badges%2Fmeasure%3Fproject%3Dhidden-space-xyz_BackupZCrypt%26metric%3Dreliability_rating&query=%2F%2F%2A%5Blocal-name%28%29%3D%27text%27%5D%5Blast%28%29%5D&label=Reliability&style=for-the-badge&logo=sonarqubecloud&logoColor=white&color=126ED3" />
  </a>
  <a href="https://sonarcloud.io/summary/overall?id=hidden-space-xyz_BackupZCrypt">
    <img alt="Maintainability" src="https://img.shields.io/badge/dynamic/xml?url=https%3A%2F%2Fsonarcloud.io%2Fapi%2Fproject_badges%2Fmeasure%3Fproject%3Dhidden-space-xyz_BackupZCrypt%26metric%3Dsqale_rating&query=%2F%2F%2A%5Blocal-name%28%29%3D%27text%27%5D%5Blast%28%29%5D&label=Maintainability&style=for-the-badge&logo=sonarqubecloud&logoColor=white&color=126ED3" />
  </a>
</p>

# 🔐 BackupZCrypt

**Encrypted, deduplicated backups that only your password can open.**

Keep your photos and documents on any disk or cloud folder with peace of mind: without the password, a backup
reveals neither the contents nor the names of your files, nor the exact size of any single one.

<div align="center">

| 🔒 Private | 🛡️ Tamper-evident | ⚡ Incremental | 🌍 Portable |
| :--------------------------: | :-------------------------: | :-------------------------------: | :-------------------------------: |
| Only your password opens it | Any alteration is detected | Only what changed is stored again | Restores on Windows, Linux, macOS |

</div>

## 🧬 How Your Data Is Protected

```mermaid
flowchart TB
    password(["🔑 Your password"]) --> kdf["<b>Argon2id</b> or <b>Scrypt</b><br/>turn it into a master key"]
    kdf --> hkdf["<b>HKDF-SHA256</b><br/>derives one key per task"]

    files(["📁 Your files"]) --> chunk["<b>FastCDC</b><br/>splits them into chunks"]
    chunk --> hash["<b>Keyed BLAKE2b</b><br/>skips chunks already stored"]
    hash --> zstd["<b>Zstandard</b><br/>compresses them"]

    hkdf -.-> hash
    hkdf --> cipher
    zstd --> cipher["<b>AEGIS-256</b> or <b>XChaCha20-Poly1305</b><br/>encrypts and seals them"]
    cipher --> backup[("🗄️ Encrypted backup")]
```

Each encryption and key derivation option is very secure and suits a different kind of computer; the Help page
explains every algorithm in plain words.

|                       | Algorithm          | What it does for you                                                                          |
| --------------------- | ------------------ | --------------------------------------------------------------------------------------------- |
| 🔐 **Encryption**     | AEGIS-256          | High performance on recent computers with AES acceleration                                    |
|                       | XChaCha20-Poly1305 | Consistent performance on any computer, including older or low-power ones                     |
| 🔑 **Key derivation** | Argon2id           | Keeps the password safe on any computer, including those shared by several users              |
|                       | Scrypt             | Demands all of its memory on every attempt, with no shortcut; suited to personal computers   |
|                       | HKDF-SHA256        | Derives an independent key for every task, so no key is ever used for two things              |
| 🗜️ **Compression**    | Zstandard          | Shrinks the data before it is encrypted, without ever altering it                             |
| 🧩 **Deduplication**  | FastCDC            | Splits files by their content, so an edit only touches the chunks around it                   |
|                       | Keyed BLAKE2b      | Recognizes chunks already stored, and means nothing to anyone without the password            |
| 🔍 **Breach check**   | Have I Been Pwned  | Rejects passwords from known breaches; only a small fragment of its hash leaves your computer |

## ✅ What You Can Count On

- **🧱 Crash-safe** — A crash or power cut leaves either the previous backup or the new one, never a broken mix
- **🔎 Verifiable** — Confirm that a backup is complete and intact without restoring it
- **🎲 Strong passwords made easy** — One click generates a 50-character password, and a meter rates yours as you type
- **📴 No tracking** — The breach check, which you can turn off, is the only network request: no telemetry, no account, no update check
- **🌐 In your language** — English and Spanish
- **💯 Free and open source** — Forever

## 📸 Screenshots

<p align="center">
  <img width="49%" alt="Create backup page with a generated password and its strength meter" src="docs/screenshots/create-backup.png" />
  <img width="49%" alt="A backup in progress, with the chunk progress meter" src="docs/screenshots/backup-progress.png" />
</p>
<p align="center">
  <img width="49%" alt="Settings page with the encryption and key derivation options" src="docs/screenshots/settings.png" />
  <img width="49%" alt="Help page with the encryption section expanded" src="docs/screenshots/help.png" />
</p>

## 🚀 Usage

- **🔐 Create** — Choose a folder, an empty destination and a password. A previous backup in the destination is replaced only once the new one is complete
- **🔄 Update** — Only new or changed data is encrypted again; you are told which deleted files will leave the backup before anything changes
- **📦 Restore** — Recover your files anywhere, with their folders, dates and attributes
- **🛡️ Verify** — Check every chunk without restoring anything; damaged chunks are set aside for the next update to rebuild
- **⚙️ Settings** — Choose the encryption, key derivation and compression of new backups, the breach check and the language. They are stored as plain JSON in your local application data folder and never hold your password

## ⬇️ Download

Grab the build for your platform from the [latest release](https://github.com/hidden-space-xyz/BackupZCrypt/releases/latest).
Every asset is a self-contained single-file executable, so no .NET runtime is required:

| Platform               | Asset                                      |
| ---------------------- | ------------------------------------------ |
| 🪟 Windows x64         | `BackupZCrypt-v<version>-win-x64.zip`      |
| 🐧 Linux x64           | `BackupZCrypt-v<version>-linux-x64.tar.gz` |
| 🍎 macOS Intel         | `BackupZCrypt-v<version>-osx-x64.tar.gz`   |
| 🍎 macOS Apple Silicon | `BackupZCrypt-v<version>-osx-arm64.tar.gz` |

On Linux and macOS, run `chmod +x BackupZCrypt` after extracting.

## ⚠️ Before You Start

> [!WARNING]
> There is no password recovery and no back door. Lose the password and the backup is unreadable, permanently.

- 🔑 Everything rests on your password: use the built-in generator, or a long passphrase kept somewhere safe
- 🧪 Verify a fresh backup, and restore it once for real. A backup you have never restored is an assumption

<details>
<summary><b>🔬 Under the hood</b></summary>

- **Keys** — The password and a random salt of the backup derive the master key, which is wiped as soon as HKDF-SHA256 has expanded it into sub-keys bound to their algorithm and purpose. The sub-keys live in guarded memory, can never be exported, and are wiped when the operation ends
- **Chunks** — Each chunk is identified by its keyed hash, compressed when the mode calls for it, and sealed under a fresh random nonce bound to that hash
- **Packs** — Sealed chunks are stored in packs of up to 16 MiB with random names, padded with random bytes (Padmé), so the backup folder never shows the name or exact size of any file
- **Manifest** — The file list is encrypted and authenticated on its own, compressed and padded; only a short header with the format and algorithms is readable, and it is bound to the ciphertext
- **Durability** — Every pack, and then the manifest, is flushed to the disk before it is put in place
- **Restore** — Paths are confined to the destination, decompression is bounded, and every chunk is checked against its hash before any of it is written
- **Portability** — Paths are recorded in one form on every platform, so a backup made on one system restores the same tree on the others

</details>

## 🛠️ Building from Source

### Prerequisites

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

### Build and run

```bash
git clone https://github.com/hidden-space-xyz/BackupZCrypt.git
cd BackupZCrypt
dotnet build BackupZCrypt.slnx
dotnet run --project src/BackupZCrypt.Desktop
```

> [!NOTE]
> Building never produces a distributable. The portable packages come only from the release workflow.

### Running the tests

```bash
dotnet test --solution BackupZCrypt.slnx
```

This runs the unit, integration, UI and architecture tests in a few seconds. The benchmarks are a separate
console application described in [their README](tests/BackupZCrypt.PerformanceTests/README.md).

## 📁 Repository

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
full layout and coding conventions.

## 💡 How to Contribute

Everyone is welcome: report bugs, suggest features, help translate the application, improve the documentation
or simply share the project.

### For developers

1. Fork the repository.
2. Create a feature branch from `develop`.
3. Implement your changes, with XML documentation and tests.
4. Open a pull request against `develop`; `master` only receives release merges.

Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/). Every merge or commit
that reaches `master` publishes a release, whose version derives from every commit since the latest stable
tag: a breaking `!` bumps the major version, `feat:` bumps minor, and any other commit bumps patch.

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

UI and security improvements are especially welcome. The release pipeline is documented in
[`.github/workflows/README.md`](.github/workflows/README.md).

## 📜 License

BackupZCrypt is released under the [GNU General Public License v3.0](LICENSE). You are free to use, study,
modify and redistribute it, and any derivative work must carry the same license.

The interface uses the IBM Plex Sans typeface, embedded under the SIL Open Font License 1.1
([`OFL.txt`](src/BackupZCrypt.Desktop/Styles/Fonts/OFL.txt)).

<p>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/hidden-space-xyz/hidden-space-xyz/main/assets/dark/tide-backupzcrypt.svg" />
    <img src="https://raw.githubusercontent.com/hidden-space-xyz/hidden-space-xyz/main/assets/light/tide-backupzcrypt.svg" width="100%" alt="" />
  </picture>
</p>
