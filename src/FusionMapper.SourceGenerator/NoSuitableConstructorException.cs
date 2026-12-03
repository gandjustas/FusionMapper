namespace FusionMapper.SourceGenerator;

internal sealed class NoSuitableConstructorException(string message)
    : MappingGenerationException(message, FusionMapperInterceptorGenerator.NoSuitableConstructorRule) { }
