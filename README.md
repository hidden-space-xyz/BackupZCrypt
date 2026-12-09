<p align="center">
  <img
    width="100%"
    alt="BackupZCrypt"
    src="https://capsule-render.vercel.app/api?type=waving&height=220&color=0:bdf05e,50:58c75a,100:0b9a80&text=BackupZCrypt&fontColor=064e3b&fontSize=56&fontAlign=50&fontAlignY=40&animation=fadeIn"
  />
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

**BackupZCrypt splits your files into chunks, deduplicates them, and encrypts every chunk individually under
a key that only your password can produce.**

## 📋 What BackupZCrypt Does For You

- **🛡️ Protect Sensitive Documents** — Encrypt financial records, personal photos, medical information and more
- **☁️ Secure Cloud Storage** — Safely store encrypted backups on any cloud like Dropbox, Google Drive or OneDrive
- **⚡ Efficient Updates** — Only changed chunks are re-encrypted and synced, saving time and bandwidth
- **🔒 Control Your Privacy** — Keep your data private, even when sharing devices or storage
- **✅ Peace of Mind** — Authenticated encryption means your files stay private _and_ tamper-evident

## ⭐ Features

- **🧩 Content-Defined Chunking** — Files are split into variable-size chunks using a gear-hash algorithm (FastCDC) and stored in padded packs of up to 16 MiB
- **🔄 Two Encryption Algorithms** — AEGIS-256 and XChaCha20-Poly1305, both authenticated encryption (AEAD) ciphers from libsodium
- **🔑 Two Memory-Hard Key Derivation Functions** — Argon2id, the password hashing function RFC 9106 recommends, and Scrypt, standardized in RFC 7914, both from libsodium
- **🗜️ Automatic Zstandard Compression** — By default, every file is compressed except those whose extension names a format that is already compressed, such as photos, video, music or archives; compression can also be turned off or applied to everything
- **🎲 Password Generator** — One click produces a 50-character password from a cryptographic random source with [Passium](https://github.com/hidden-space-xyz/Passium)
- **📊 Password Strength Meter** — A colour meter rates your password as you type with Passium's zxcvbn estimator, which knows the common words and names of 23 languages, and warns you before using a weak one
- **🔍 Breach Check** — Before a backup is created, its password is checked against known data breaches with Have I Been Pwned's k-anonymity range API, and a breached password is refused: only the first 5 characters of its SHA-1 hash leave your computer. If the service cannot be reached you choose whether to go on without the check, and Settings can turn it off
- **🛡️ Integrity Verification** — Check that a backup is complete and undamaged without restoring it
- **🌐 Portable Archives** — A backup written on one operating system restores identically on the other two
- **🌍 Localized Interface** — Available in English and Spanish
- **💻 Local Processing Only** — Your files and passwords never leave your computer, and nothing touches the network except the breach check, which Settings can turn off
- **👁️ Zero Data Collection** — Nothing about you is tracked, collected or transmitted
- **💯 Completely Free** — Open-source and free to use, forever

## 📸 Screenshots

<p align="center">
  <img width="49%" alt="Create Backup page with a generated password and its strength meter" src="docs/screenshots/create-backup.png" />
  <img width="49%" alt="A backup in progress, with the chunk progress meter" src="docs/screenshots/backup-progress.png" />
</p>
<p align="center">
  <img width="49%" alt="Settings page with the encryption and key derivation options" src="docs/screenshots/settings.png" />
  <img width="49%" alt="Help page with the user manual" src="docs/screenshots/help.png" />
</p>

## 🚀 Usage

- **🔐 Create Backup** — Select a source folder, an empty destination folder (or one holding a previous backup, which is replaced only once the new one is complete) and a password to produce an encrypted backup. Only the previous backup's own files are ever removed from the destination
- **🔄 Update Backup** — Re-scan the source: files whose size and modification time are unchanged are kept without being read, and only changed chunks are re-encrypted. Files deleted from the source are removed from the backup, and you are told which ones before anything changes
- **📦 Restore Backup** — Point to an existing backup, enter its password and recover your files anywhere, with their modification times, read-only and hidden attributes on Windows or permission bits on Linux and macOS, and empty folders
- **🛡️ Verify Backup** — Point to a backup and enter its password to confirm every chunk is intact and restorable, without restoring anything. Damaged chunks are set aside so the next update rebuilds them from the source
- **⚙️ Settings** — Choose the encryption, key derivation and compression of new backups, plus the interface language

> [!NOTE]
> Settings are stored as plain JSON under `%LocalAppData%\BackupZCrypt` on Windows and the equivalent local
> application data directory on Linux and macOS. They hold your preferences and the last source and destination
> folders you chose, never your password.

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

## 🔒 Security

### How your data is protected

| Layer                | What BackupZCrypt does                                                                                                                                                                                                                           |
| -------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| **Key derivation**   | Your password and a 16-byte random salt produce a 256-bit master key through Argon2id (256 MiB, 4 passes, 1 lane) or Scrypt (N = 2^18, r = 8, p = 1, which is 256 MiB, over the salt zero-padded to the 32 bytes libsodium takes); the costs are recorded in the archive so later versions can raise them |
| **Key separation**   | HKDF-SHA256 expands that master key into three sub-keys bound to their algorithm and purpose: one encrypts the chunks, one the manifest, and one keys the hash that identifies each chunk                                                       |
| **Chunk hashes**     | Each chunk is identified, and deduplicated, by a BLAKE2b-256 hash keyed with that sub-key, so without your password nobody can work out the hash of a known file and look for it in a manifest                                                  |
| **Chunk encryption** | Each chunk is compressed when the compression mode calls for it, then sealed with the chosen AEAD cipher under a fresh random nonce stored with it (256-bit for AEGIS-256, 192-bit for XChaCha20-Poly1305), bound to its keyed hash              |
| **Packs**            | Sealed chunks are written together into pack files of up to 16 MiB with random names, padded with random bytes (Padmé), so your backup folder never shows the name or the exact size of any file or chunk                                      |
| **Manifest**         | The file list is a separately encrypted, authenticated document, compressed and padded (Padmé) before it is encrypted so its size reveals only roughly how much it lists. Only its 30-byte header (signature, format version, cipher, key derivation function and costs, salt) is readable, and it is bound into the ciphertext so it cannot be swapped |
| **Durability**       | Every pack, and then the manifest, is flushed to the disk before it is put in place, so a crash or power cut leaves either the previous backup or the new one, never a broken mix                                                               |
| **Restore**          | Entry paths are validated and confined to the destination, decompression is bounded by the declared size, and every chunk's keyed hash is re-checked against the manifest before any of it is written                                           |

The master key is derived into a stack buffer and wiped as soon as the sub-keys are expanded from it. The
sub-keys are held in libsodium's guarded memory, can never be exported, and are wiped when the operation ends;
an operation derives them once for its preview and its run, and never holds them while a warning waits for
your answer. Chunk hashes are compared in constant time, and the buffers the engine works on a chunk in, in
any form, are wiped before they are reused.

Backups are portable between operating systems: the manifest records paths with `/` separators and in Unicode
composed form regardless of the platform that wrote it, so an archive created on Windows rebuilds the same
directory tree on Linux and macOS. A name that is valid where the backup was created but not where it is
restored, such as a colon in a Linux file name restored on Windows, is reported for that file while every other
file is restored.

The only request BackupZCrypt ever sends over the network is the breach check, only when a backup is created
and only while it is turned on in Settings: Passium sends the first 5 hexadecimal characters of the
password's SHA-1 hash to Have I Been Pwned over HTTPS and compares the matching hashes it receives on your
computer, so neither the password nor its full hash leaves it. A breached password is refused, and if the service
does not answer you are asked whether to create the backup without the check. Updating, restoring and verifying
never send anything. There is no telemetry, no update check and no account.

### Before you start

> [!WARNING]
> There is no password recovery and no back door. Lose the password and the backup is unreadable, permanently.

- 🔑 Everything rests on your password: use the built-in generator, or a long passphrase kept somewhere safe
- 🧪 Verify a fresh backup, and restore it once for real. A backup you have never restored is an assumption
- 🔄 Keep your operating system and BackupZCrypt updated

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
dotnet build BackupZCrypt.sln
dotnet run --project BackupZCrypt.Desktop
```

> [!NOTE]
> Building never produces a distributable. The portable packages come only from the release workflow.

### Running the tests

```bash
dotnet test BackupZCrypt.sln
```

The suite is designed to run unattended on CI: no test depends on wall-clock timing, throughput or a specific
locale, and every temporary file lives in a directory the test owns and deletes.

## 📁 Repository

```text
BackupZCrypt/
├── BackupZCrypt.Domain/          Archive format, key schedule and cipher contracts, free of I/O
├── BackupZCrypt.Application/     Use cases, the chunked backup engine and the ports they need
├── BackupZCrypt.Infrastructure/  Encryption, key derivation, compression, chunking, file system, settings
├── BackupZCrypt.Composition/     Dependency injection wiring shared by every front end
├── BackupZCrypt.Desktop/         Cross-platform Avalonia UI (MVVM with CommunityToolkit.Mvvm)
├── BackupZCrypt.Test/            xUnit suite: unit, integration, architecture and on-disk format tests
├── scripts/                      Icon rendering and the coverage gate
└── .github/workflows/            CI, CodeQL and release pipelines
```

Project references point inward only: Domain references no project, Application only Domain, Infrastructure
only Application, Composition Application and Infrastructure, and Desktop Application and Composition.
`LayerDependencyTests` enforces these rules. See [AGENTS.md](AGENTS.md) for the full layout and coding conventions.

## 💡 How to Contribute

Contributions are welcome from everyone, regardless of technical background. Community suggestions are what
guide where this project goes next.

### For non-developers

- **🐛 Report Bugs** — Found something that doesn't work? Open an issue with your operating system and BackupZCrypt version
- **💡 Suggest Features** — Ideas for new features or improvements are welcome as issues
- **🌍 Translations** — Help translate the application into your language
- **📝 Documentation** — Improve or clarify the documentation
- **📣 Spread the Word** — Share the project, blog about it or tell your friends
- **🧪 User Testing** — Try new features and give feedback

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
dotnet restore BackupZCrypt.sln
dotnet tool restore
dotnet build BackupZCrypt.sln --configuration Release --no-restore
dotnet test BackupZCrypt.Test/BackupZCrypt.Test.csproj --configuration Release --no-build --no-restore --coverage --coverage-output-format cobertura --coverage-output coverage.cobertura.xml --coverage-settings BackupZCrypt.Test/CodeCoverage.config --results-directory TestResults/coverage
dotnet reportgenerator "-reports:TestResults/coverage/*.cobertura.xml" -targetdir:TestResults/coverage/report "-reporttypes:JsonSummary;Html"
dotnet run --file scripts/check-coverage.cs -- TestResults/coverage/report/Summary.json 95
dotnet format whitespace BackupZCrypt.sln --verify-no-changes
```

UI and security improvements are especially welcome.

### For maintainers

Every merge or commit that reaches `master` runs build, tests, the 95% back-end and front-end
coverage gate and formatting before publishing the four desktop packages with signed build provenance. The
workflow calculates the tag from the latest stable tag and stamps that exact version into every binary, so no
source version needs to be edited. CodeQL scans `develop` and `master` independently and does not block releases, and Dependabot
opens one grouped `bump:` pull request against `develop` every Saturday.
[`.github/workflows/README.md`](.github/workflows/README.md) documents the pipeline in full.

## 📜 License

BackupZCrypt is released under the [GNU General Public License v3.0](LICENSE). You are free to use, study,
modify and redistribute it, and any derivative work must carry the same license.

The interface uses the IBM Plex Sans typeface, embedded under the SIL Open Font License 1.1
([`OFL.txt`](BackupZCrypt.Desktop/Styles/Fonts/OFL.txt)).

<p align="center">
  <img
    width="100%"
    alt=""
    src="https://capsule-render.vercel.app/api?type=waving&section=footer&height=140&color=0:0b9a80,50:58c75a,100:bdf05e&animation=twinkling"
  />
</p>
