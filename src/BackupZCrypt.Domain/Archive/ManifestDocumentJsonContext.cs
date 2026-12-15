using System.Text.Json.Serialization;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The serializer of the manifest document, generated when the project is built so a manifest is
/// read and written without reflection. A member the document requires that is missing or
/// <see langword="null"/> fails deserialization instead of reaching the backup engine as a default
/// value.
/// </summary>
[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(ChunkManifestDocument))]
internal sealed partial class ManifestDocumentJsonContext : JsonSerializerContext;
