namespace FusionMapper.Tests;

// The Ensure* APIs force compilation of the runtime-fallback delegates without a mapping
// call site, so these tests exercise the runtime builder in both interceptor and fallback modes.
public class StartupValidationTests
{
    [Test]
    public async Task EnsureMapCompiled_Compiles_Runtime_Fallback()
    {
        FusionMapper<ValidationSource, ValidationTarget>.EnsureMapCompiled();

        var result = FusionMapper<ValidationSource, ValidationTarget>.Map(new ValidationSource { Name = "x", Value = 1 });

        await Assert.That(result.Name).IsEqualTo("x");
        await Assert.That(result.Value).IsEqualTo(1);
    }

    [Test]
    public void EnsureMapCompiled_Throws_For_Unmappable_Pair()
    {
        Assert.Throws<MappingException>(() => FusionMapper<string, int>.EnsureMapCompiled());
    }

    [Test]
    public void EnsureAssignerCompiled_Defers_Unwritable_Target_Failure_To_Invocation()
    {
        // The runtime builder embeds a throw expression for unwritable targets instead of
        // failing at build time: compilation succeeds, the failure surfaces on invocation.
        FusionMapper<ValidationSource, ValidationReadOnlyTarget>.EnsureAssignerCompiled();

        Assert.Throws<MappingException>(() =>
            FusionMapper<ValidationSource, ValidationReadOnlyTarget>.Map(
                new ValidationSource { Name = "x" }, new ValidationReadOnlyTarget()));
    }

    [Test]
    public async Task EnsureTryMapCompiled_Compiles_Path_Aware_Fallback()
    {
        FusionMapper<ValidationSource, ValidationTarget>.EnsureTryMapCompiled();

        var result = FusionMapper<ValidationSource, ValidationTarget>.TryMap(new ValidationSource { Name = "x", Value = 1 });

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value!.Name).IsEqualTo("x");
    }

    [Test]
    public async Task EnsureProjectorCompiled_Builds_Projection_Expression()
    {
        FusionMapper<ValidationSource, ValidationTarget>.EnsureProjectorCompiled();

        var query = new[] { new ValidationSource { Name = "x", Value = 1 } }.AsQueryable();
        var result = FusionMapper<ValidationSource, ValidationTarget>.Project(query).ToList();

        await Assert.That(result.Count).IsEqualTo(1);
        await Assert.That(result[0].Name).IsEqualTo("x");
    }

    private sealed class ValidationSource
    {
        public string Name { get; set; } = "";
        public int Value { get; set; }
    }

    private sealed class ValidationTarget
    {
        public string Name { get; set; } = "";
        public int Value { get; set; }
    }

    private sealed class ValidationReadOnlyTarget
    {
        public string Name { get; } = "";
    }
}