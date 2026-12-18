// Cohesive model types intentionally grouped in a single file.
#pragma warning disable MA0048

using System.Collections.Immutable;

namespace FusionMapper.SourceGenerator;

internal abstract record Mapping
{
    public required TypeModel SourceType { get; init; }
    public required TypeModel TargetType { get; init; }
}

internal enum AssignmentKind
{
    SameType,
    ImplicitConversion,
    ExplicitCast,
    EnumToString,
    StringToEnum
}

internal sealed record AssignMapping : Mapping
{
    public required AssignmentKind Kind { get; init; }
}

/// <summary>
/// Пользовательская конверсия: статический метод с [FusionMapperConversion],
/// вызывается как есть вместо конвенционного маппинга.
/// </summary>
internal sealed record UserConversionMapping : Mapping
{
    /// <summary>
    /// Полное имя метода с global:: для вызова в сгенерированном коде.
    /// </summary>
    public required string MethodFullName { get; init; }
}

/// <summary>
/// Маппинг словарей: ключи и значения маппятся рекурсивно по тем же конвенциям.
/// </summary>
internal sealed record DictionaryMapping : Mapping
{
    public required Mapping KeyMapping { get; init; }
    public required Mapping ValueMapping { get; init; }

    /// <summary>
    /// Конкретный тип, который инстанцируется (Dictionary&lt;K,V&gt; для интерфейсных целей).
    /// </summary>
    public required TypeModel MaterializedType { get; init; }

    /// <summary>
    /// Цель можно материализовать. Как и у коллекций, проверка отложена до эмита,
    /// чтобы на уровне члена диагностика FMAP008 не подменялась на FMAP005.
    /// </summary>
    public required bool IsMaterializable { get; init; }

    /// <summary>
    /// У цели есть Clear() и Add(K,V): маппинг в существующий экземпляр мутирует его.
    /// </summary>
    public required bool SupportsMutation { get; init; }

    /// <summary>
    /// Источник имеет Count, а материализуемый тип — конструктор с capacity:
    /// точное предвыделение без роста.
    /// </summary>
    public required bool UseCapacityConstructor { get; init; }
    public required bool IsStandardDictionary { get; init; }
}

internal enum AggregateKind
{
    Count,
    Any,
    All,
    Sum,
    Average,
    Max,
    Min,
    First,
    Last,
    FirstOrDefault,
    LastOrDefault
}

internal sealed record AggregateMapping : Mapping
{
    public required AggregateKind Kind { get; init; }
    public required TypeModel ElementType { get; init; }

    /// <summary>
    /// Предикат для Where/Any/All.
    /// </summary>
    public required AggregatePredicate? Predicate { get; init; }

    /// <summary>
    /// Проекция элемента перед агрегатом.
    /// Для First/Last сюда может быть опущен элемент целиком.
    /// Для Sum/Max/Min сюда опускается селектор.
    /// </summary>
    public required AggregateProjection? Projection { get; init; }

    /// <summary>
    /// Финальный маппинг результата агрегата в target.
    /// </summary>
    public required Mapping? ResultMapping { get; init; }

    /// <summary>
    /// Для Count: можно использовать .Count вместо Enumerable.Count().
    /// </summary>
    public required bool UseCountProperty { get; init; }

    /// <summary>
    /// Для FirstOrDefault/LastOrDefault в non-nullable reference target.
    /// </summary>
    public required bool RequiresNullForgiving { get; init; }
}

internal sealed record AggregatePredicate(SourcePath Path);

internal sealed record AggregateProjection(SourcePath? Path, Mapping Mapping);

internal sealed record ObjectMapping : Mapping
{
    /// <summary>
    /// Конструктор уже выбран builder'ом.
    /// </summary>
    public required SelectedConstructor Constructor { get; init; }

    /// <summary>
    /// Все члены, которые можно использовать для creation/existing mutation.
    /// </summary>
    public required ImmutableArray<MemberBinding> Members { get; init; }

    public required ImmutableArray<MemberBinding> CreationMembers { get; init; }

    /// <summary>
    /// Публичные записываемые члены цели, для которых не нашлось источника
    /// и которые не заполняются конструктором. Используется для диагностики FMAP005.
    /// Члены с [FusionMapperIgnore] сюда не попадают.
    /// </summary>
    public required ImmutableArray<string> UnmappedMemberNames { get; init; }
}

readonly record struct SelectedConstructor
{
    public bool IsPositionalRecord { get; init; }
    public required ImmutableArray<ConstructorArgument> Arguments { get; init; }
    public required ImmutableHashSet<string> AssignedMemberNames { get; init; }
}

readonly record struct ConstructorArgument
{
    public required TypeModel ParameterType { get; init; }
    public required bool IsMapped { get; init; }

    /// <summary>
    /// Имя параметра конструктора: сегмент пути в TryMap-диагностике.
    /// </summary>
    public required string ParameterName { get; init; }

    public SourcePath? Source { get; init; }
    public Mapping? Value { get; init; }
}

readonly record struct SourcePath
{
    public required ImmutableArray<SourcePathSegment> Segments { get; init; }
}

readonly record struct SourcePathSegment
{
    public required string MemberName { get; init; }
    public required TypeModel Type { get; init; }
}

readonly record struct MemberBinding
{
    public required string TargetMemberName { get; init; }
    public required SourcePath Source { get; init; }
    public required Mapping Value { get; init; }

    public required bool CanWrite { get; init; }

    /// <summary>
    /// Как вести себя при маппинге в существующий объект.
    /// </summary>
    public required MemberMutationKind MutationKind { get; init; }

    /// <summary>
    /// Исходный путь может дать null, а целевой член — non-nullable reference:
    /// при эмите нужно добавить "?? throw".
    /// </summary>
    public required bool RequiresNullGuard { get; init; }
}

internal enum MemberMutationKind
{
    Skip,
    Assign,
    MutateObject,
    MutateCollection,
    MutateDictionary
}

internal sealed record CollectionMapping : Mapping
{
    public required TypeModel ElementTypeName { get; init; }
    public required Mapping ElementMapping { get; init; }

    /// <summary>
    /// Конкретные стратегии создания и мутации коллекции.
    /// </summary>
    public required CollectionPlan Plan { get; init; }

    /// <summary>
    /// Форма источника для inline-цикла: массив (Length), индексатор (Count + [i]),
    /// только Count (foreach) или неизвестный размер.
    /// </summary>
    public required CollectionSourceShape SourceShape { get; init; }

    /// <summary>
    /// Материализация inline-цикла: массив (включая read-only интерфейсы) или List&lt;T&gt;.
    /// </summary>
    public required CollectionInlineDestination InlineDestination { get; init; }
}

internal enum CollectionInlineDestination
{
    Array,
    List
}

internal enum CollectionSourceShape
{
    Unknown,
    Array,
    Indexed,
    CountOnly
}

readonly record struct CollectionPlan
{
    public required bool IsArray { get; init; }
    public required bool IsGenericList { get; init; }

    public required CollectionCreationKind MethodBodyCreation { get; init; }
    public required CollectionCreationKind ExpressionTreeCreation { get; init; }

    public required CollectionMutationKind Mutation { get; init; }
}

internal enum CollectionCreationKind
{
    Unsupported,

    /// <summary>
    /// Enumerable.ToArray
    /// </summary>
    Array,

    /// <summary>
    /// Enumerable.ToList
    /// </summary>
    List,

    /// <summary>
    /// [.. items]
    /// </summary>
    CollectionExpression,

    /// <summary>
    /// new Target(items)
    /// </summary>
    EnumerableConstructor,

    /// <summary>
    /// IIFE/выражение с AddRange.
    /// </summary>
    AddRangeClosure,

    /// <summary>
    /// IIFE/выражение с Add.
    /// </summary>
    AddLoopClosure,

    /// <summary>
    /// Точноразмерный новый массив + цикл с поэлементным маппингом.
    /// Для однотипных массивов используется CollectionExpression:
    /// компилятор знает длину и сам опускает spread в точноразмерную
    /// аллокацию и memmove, так что Array.Copy не даёт выигрыша.
    /// </summary>
    ArrayMapLoop,

    /// <summary>
    /// ICollection.CopyTo в точноразмерный новый массив (однотипные элементы,
    /// источник-не-массив): bulk-копирование вместо поэлементного переноса.
    /// </summary>
    CopyToArray,

    /// <summary>
    /// Преобразование элементов из источника-не-массива в точноразмерный новый
    /// массив: MapCollection с Count-фастпасом вместо Select-итератора.
    /// </summary>
    CollectionMapLoop,

    /// <summary>
    /// Преобразование элементов в List&lt;T&gt;: MapList с предвыделением ёмкости
    /// по Count вместо Select-итератора и роста списка в collection expression.
    /// </summary>
    ListMapLoop,

    /// <summary>
    /// Sized-источник с преобразованием элементов: специализированный цикл в отдельном
    /// статическом хелпере под пару типов (прямой вызов, инлайнимый JIT) — без делегата
    /// на элемент и без вызова универсальных MapCollection/MapList. Материализация:
    /// точноразмерный T[] (массивы и read-only интерфейсы) или List&lt;T&gt; с предвыделением.
    /// </summary>
    InlineCollectionMapLoop,
}

internal enum CollectionMutationKind
{
    None,
    ClearAddRange,
    ClearAdd
}
