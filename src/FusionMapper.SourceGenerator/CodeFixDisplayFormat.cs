using Microsoft.CodeAnalysis;

namespace FusionMapper.SourceGenerator;

// Единый формат имён типов в свойствах диагностики и в CodeFix'ах. Без UseSpecialTypes:
// иначе примитивы рендерятся как keyword ("int"), и сравнение имён между генератором и
// фиксом молча расходится. Файл линкуется в обе сборки.
internal static class CodeFixDisplayFormat
{
    public static SymbolDisplayFormat Type { get; } = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);
}
