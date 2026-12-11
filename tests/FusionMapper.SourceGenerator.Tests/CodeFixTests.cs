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

    [Test]
    public async Task FMAP005_Fix_Maps_Typo_Member_Via_Explicit_Path()
    {
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public class Tgt { public string Name { get; set; } public string Nmae { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var fixedSource = await CodeFixVerifier
            .ApplyFixByTitleAsync(source, "FMAP005", "suggested paths").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("[FusionMapperProperty(\"Name\")]");
        await Assert.That(fixedSource).Contains("public string Nmae");
    }

    [Test]
    public async Task FMAP005_Suggestion_Fix_Resolves_Warning()
    {
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public class Tgt { public string Name { get; set; } public string Nmae { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var fixedSource = await CodeFixVerifier
            .ApplyFixByTitleAsync(source, "FMAP005", "suggested paths").ConfigureAwait(false);

        var hasFix = await CodeFixVerifier.HasFixAsync(fixedSource, "FMAP005").ConfigureAwait(false);
        await Assert.That(hasFix).IsFalse();
    }

    [Test]
    public async Task FMAP005_Suggestion_Fix_Not_Offered_When_Types_Incompatible()
    {
        // Имя близко, но int не маппится в string: подсказка не должна порождать FMAP001.
        var source = """
            using FusionMapper;

            public class Src { public string Id { get; set; } public int Name { get; set; } }
            public class Tgt { public string Id { get; set; } public string Nmae { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var titles = await CodeFixVerifier.GetFixTitlesAsync(source, "FMAP005").ConfigureAwait(false);

        await Assert.That(titles.Any(t => t.Contains("suggested paths", StringComparison.Ordinal))).IsFalse();
        await Assert.That(titles.Any(t => t.Contains("FusionMapperIgnore", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task FMAP012_Fix_Makes_Method_Static()
    {
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                public long Map(decimal value) => (long)value;
            }
            """;

        var fixedSource = await CodeFixVerifier
            .ApplyFixByTitleAsync(source, "FMAP012", "static").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("public static long Map");

        var hasFix = await CodeFixVerifier.HasFixAsync(fixedSource, "FMAP012").ConfigureAwait(false);
        await Assert.That(hasFix).IsFalse();
    }

    [Test]
    public async Task FMAP012_Fix_Makes_Method_Internal()
    {
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                private static long Map(decimal value) => (long)value;
            }
            """;

        var fixedSource = await CodeFixVerifier
            .ApplyFixByTitleAsync(source, "FMAP012", "internal").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("internal static long Map");

        var hasFix = await CodeFixVerifier.HasFixAsync(fixedSource, "FMAP012").ConfigureAwait(false);
        await Assert.That(hasFix).IsFalse();
    }

    [Test]
    public async Task FMAP012_Fix_Makes_ProtectedInternal_Method_Internal()
    {
        // Замена только первого токена давала бы "internal internal" (CS1004).
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                protected internal static long Map(decimal value) => (long)value;
            }
            """;

        var fixedSource = await CodeFixVerifier
            .ApplyFixByTitleAsync(source, "FMAP012", "internal").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("internal static long Map");
        await Assert.That(fixedSource.Contains("internal internal", StringComparison.Ordinal)).IsFalse();

        var hasFix = await CodeFixVerifier.HasFixAsync(fixedSource, "FMAP012").ConfigureAwait(false);
        await Assert.That(hasFix).IsFalse();
    }

    [Test]
    public async Task FMAP012_Fix_Makes_PrivateProtected_Method_Internal()
    {
        // "internal protected" ≡ protected internal — всё ещё недоступно по ConversionSignature.
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                private protected static long Map(decimal value) => (long)value;
            }
            """;

        var fixedSource = await CodeFixVerifier
            .ApplyFixByTitleAsync(source, "FMAP012", "internal").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("internal static long Map");
        await Assert.That(fixedSource.Contains("protected", StringComparison.Ordinal)).IsFalse();

        var hasFix = await CodeFixVerifier.HasFixAsync(fixedSource, "FMAP012").ConfigureAwait(false);
        await Assert.That(hasFix).IsFalse();
    }

    [Test]
    public async Task FMAP012_Fix_Makes_ImplicitPrivate_Method_Internal()
    {
        // Без модификаторов доступа доступность неявно private — фикс обязан вставить internal.
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                static long Map(decimal value) => (long)value;
            }
            """;

        var fixedSource = await CodeFixVerifier
            .ApplyFixByTitleAsync(source, "FMAP012", "internal").ConfigureAwait(false);

        await Assert.That(fixedSource).Contains("internal static long Map");

        var hasFix = await CodeFixVerifier.HasFixAsync(fixedSource, "FMAP012").ConfigureAwait(false);
        await Assert.That(hasFix).IsFalse();
    }

    [Test]
    public async Task FMAP012_Static_Fix_Not_Offered_For_Override()
    {
        // "static override" некомпилируем (CS0112/CS0534) — фикс не должен предлагаться.
        var source = """
            using FusionMapper;

            public class ConversionsBase
            {
                public virtual long Map(decimal value) => (long)value;
            }

            public class Conversions : ConversionsBase
            {
                [FusionMapperConversion]
                public override long Map(decimal value) => (long)value;
            }
            """;

        // GetFixTitlesAsync бросает, если FMAP012 не возникла — диагностика точно есть,
        // но static-фикс для override предлагаться не должен.
        var titles = await CodeFixVerifier.GetFixTitlesAsync(source, "FMAP012").ConfigureAwait(false);
        await Assert.That(titles.Any(t => t.Contains("static", StringComparison.Ordinal))).IsFalse();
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
