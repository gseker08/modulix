using Modulix.Core.Organization;

namespace Modulix.Core.Tests;

public class ManagerHierarchyWalkerTests
{
    private static readonly Guid[] Ids = [.. Enumerable.Range(0, 8).Select(_ => Guid.NewGuid())];

    // Zincir 0 <- 1 <- 2 <- 3 (üyelik, yönetici)
    private static (Guid, Guid)[] Chain() => [(Ids[1], Ids[0]), (Ids[2], Ids[1]), (Ids[3], Ids[2])];

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(100, 3)]
    public void Depth_limits_the_levels_below_the_manager(int depth, int expected) =>
        Assert.Equal(expected, ManagerHierarchyWalker.Subordinates(Chain(), Ids[0], depth).Count);

    [Fact]
    public void Walk_goes_down_only_and_excludes_the_manager()
    {
        var result = ManagerHierarchyWalker.Subordinates(Chain(), Ids[1], 10);
        Assert.Equal(new HashSet<Guid> { Ids[2], Ids[3] }, result);
        Assert.Empty(ManagerHierarchyWalker.Subordinates(Chain(), Ids[3], 10));
    }

    [Fact]
    public void Cyclic_data_terminates_and_does_not_include_the_root()
    {
        (Guid, Guid)[] cycle = [(Ids[1], Ids[0]), (Ids[2], Ids[1]), (Ids[0], Ids[2])];
        var result = ManagerHierarchyWalker.Subordinates(cycle, Ids[0], 100);
        Assert.Equal(new HashSet<Guid> { Ids[1], Ids[2] }, result);
    }

    [Fact]
    public void Size_limit_truncates_the_result()
    {
        var edges = Enumerable.Range(0, 50).Select(_ => (Guid.NewGuid(), Ids[0])).ToArray();
        Assert.Equal(10, ManagerHierarchyWalker.Subordinates(edges, Ids[0], 5, maxCount: 10).Count);
        Assert.Equal(50, ManagerHierarchyWalker.Subordinates(edges, Ids[0], 5).Count);
    }

    [Fact]
    public void Invalid_depth_gives_empty_result() =>
        Assert.Empty(ManagerHierarchyWalker.Subordinates(Chain(), Ids[0], 0));
}
