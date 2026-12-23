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

**Encrypted backups that only your password can open.**

Keep your photos and documents on any disk or cloud folder with peace of mind. BackupZCrypt is a desktop
application that turns a folder into an encrypted backup: without the password, it reveals neither the contents
nor the names of your files, nor the exact size of any single one.

<p align="center">
  <img width="49%" alt="Create backup page with a generated password and its strength meter" src="docs/screenshots/create-backup.png" />
  <img width="49%" alt="Settings page with the encryption and key derivation options" src="docs/screenshots/settings.png" />
</p>

- **Private** — Everything is encrypted on your computer, with no account and no telemetry
- **Tamper-evident** — Any alteration of the backup, accidental or deliberate, is detected
- **Incremental** — Updates store only what changed, and repeated data is stored once
- **Crash-safe** — A crash or power cut leaves either the previous backup or the new one, never a mix
- **Portable** — A backup made on Windows, Linux or macOS restores on the others
- **Free and open source** — Forever, in English and Spanish

<details>
<summary>More screenshots</summary>

<p align="center">
  <img width="49%" alt="A backup in progress, with the chunk progress meter" src="docs/screenshots/backup-progress.png" />
  <img width="49%" alt="Help page with the encryption section expanded" src="docs/screenshots/help.png" />
</p>

</details>

## Download

Get the package for your computer from the
[latest release](https://github.com/hidden-space-xyz/BackupZCrypt/releases/latest), extract it and run it. There
is nothing else to install.

| Platform            | Package                                    |
| ------------------- | ------------------------------------------ |
| Windows x64         | `BackupZCrypt-v<version>-win-x64.zip`      |
| Linux x64           | `BackupZCrypt-v<version>-linux-x64.tar.gz` |
| macOS Intel         | `BackupZCrypt-v<version>-osx-x64.tar.gz`   |
| macOS Apple Silicon | `BackupZCrypt-v<version>-osx-arm64.tar.gz` |

## Usage

| Page    | What it does                                                                                                       |
| ------- | ------------------------------------------------------------------------------------------------------------------ |
| Create  | Encrypts a folder into an empty destination; a previous backup there is replaced only once the new one is complete |
| Update  | Encrypts only new or changed data, after telling you which deleted files will leave the backup                     |
| Restore | Recovers your files on any platform, with their folders, dates and attributes                                      |
| Verify  | Confirms that a backup is complete and intact without restoring it                                                 |

> [!WARNING]
> There is no password recovery and no back door: lose the password and the backup is unreadable, permanently.
> Keep it somewhere safe, and restore a fresh backup once for real before relying on it.

## Technology

| Area           | Built with                                                                                                    |
| -------------- | ------------------------------------------------------------------------------------------------------------- |
| Encryption     | AEGIS-256 or XChaCha20-Poly1305, whichever suits your processor                                               |
| Key derivation | Argon2id or Scrypt with 256 MiB of memory, then HKDF-SHA256                                                   |
| Deduplication  | FastCDC and keyed BLAKE2b                                                                                     |
| Compression    | Zstandard                                                                                                     |
| Passwords      | 50-character generator, strength meter and breach check with Have I Been Pwned, which never sees the password |
| Application    | .NET 10, Avalonia and libsodium                                                                               |
| Quality        | At least 90% test coverage, CodeQL and SonarQube Cloud analysis, and signed build provenance                  |

The Help page of the application explains every algorithm in plain words, and [SECURITY.md](SECURITY.md) how
they fit together.

## Get involved

- **Improve it** — Report bugs, suggest features, help translate it or, to work on the code, start with [CONTRIBUTING.md](CONTRIBUTING.md)
- **Keep it safe** — Report vulnerabilities privately, as [SECURITY.md](SECURITY.md#reporting-a-vulnerability) describes

## License

Free software, released under the [GNU General Public License v3.0](LICENSE). The interface embeds the IBM Plex
Sans typeface under the [SIL Open Font License 1.1](src/BackupZCrypt.Desktop/Styles/Fonts/OFL.txt).

<p>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/hidden-space-xyz/hidden-space-xyz/main/assets/dark/tide-backupzcrypt.svg" />
    <img src="https://raw.githubusercontent.com/hidden-space-xyz/hidden-space-xyz/main/assets/light/tide-backupzcrypt.svg" width="100%" alt="" />
  </picture>
</p>
