# Security Policy

## Reporting a vulnerability

Report security issues privately through **Security → Advisories → Report a vulnerability** in the GitHub
repository. Do not open a public issue. Include the affected version or commit, impact, reproduction steps
and any suggested mitigation, but never a real password or backup. Fixes are published in a new release, so only
the [latest one](https://github.com/hidden-space-xyz/BackupZCrypt/releases/latest) is supported.

## Security model

The application assumes that the computer it runs on is trusted and that the place where the backup is kept is
not: a disk that can be lost or a cloud folder that others can read.

### What a backup protects

Without the password, whoever holds the backup folder cannot read the contents, names, folders, dates or exact
sizes of your files, and cannot alter the backup without the change being detected. They can still see:

- that it is a BackupZCrypt backup, its format version, its algorithms, the cost of the key derivation and its
  random salt;
- the number, approximate size and dates of the encrypted files that make it up, and so roughly how much data
  it holds.

It does not protect against:

- **A weak password** — The key derivation makes every guess slow, but cannot save a password that is easy to
  guess. Use the built-in generator or a long passphrase
- **A lost password** — There is no recovery and no back door
- **A compromised computer** — Malware on the computer where you type the password can read it, along with your
  files
- **Loss, deletion or replacement** — Whoever can write to the backup folder can delete it or put back an older
  copy of the whole backup, which is still authentic. Keep more than one copy

### Cryptographic design

Every cryptographic primitive below comes from [libsodium](https://doc.libsodium.org/) through
[NSec](https://nsec.rocks/); the project implements none itself.

| Purpose         | Algorithm                                                                                           |
| --------------- | --------------------------------------------------------------------------------------------------- |
| Master key      | Argon2id (256 MiB, 4 passes, 1 lane) or Scrypt (N = 2^18, r = 8, p = 1), with a random 128-bit salt |
| Sub-keys        | HKDF-SHA256, one 256-bit key each for the chunks, the manifest and the chunk hashes                 |
| Encryption      | AEGIS-256 (256-bit nonce and tag) or XChaCha20-Poly1305 (192-bit nonce, 128-bit tag)                |
| Chunk identity  | BLAKE2b-256 keyed with its own sub-key, meaningless without the password                            |
| Size protection | Padmé padding                                                                                       |

- **Keys** — The master key is wiped as soon as HKDF-SHA256 has expanded it into sub-keys bound to their
  algorithm and purpose. The sub-keys live in guarded memory, can never be exported, and are wiped when the
  operation ends
- **Chunks** — Files are split by their content with FastCDC. Each chunk is identified by its keyed hash,
  compressed with Zstandard when the mode calls for it, and sealed under a fresh random nonce bound to that hash
- **Packs** — Sealed chunks are stored in packs of up to 16 MiB with random names, padded with random bytes, so
  the backup folder never shows the name or exact size of any file
- **Manifest** — The file list is encrypted and authenticated on its own, compressed and padded; only a short
  header with the format, the algorithms, the cost and the salt is readable, and it is bound to the ciphertext
- **Durability** — Every pack, and then the manifest, is flushed to the disk before it is put in place. A restore
  does so only for the files it replaces: a power cut during or just after it can leave new files empty
- **Restore** — Paths are confined to the destination, and each folder is checked for links before the first
  file is written into it. Decompression and the cost of the key derivation are bounded, and every chunk is
  checked against its hash before any of it is written

### Passwords and local data

- The breach check runs before a backup is created and is the only network request the application makes. It
  sends [Have I Been Pwned](https://haveibeenpwned.com/Passwords) the first 5 characters of the password's
  SHA-1 hash over HTTPS and compares the answer on your computer. Settings turns it off
- A password copied from the application is kept out of the Windows clipboard history, marked as secret for the
  clipboard managers of Linux and macOS, and cleared from the clipboard after 30 seconds, or when the application
  exits. A clipboard manager or clipboard sync that ignores the mark may still keep a copy
- Settings and the last folders used are stored as plain JSON in your local application data folder. Passwords
  and keys are never stored

### Release integrity

Every package carries a signed SLSA build provenance attestation, which proves that this repository's release
workflow built it. Check it with the [GitHub CLI](https://cli.github.com/):

```bash
gh attestation verify <package> --repo hidden-space-xyz/BackupZCrypt
```
