using Microsoft.CodeAnalysis;

namespace FusionMapper.SourceGenerator;

// Internal by design: the generator assembly is not a public API surface.
// RCS1194: the standard parameterless/serialization constructors do not apply —
// every instance must carry a diagnostic descriptor.
#pragma warning disable S3871, RCS1194
internal class MappingGenerationException : Exception
{
    public MappingGenerationException(string message)
        : this(message, FusionMapperInterceptorGenerator.IncompatibleMappingRule)
    {
    }

    public MappingGenerationException(string message, DiagnosticDescriptor descriptor)
        : base(message)
    {
        Descriptor = descriptor;
    }

    public DiagnosticDescriptor Descriptor { get; }
}
#pragma warning restore S3871, RCS1194
