using FusionMapper.Migration;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace FusionMapper.Migration.Tests;

[NotInParallel]
public class ExtractorTests
{
    private const string Models = """
        public class Source { public int Id { get; set; } public string Name { get; set; } = ""; public string Other { get; set; } = ""; }
        public class Destination { public int Id { get; set; } public string Name { get; set; } = ""; public string Renamed { get; set; } = ""; }

        """;

    [Test]
    public async Task ForMember_Ignore_Rename_Identity_Classified()
    {
        await using var project = await SyntheticProject.CreateAsync("using AutoMapper;\n" + Models + """
            public class P : Profile
            {
                public P()
                {
                    CreateMap<Source, Destination>()
                        .ForMember(d => d.Id, o => o.Ignore())
                        .ForMember(d => d.Renamed, o => o.MapFrom(s => s.Other))
                        .ForMember(d => d.Name, o => o.MapFrom(s => s.Name));
                }
            }
            """);
        var solution = await project.LoadAsync();
        var pairs = await PairExtractor.ExtractAsync(solution, new MigrationConfig());

        await Assert.That(pairs.Count).IsEqualTo(1);
        var configs = pairs[0].Configs;
        await Assert.That(configs.First(c => c.MemberName == "Id").Kind).IsEqualTo(ConfigKind.Ignore);
        await Assert.That(configs.First(c => c.MemberName == "Renamed").Kind).IsEqualTo(ConfigKind.ExplicitPath);
        await Assert.That(configs.First(c => c.MemberName == "Renamed").Path).IsEqualTo("Other");
        await Assert.That(configs.First(c => c.MemberName == "Name").Kind).IsEqualTo(ConfigKind.Identity);
    }

    [Test]
    public async Task MapFrom_ComplexExpression_ClassifiedManual()
    {
        await using var project = await SyntheticProject.CreateAsync("using AutoMapper;\n" + Models + """
            public class P : Profile
            {
                public P()
                {
                    CreateMap<Source, Destination>()
                        .ForMember(d => d.Name, o => o.MapFrom(s => s.Name + "!"));
                }
            }
            """);
        var solution = await project.LoadAsync();
        var pairs = await PairExtractor.ExtractAsync(solution, new MigrationConfig());
        await Assert.That(pairs[0].Configs.First(c => c.MemberName == "Name").Kind).IsEqualTo(ConfigKind.Manual);
    }

    [Test]
    public async Task ForAllMembers_NullSkip_DetectedWithArbitraryParameterName()
    {
        await using var project = await SyntheticProject.CreateAsync("using AutoMapper;\n" + Models + """
            public class P : Profile
            {
                public P()
                {
                    CreateMap<Source, Destination>()
                        .ForAllMembers(o => o.Condition((src, dest, member) => member != null));
                }
            }
            """);
        var solution = await project.LoadAsync();
        var pairs = await PairExtractor.ExtractAsync(solution, new MigrationConfig());
        await Assert.That(pairs[0].NullSkipAll).IsTrue();
    }

    [Test]
    public async Task IncludeBase_MergesBaseConfiguration()
    {
        await using var project = await SyntheticProject.CreateAsync("""
            using AutoMapper;
            public class Base { public int Id { get; set; } }
            public class Derived : Base { public string Name { get; set; } = ""; }
            public class BaseDto { public int Id { get; set; } }
            public class DerivedDto : BaseDto { public string Name { get; set; } = ""; }
            public class P : Profile
            {
                public P()
                {
                    CreateMap<Base, BaseDto>().ForMember(d => d.Id, o => o.Ignore());
                    CreateMap<Derived, DerivedDto>().IncludeBase<Base, BaseDto>();
                }
            }
            """);
        var solution = await project.LoadAsync();
        var pairs = await PairExtractor.ExtractAsync(solution, new MigrationConfig());
        var derived = pairs.First(p => p.SourceType == "Derived");
        await Assert.That(derived.Configs.Any(c => c.MemberName == "Id" && c.Kind == ConfigKind.Ignore)).IsTrue();
        await Assert.That(derived.Flags.Any(f => f.StartsWith("IncludeBase"))).IsFalse();
    }

    [Test]
    public async Task ReverseMap_IsFlagged()
    {
        await using var project = await SyntheticProject.CreateAsync("using AutoMapper;\n" + Models + """
            public class P : Profile
            {
                public P() { CreateMap<Source, Destination>().ReverseMap(); }
            }
            """);
        var solution = await project.LoadAsync();
        var pairs = await PairExtractor.ExtractAsync(solution, new MigrationConfig());
        await Assert.That(pairs[0].Flags).Contains("ReverseMap");
    }
}
