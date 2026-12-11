using FusionMapper.Migration;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace FusionMapper.Migration.Tests;

[NotInParallel]
public class EndToEndTests
{
    private const string Models = """
        public class Source { public int Id { get; set; } public string Name { get; set; } = ""; }
        public class Destination { public int Id { get; set; } public string Name { get; set; } = ""; }
        """;

    private static async Task<RewriteResult> MigrateAsync(SyntheticProject project, MigrationConfig config)
    {
        var solution = await project.LoadAsync();
        var allPairs = await PairExtractor.ExtractAsync(solution, config);
        var attributes = Planner.Plan(allPairs, allPairs);
        var compilations = new Dictionary<string, Compilation>();
        foreach (var p in solution.Projects)
        {
            var c = await p.GetCompilationAsync();
            if (c is not null)
                compilations[p.Name] = c;
        }
        var conversions = ConversionGenerator.Generate(allPairs, compilations);
        return await MigrationRewriter.ApplyAsync(solution, allPairs, attributes, conversions, project.Dir, apply: true, config);
    }

    [Test]
    public async Task ConventionPair_MigrateThenBuild_Succeeds()
    {
        await using var project = await SyntheticProject.CreateAsync("using AutoMapper;\n" + Models + """
            public class P : Profile { public P() { CreateMap<Source, Destination>(); } }
            public class Service
            {
                private readonly IMapper _mapper;
                public Service(IMapper mapper) { _mapper = mapper; }
                public Destination Map(Source s) => _mapper.Map<Destination>(s);
            }
            """, withFusionMapper: true);

        var result = await MigrateAsync(project, new MigrationConfig());
        await Assert.That(result.CallsRewritten).IsEqualTo(1);
        await Assert.That(result.ProfilesRemoved).IsEqualTo(1);

        var (exit, output) = await project.BuildAsync();
        await Assert.That(exit).IsEqualTo(0);
    }

    [Test]
    public async Task ComplexMapFrom_GeneratesConversion_MigrateThenBuild_Succeeds()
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
            public class Service
            {
                private readonly IMapper _mapper;
                public Service(IMapper mapper) { _mapper = mapper; }
                public Destination Map(Source s) => _mapper.Map<Destination>(s);
            }
            """, withFusionMapper: true);

        var result = await MigrateAsync(project, new MigrationConfig());
        await Assert.That(result.CallsRewritten).IsEqualTo(1);

        var (exit, output) = await project.BuildAsync();
        await Assert.That(exit).IsEqualTo(0);
    }

    [Test]
    public async Task PrimaryConstructor_IMapper_Removed_MigrateThenBuild_Succeeds()
    {
        await using var project = await SyntheticProject.CreateAsync("using AutoMapper;\n" + Models + """
            public class P : Profile { public P() { CreateMap<Source, Destination>(); } }
            public class Service(IMapper mapper)
            {
                public Destination Map(Source s) => mapper.Map<Destination>(s);
            }
            """, withFusionMapper: true);

        var result = await MigrateAsync(project, new MigrationConfig());
        await Assert.That(result.CallsRewritten).IsEqualTo(1);

        var (exit, output) = await project.BuildAsync();
        await Assert.That(exit).IsEqualTo(0);
    }

    private const string ProjectionSource = "using AutoMapper;\nusing System.Linq.Expressions;\n" + Models + """
        public class P : Profile { public P() { CreateMap<Source, Destination>(); } }
        public class Service
        {
            private readonly IMapper _mapper;
            public Service(IMapper mapper) { _mapper = mapper; }
            public Expression<Func<Source, Destination>> Selector() => x => _mapper.Map<Destination>(x);
        }
        """;

    [Test]
    public async Task ProjectionCall_DefaultOff_LeftAsIs()
    {
        await using var project = await SyntheticProject.CreateAsync(ProjectionSource, withFusionMapper: true);
        var result = await MigrateAsync(project, new MigrationConfig());
        await Assert.That(result.CallsRewritten).IsEqualTo(0);
    }

    [Test]
    public async Task ProjectionCall_OptIn_Rewritten()
    {
        await using var project = await SyntheticProject.CreateAsync(ProjectionSource, withFusionMapper: true);
        var result = await MigrateAsync(project, new MigrationConfig { MigrateProjections = true });
        await Assert.That(result.CallsRewritten).IsEqualTo(1);
    }
}
