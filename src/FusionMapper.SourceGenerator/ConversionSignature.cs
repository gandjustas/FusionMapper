using Microsoft.CodeAnalysis;

namespace FusionMapper.SourceGenerator;

// Общие правила валидности [FusionMapperConversion]-метода: используются и при сканировании
// конверсий в MappingBuilder, и в диагностике FMAP012, чтобы правила не разъезжались.
internal static class ConversionSignature
{
    /// <summary>
    /// null — метод валиден; иначе перечень нарушений для сообщения диагностики.
    /// </summary>
    public static string? Validate(IMethodSymbol method)
    {
        List<string>? problems = null;

        if (!method.IsStatic) Add("must be static");
        if (method.IsGenericMethod) Add("must not be generic");
        if (method.ReturnsVoid) Add("must return a value");
        if (method.Parameters.Length != 1) Add("must have exactly one parameter");
        else if (method.Parameters[0].RefKind != RefKind.None) Add("the parameter must not be ref/out/in");
        if (method.ContainingType.IsGenericType) Add("the containing type must not be generic");
        if (method.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal)) Add("must be public or internal");

        return problems is null ? null : string.Join("; ", problems);

        void Add(string problem) => (problems ??= []).Add(problem);
    }
}