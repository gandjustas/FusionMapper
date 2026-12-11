// Cohesive helper types intentionally grouped in a single file.
#pragma warning disable MA0048

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace FusionMapper.SourceGenerator;

readonly record struct GeneratorOptions(bool IsEnabled, int DotnetVersion);

enum CallKind
{
    SourceTo,
    SourceToExisting,
    TrySourceTo,
    ProjectionTo
}

/// <summary>
/// Структурированные данные для CodeFixProvider'ов: имена типов/членов вместо парсинга сообщений.
/// Record struct — value equality, чтобы не сломать incremental-кеширование генератора.
/// </summary>
readonly record struct DiagnosticProperty(string Key, string Value);

readonly record struct GeneratorDiagnostic(
    DiagnosticDescriptor Descriptor,
    EquatableLocation? Location,
    EquatableArray<string> MessageArgs,
    EquatableArray<DiagnosticProperty> Properties)
{
    public GeneratorDiagnostic(DiagnosticDescriptor Descriptor, Location? location, params string[] MessageArgs)
        : this(Descriptor, location is { } loc ? EquatableLocation.FromLocation(loc) : null, MessageArgs.ToImmutableArray(), ImmutableArray<DiagnosticProperty>.Empty)
    {
    }

    public GeneratorDiagnostic WithProperties(params DiagnosticProperty[] properties) =>
        this with { Properties = properties.ToImmutableArray() };
}

readonly record struct RawCandidate(
    CallKind Kind,
    bool IsInsideExpressionTree,
    TypeModel? Source,
    TypeModel? Target,
    InterceptableLocation? Interceptable,
    EquatableArray<string>? MappingCode,
    EquatableArray<GeneratorDiagnostic> Diagnostics,
    EquatableArray<MappedMember> Members,
    FailedPair? Failed
    );

/// <summary>
/// Пара, которую генератор не смог сгенерировать: в runtime-fallback режиме её соберёт
/// runtime builder при первом вызове. Основа для opt-in eager-валидации на старте.
/// </summary>
readonly record struct FailedPair(CallKind Kind, TypeModel Source, TypeModel Target);

/// <summary>
/// Строка per-member таблицы mapping report: целевой член, исходный путь и способ
/// маппинга (конверсия, коллекция, агрегат), если он не тривиален.
/// </summary>
readonly record struct MappedMember(string Target, string Source, string? Via);

readonly record struct Mapped(
    CallKind Kind,
    TypeModel Source,
    TypeModel Target,
    EquatableArray<string> Code,
    EquatableArray<MappedMember> Members);

enum MappingReportFormat
{
    Comment,
    Json,
    Markdown
}

/// <summary>
/// Value-equatable замена Roslyn Location для incremental-модели: равенство Location привязано
/// к экземпляру SyntaxTree, поэтому любая правка файла делала бы шаг ConversionMethods Modified
/// и пиннила старые деревья в кэше. Восстанавливается через <see cref="ToLocation"/> при репорте.
/// </summary>
readonly record struct EquatableLocation(string FilePath, TextSpan Span, LinePositionSpan LineSpan)
{
    public static EquatableLocation FromLocation(Location location)
    {
        var lineSpan = location.GetLineSpan();
        return new EquatableLocation(lineSpan.Path, location.SourceSpan, lineSpan.Span);
    }

    // Реконструкция привязана к дереву компиляции: Location.Create(path, …) дал бы IsInSource=false,
    // что ломает code fix'ы (MappingCallSite) и навигацию в IDE. tree.GetLocation сохраняет IsInSource.
    public Location ToLocation(Compilation compilation)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            // Span.End <= Length: деревья без пути (ParseText в тестах) имеют одинаковый FilePath "",
            // и span из одного дерева не обязан помещаться в другое — GetLocation иначе бросает.
            if (string.Equals(tree.FilePath, FilePath, StringComparison.Ordinal) && Span.End <= tree.Length)
            {
                return tree.GetLocation(Span);
            }
        }

        return Location.Create(FilePath, Span, LineSpan);
    }
}

/// <summary>
/// Метод с [FusionMapperConversion] для диагностик FMAP012/FMAP013.
/// InvalidReason != null — сигнатура невалидна, метод игнорируется сканером конверсий.
/// </summary>
readonly record struct ConversionMethod(
    string MethodFullName,
    string SourceType,
    string TargetType,
    string? InvalidReason,
    EquatableLocation? Location);

readonly record struct Initialized(
    CallKind Kind,
    TypeModel Source,
    TypeModel Target,
    bool IsInsideExpressionTree);

readonly record struct Interceptable(
    CallKind Kind,
    TypeModel Source,
    TypeModel Target,
    InterceptableLocation Location);


readonly record struct AccessorFieldNames(
    string SourceValueField,
    string ProjectionValueField,
    string TrySourceValueField,
    bool SourceValueFieldResolved,
    bool ProjectionValueFieldResolved,
    bool TrySourceValueFieldResolved)
{
    public static AccessorFieldNames Fallback { get; } = new(
        "<value>P",
        "<value>P",
        "<value>P",
        false,
        false,
        false);
}
