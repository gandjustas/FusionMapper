namespace FusionMapper.SourceGenerator;

// Internal by design: the generator assembly is not a public API surface.
#pragma warning disable S3871
internal class MappingGenerationException(string message) : Exception(message) { }
#pragma warning restore S3871
