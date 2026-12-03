using System.Collections.Immutable;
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
        : this(message, descriptor, [])
    {
    }

    public MappingGenerationException(
        string message,
        DiagnosticDescriptor descriptor,
        params DiagnosticProperty[] properties)
        : base(message)
    {
        Descriptor = descriptor;
        Properties = [.. properties];
    }

    public DiagnosticDescriptor Descriptor { get; }

    public ImmutableArray<DiagnosticProperty> Properties { get; }
}
#pragma warning restore S3871, RCS1194
