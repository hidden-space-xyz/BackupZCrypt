# BackupZCrypt.PerformanceTests

BenchmarkDotNet benchmarks for the operations whose speed users feel. This is a console
application, not a test project, so `dotnet test` does not run it.

## Running

Run from the repository root, always in Release; a Debug build refuses to start.

| Goal | Command |
| --- | --- |
| Everything (a few minutes per category) | `dotnet run -c Release --project tests/BackupZCrypt.PerformanceTests -- --filter "*"` |
| One category | `dotnet run -c Release --project tests/BackupZCrypt.PerformanceTests -- --anyCategories Encryption` |
| One class or method | `dotnet run -c Release --project tests/BackupZCrypt.PerformanceTests -- --filter "*ChunkPipelineBenchmarks.OpenAndVerify*"` |
| Smoke run: every benchmark once (about 15 s) | `dotnet run -c Release --project tests/BackupZCrypt.PerformanceTests -- --filter "*" --job dry` |
| Rough numbers (about 4 min) | `dotnet run -c Release --project tests/BackupZCrypt.PerformanceTests -- --filter "*" --job short` |
| List the benchmarks | `dotnet run -c Release --project tests/BackupZCrypt.PerformanceTests -- --list flat` |

Results are written to `BenchmarkDotNet.Artifacts/results` under the current folder (git-ignored);
`--artifacts <folder>` puts them elsewhere. The exit code is 1 when any benchmark fails, so a
smoke run can gate CI.

Every job runs in process, which starts in seconds and needs no generated project. Close heavy
programs first: other work on the machine shows up in the numbers, above all in `EndToEnd`.

## Categories

The `Throughput (MiB/s)` column divides the payload bytes of one operation by its mean time. The
`Hashing` and `Encryption` benchmarks run at the chunker's minimum, average, and maximum chunk sizes
(256 KiB, 1 MiB, 4 MiB).

| Category | Class | What it measures |
| --- | --- | --- |
| `Chunking` | `ChunkingBenchmarks` | FastCDC splitting 64 MiB of random bytes into chunks. |
| `Hashing` | `ChunkHashBenchmarks` | Keyed BLAKE2b-256 hash of a chunk, paid on every byte backed up and restored. |
| `Encryption` | `EncryptionBenchmarks` | Sealing and opening a chunk with AEGIS-256 and XChaCha20-Poly1305. |
| `Compression` | `CompressionBenchmarks` | Zstandard on a 1 MiB chunk of text and of incompressible bytes. |
| `Pipeline` | `ChunkPipelineBenchmarks` | The engine's `ChunkSealer` on a 1 MiB chunk: hash, compress, and seal; open, decompress, and verify. |
| `Manifest` | `ManifestCodecBenchmarks` | Encoding and decoding the encrypted manifest of 1,000 and 50,000 files. |
| `KeyDerivation` | `KeyDerivationBenchmarks` | Argon2id and Scrypt at the default cost of new archives; five samples each. |
| `EndToEnd` | `BackupOperationsBenchmarks` | Create, update with nothing changed, and restore of a 10 MiB folder of 387 files on disk, through `IBackupOperations` with the fast test key derivation. |

The benchmarks with a result to compare check it: a round trip that does not give back its input, or
an operation that does not complete for every file, fails the run instead of timing a broken path.
