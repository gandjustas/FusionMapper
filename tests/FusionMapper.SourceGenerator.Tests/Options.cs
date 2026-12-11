using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace FusionMapper.SourceGenerator.Tests;

sealed class OptionsProvider(
    bool suppressUnmappedWarnings = false,
    bool emitMappingReport = false,
    string mappingReportFormat = "comment",
    bool treatUnmappedAsError = false,
    bool validateAtStartup = false,
    string targetFramework = "net10.0") : AnalyzerConfigOptionsProvider
{
    public override AnalyzerConfigOptions GlobalOptions { get; } =
        new Options(suppressUnmappedWarnings, emitMappingReport, mappingReportFormat, treatUnmappedAsError, validateAtStartup, targetFramework);

    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree)
    {
        return GlobalOptions;
    }

    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile)
    {
        return GlobalOptions;
    }

    private sealed class Options(
        bool suppressUnmappedWarnings,
        bool emitMappingReport,
        string mappingReportFormat,
        bool treatUnmappedAsError,
        bool validateAtStartup,
        string targetFramework) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
        {
            switch (key)
            {
                case "build_property.EnableFusionMapperInterceptor":
                    value = "true";
                    return true;
                case "build_property.TargetFramework":
                    value = targetFramework;
                    return true;
                case "build_property.FusionMapperSuppressUnmappedWarnings":
                    value = suppressUnmappedWarnings ? "true" : "false";
                    return true;
                case "build_property.FusionMapperEmitMappingReport":
                    value = emitMappingReport ? "true" : "false";
                    return true;
                case "build_property.FusionMapperMappingReportFormat":
                    value = mappingReportFormat;
                    return true;
                case "build_property.FusionMapperTreatUnmappedAsError":
                    value = treatUnmappedAsError ? "true" : "false";
                    return true;
                case "build_property.FusionMapperValidateAtStartup":
                    value = validateAtStartup ? "true" : "false";
                    return true;
                default:
                    value = null;
                    return false;
            }
        }
    }
}