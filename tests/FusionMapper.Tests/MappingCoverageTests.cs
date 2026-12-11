using FusionMapper.Testing;

namespace FusionMapper.Tests;

public class MappingCoverageTests
{
    [Test]
    public async Task Fully_Mapped_Pair_Has_No_Unmapped_Members()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageSource, CoverageTarget>();

        await Assert.That(unmapped).IsEmpty();
        MappingCoverage.AssertAllMembersMapped<CoverageSource, CoverageTarget>();
    }

    [Test]
    public async Task Unmapped_Member_Is_Listed()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageSource, CoverageWithExtra>();

        await Assert.That(unmapped).IsEquivalentTo(["Nickname"]);
    }

    [Test]
    public async Task Assert_Throws_With_Member_Names()
    {
        var exception = Assert.Throws<MappingCoverageException>(
            () => MappingCoverage.AssertAllMembersMapped<CoverageSource, CoverageWithExtra>());

        await Assert.That(exception.UnmappedMembers).IsEquivalentTo(["Nickname"]);
        await Assert.That(exception.Message).Contains("Nickname");
    }

    [Test]
    public async Task Ignored_Member_Is_Not_Unmapped()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageSource, CoverageWithIgnored>();

        await Assert.That(unmapped).IsEmpty();
    }

    [Test]
    public async Task Explicit_Path_Resolving_Member_Is_Mapped()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageSource, CoverageWithExplicitPath>();

        await Assert.That(unmapped).IsEmpty();
    }

    [Test]
    public async Task Explicit_Path_Not_Resolving_Member_Is_Unmapped()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageSource, CoverageWithBrokenPath>();

        await Assert.That(unmapped).IsEquivalentTo(["City"]);
    }

    [Test]
    public async Task Flattened_Member_Is_Mapped()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageNestedSource, CoverageFlattened>();

        await Assert.That(unmapped).IsEmpty();
    }

    [Test]
    public async Task Case_Insensitive_And_Underscore_Matches_Are_Mapped()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageQuirkySource, CoverageQuirkyTarget>();

        await Assert.That(unmapped).IsEmpty();
    }

    [Test]
    public async Task Inherited_Target_Members_Are_Checked()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageSource, CoverageDerived>();

        await Assert.That(unmapped).IsEquivalentTo(["Extra"]);
    }

    [Test]
    public async Task Recursive_Graph_Does_Not_Hang_Flattening()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageNode, CoverageNodeDto>();

        await Assert.That(unmapped).IsEquivalentTo(["Missing"]);
    }

    [Test]
    public async Task Flattening_Through_Recursive_Type_Is_Mapped()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageNode, CoverageDeepNodeDto>();

        await Assert.That(unmapped).IsEmpty();
    }

    [Test]
    public async Task Collection_Aggregates_Are_Mapped()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageOrder, CoverageOrderDto>();

        await Assert.That(unmapped).IsEmpty();
        MappingCoverage.AssertAllMembersMapped<CoverageOrder, CoverageOrderDto>();
    }

    [Test]
    public async Task Flattened_Collection_Aggregate_Is_Mapped()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageFlattenedAggregateSource, CoverageFlattenedAggregateDto>();

        await Assert.That(unmapped).IsEmpty();
    }

    [Test]
    public async Task Empty_Explicit_Path_Falls_Back_To_Name_Matching()
    {
        // Runtime honoring: [FusionMapperProperty("")] игнорируется (SourcePath.Length > 0),
        // член маппится по имени — checker не должен объявлять его unmapped.
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageSource, CoverageWithEmptyPath>();

        await Assert.That(unmapped).IsEmpty();
    }

    [Test]
    public async Task Inherited_Source_Members_And_Fields_Are_Read()
    {
        var unmapped = MappingCoverage.GetUnmappedMembers<CoverageDerivedSource, CoverageBaseSourceTarget>();

        await Assert.That(unmapped).IsEmpty();
        MappingCoverage.AssertAllMembersMapped<CoverageDerivedSource, CoverageBaseSourceTarget>();
    }

    private sealed class CoverageSource
    {
        public string Name { get; set; } = "";
        public int Value { get; set; }
    }

    private class CoverageTarget
    {
        public string Name { get; set; } = "";
        public int Value { get; set; }
    }

    private sealed class CoverageWithExtra
    {
        public string Name { get; set; } = "";
        public int Value { get; set; }
        public string Nickname { get; set; } = "";
    }

    private sealed class CoverageWithIgnored
    {
        public string Name { get; set; } = "";
        public int Value { get; set; }

        [FusionMapperIgnore]
        public string Nickname { get; set; } = "";
    }

    private sealed class CoverageWithExplicitPath
    {
        public string Name { get; set; } = "";

        [FusionMapperProperty("Value")]
        public int Number { get; set; }
    }

    private sealed class CoverageWithBrokenPath
    {
        public string Name { get; set; } = "";

        [FusionMapperProperty("DoesNotExist")]
        public string City { get; set; } = "";
    }

    private sealed class CoverageAddress
    {
        public string City { get; set; } = "";
    }

    private sealed class CoverageCustomer
    {
        public CoverageAddress Address { get; set; } = new();
    }

    private sealed class CoverageNestedSource
    {
        public CoverageCustomer Customer { get; set; } = new();
    }

    private sealed class CoverageFlattened
    {
        public string CustomerAddressCity { get; set; } = "";
    }

    private sealed class CoverageQuirkySource
    {
        public string name { get; set; } = "";
        public int Value { get; set; }
    }

    private sealed class CoverageQuirkyTarget
    {
        public string Name { get; set; } = "";
        public int _value = 1;
    }

    private sealed class CoverageDerived : CoverageTarget
    {
        public string Extra { get; set; } = "";
    }

    private sealed class CoverageNode
    {
        public string Name { get; set; } = "";
        public CoverageNode? Child { get; set; }
    }

    private sealed class CoverageNodeDto
    {
        public string Name { get; set; } = "";
        public CoverageNodeDto? Child { get; set; }
        public string Missing { get; set; } = "";
    }

    private sealed class CoverageDeepNodeDto
    {
        public string ChildChildName { get; set; } = "";
    }

    private sealed class CoverageItem
    {
        public int Value { get; set; }
        public string Name { get; set; } = "";
    }

    private sealed class CoverageOrder
    {
        public List<CoverageItem> Items { get; set; } = [];
    }

    private sealed class CoverageOrderDto
    {
        public int ItemsValueSum { get; set; }
        public string ItemsNameFirstOrDefault { get; set; } = "";
        public int ItemsCount { get; set; }
    }

    private sealed class CoverageCustomerWithAddresses
    {
        public List<CoverageAddress> Addresses { get; set; } = [];
    }

    private sealed class CoverageFlattenedAggregateSource
    {
        public CoverageCustomerWithAddresses Customer { get; set; } = new();
    }

    private sealed class CoverageFlattenedAggregateDto
    {
        public string CustomerAddressesFirstOrDefaultCity { get; set; } = "";
    }

    private sealed class CoverageWithEmptyPath
    {
        public string Name { get; set; } = "";

        [FusionMapperProperty("")]
        public int Value { get; set; }
    }

    private class CoverageBaseSource
    {
        public int Id = 42;
        public string Tag { get; set; } = "";
    }

    private sealed class CoverageDerivedSource : CoverageBaseSource
    {
        public string Name { get; set; } = "";
    }

    private sealed class CoverageBaseSourceTarget
    {
        public int Id { get; set; }
        public string Tag { get; set; } = "";
        public string Name { get; set; } = "";
    }
}