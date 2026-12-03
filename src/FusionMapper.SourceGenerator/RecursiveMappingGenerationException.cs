namespace FusionMapper.SourceGenerator;

internal sealed class RecursiveMappingGenerationException(string message)
    : MappingGenerationException(message, FusionMapperInterceptorGenerator.RecursiveMappingRule) { }
