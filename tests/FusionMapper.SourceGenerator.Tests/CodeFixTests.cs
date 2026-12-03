namespace FusionMapper.SourceGenerator.Tests;

public class CodeFixTests
{
    [Test]
    public async Task FMAP005_Fix_Adds_Ignore_Attribute()
    {
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public class Tgt { public string Name { get; set; } public string Nickname { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var fixedSource = await CodeFixVerifier.ApplyFirstFixAsync(source, "FMAP005").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("[FusionMapperIgnore]");
        await Assert.That(fixedSource).Contains("public string Nickname");
        await Assert.That(fixedSource).Contains("using FusionMapper;");
    }

    [Test]
    public async Task FMAP011_Fix_Offers_Closest_Segment_And_Remove()
    {
        var titles = await CodeFixVerifier.GetFixTitlesAsync(ExplicitPathSource, "FMAP011").ConfigureAwait(false);

        await Assert.That(titles.Any(t => t.Contains("Use 'Address' instead of 'Adress'", StringComparison.Ordinal))).IsTrue();
        await Assert.That(titles.Any(t => t.Contains("Remove [FusionMapperProperty]", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task FMAP011_Fix_Corrects_Path_Keeping_Prefix_And_Tail()
    {
        var fixedSource = await CodeFixVerifier.ApplyFirstFixAsync(ExplicitPathSource, "FMAP011").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("\"Customer.Address.City\"");
        await Assert.That(fixedSource.Contains("Adress", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task FMAP001_Fix_Creates_Conversion_Stub()
    {
        var source = """
            using FusionMapper;

            public static class TestClass
            {
                public static int Map(string s) => s.Map().To<int>();
            }
            """;

        var fixedSource = await CodeFixVerifier.ApplyFirstFixAsync(source, "FMAP001").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("Int32Conversions");
        await Assert.That(fixedSource).Contains("[global::FusionMapper.FusionMapperConversion]");
        await Assert.That(fixedSource).Contains("public static global::System.Int32 Map(global::System.String source)");
        await Assert.That(fixedSource).Contains("NotImplementedException");
    }

    [Test]
    public async Task FMAP007_Fix_Creates_Conversion_Stub_To_Break_Cycle()
    {
        var source = """
            using FusionMapper;

            public class Node { public string Name { get; set; } public Node Child { get; set; } }
            public class NodeT { public string Name { get; set; } public NodeT Child { get; set; } }

            public static class TestClass
            {
                public static NodeT Map(Node n) => n.Map().To<NodeT>();
            }
            """;

        var fixedSource = await CodeFixVerifier.ApplyFirstFixAsync(source, "FMAP007").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("NodeTConversions");
        await Assert.That(fixedSource).Contains("[global::FusionMapper.FusionMapperConversion]");
    }

    [Test]
    public async Task No_Fix_When_Target_Type_Is_From_Metadata()
    {
        // int не имеет объявления в исходниках — править нечего, фикс не предлагается.
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }

            public static class TestClass
            {
                public static int Map(Src s) => s.Map().To<int>();
            }
            """;

        var hasFix = await CodeFixVerifier.HasFixAsync(source, "FMAP005").ConfigureAwait(false);

        await Assert.That(hasFix).IsFalse();
    }

    [Test]
    public async Task FMAP005_Fix_Annotates_Record_Property()
    {
        // Позиционные параметры record дают FMAP009 (конструктор не подбирается), а не FMAP005;
        // FMAP005 на record возникает для объявленных в теле свойств.
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public record Tgt(string Name) { public string Nickname { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var fixedSource = await CodeFixVerifier.ApplyFirstFixAsync(source, "FMAP005").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("[FusionMapperIgnore]");
        await Assert.That(fixedSource).Contains("public string Nickname");
    }

    [Test]
    public async Task FMAP011_Fix_Corrects_Record_Positional_Parameter_Path()
    {
        var source = """
            using FusionMapper;

            public class Src { public string FullName { get; set; } }
            public record Tgt([property: FusionMapperProperty("FullNam")] string Name);

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var fixedSource = await CodeFixVerifier.ApplyFirstFixAsync(source, "FMAP011").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("\"FullName\"");
        await Assert.That(fixedSource.Contains("FullNam\"", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task FMAP011_Type_Mismatch_Offers_Conversion_Stub()
    {
        // Путь разрешился, но string не маппится в int — это не опечатка, а отсутствующая конверсия.
        var source = """
            using FusionMapper;

            public class Src { public string Code { get; set; } }
            public class Tgt { [FusionMapperProperty("Code")] public int Number { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var titles = await CodeFixVerifier.GetFixTitlesAsync(source, "FMAP011").ConfigureAwait(false);

        await Assert.That(titles.Any(t => t.Contains("FusionMapperConversion", StringComparison.Ordinal))).IsTrue();
        await Assert.That(titles.Any(t => t.Contains("Use '", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task FMAP005_Fix_Edits_Target_Declared_In_Another_Document()
    {
        var callSite = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var targetDocument = """
            public class Tgt { public string Name { get; set; } public string Nickname { get; set; } }
            """;

        var fixedSource = await CodeFixVerifier
            .ApplyFirstFixAsync(callSite, "FMAP005", targetDocument).ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("[FusionMapperIgnore]");
        await Assert.That(fixedSource).Contains("using FusionMapper;");
    }

    [Test]
    public async Task Stub_Fix_Still_Offered_When_Existing_Method_Is_Not_A_Conversion()
    {
        // Посторонний Map(Src) без атрибута не решает маппинг — фикс не должен подавляться.
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public class Tgt { public int Code { get; set; } }

            internal static class TgtConversions
            {
                public static Tgt Map(Src s) => null!;
            }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var hasFix = await CodeFixVerifier.HasFixAsync(source, "FMAP006").ConfigureAwait(false);

        await Assert.That(hasFix).IsTrue();
    }

    private const string ExplicitPathSource = """
        using FusionMapper;

        public class Address { public string City { get; set; } }
        public class Customer { public Address Address { get; set; } }
        public class Src { public Customer Customer { get; set; } }
        public class Tgt { [FusionMapperProperty("Customer.Adress.City")] public string City { get; set; } }

        public static class TestClass
        {
            public static Tgt Map(Src s) => s.Map().To<Tgt>();
        }
        """;
}
