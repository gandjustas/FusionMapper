using FusionMapper.Migration;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace FusionMapper.Migration.Tests;

public class DiffWriterTests
{
    [Test]
    public async Task UnifiedDiff_ModifiedLine_ShowsOldAndNew()
    {
        var diff = DiffWriter.UnifiedDiff("File.cs", "a\nb\nc\n", "a\nB\nc\n");
        await Assert.That(diff).Contains("-b");
        await Assert.That(diff).Contains("+B");
        await Assert.That(diff).Contains("--- a/File.cs");
        await Assert.That(diff).Contains("+++ b/File.cs");
        await Assert.That(diff).Contains("@@");
    }

    [Test]
    public async Task UnifiedDiff_Insertion_ShowsAddedLine()
    {
        var diff = DiffWriter.UnifiedDiff("File.cs", "a\nc\n", "a\nb\nc\n");
        await Assert.That(diff).Contains("+b");
    }

    [Test]
    public async Task UnifiedDiff_NoChange_EmptyHunks()
    {
        var diff = DiffWriter.UnifiedDiff("File.cs", "a\nb\n", "a\nb\n");
        await Assert.That(diff).DoesNotContain("@@");
    }
}
