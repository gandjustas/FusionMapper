namespace FusionMapper.SourceGenerator;

// Контракт между генератором и CodeFixProvider'ами: фиксы читают структурированные данные,
// а не парсят текст сообщений. Файл линкуется в обе сборки, чтобы ключи не разъезжались.
internal static class DiagnosticProperties
{
    public const string SourceType = "sourceType";
    public const string TargetType = "targetType";
    public const string UnmappedMembers = "unmappedMembers";
    public const string UnmappedMemberSuggestions = "unmappedMemberSuggestions";
    public const string MemberName = "memberName";
    public const string ExplicitPath = "explicitPath";
    public const string FailedSegment = "failedSegment";
    public const string CandidateSegments = "candidateSegments";
    public const string ResolvedPrefix = "resolvedPrefix";
}
