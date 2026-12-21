using Modulix.Core.Organization;

namespace Modulix.Core.Tests;

public sealed class PositionHierarchyWalkerTests
{
    private static readonly Guid A = Guid.CreateVersion7();
    private static readonly Guid B = Guid.CreateVersion7();
    private static readonly Guid C = Guid.CreateVersion7();
    private static readonly Guid D = Guid.CreateVersion7();

    // A -> B -> C -> D (kenar: çocuk, ebeveyn)
    private static readonly (Guid Child, Guid Parent)[] Chain = [(B, A), (C, B), (D, C)];

    [Fact]
    public void Descendants_derinlik_1_yalniz_dogrudan_alt()
    {
        IReadOnlySet<Guid> result = ManagerHierarchyWalker.Descendants(Chain, A, 1);
        Assert.Equal([B], result);
    }

    [Fact]
    public void Descendants_derinlik_2_iki_seviye()
    {
        IReadOnlySet<Guid> result = ManagerHierarchyWalker.Descendants(Chain, A, 2);
        Assert.Equal(2, result.Count);
        Assert.Contains(B, result);
        Assert.Contains(C, result);
    }

    [Fact]
    public void Descendants_dongu_sonlanir_ve_kok_dahil_degildir()
    {
        (Guid Child, Guid Parent)[] cycle = [(B, A), (C, B), (A, C)];
        IReadOnlySet<Guid> result = ManagerHierarchyWalker.Descendants(cycle, A, 10);
        Assert.Equal(2, result.Count);
        Assert.DoesNotContain(A, result);
    }

    [Fact]
    public void Descendants_maxCount_keser()
    {
        IReadOnlySet<Guid> result = ManagerHierarchyWalker.Descendants(Chain, A, 10, 2);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Descendants_bos_ara_seviye_derinlige_sayilir()
    {
        // B pozisyonunda kimse olmasa da kenar zincirinde köprüdür; derinlik 2 C'ye ulaşır, D'ye ulaşmaz.
        IReadOnlySet<Guid> result = ManagerHierarchyWalker.Descendants(Chain, A, 2);
        Assert.Contains(C, result);
        Assert.DoesNotContain(D, result);
    }

    [Fact]
    public void Subordinates_regresyon_ayni_sonuc()
    {
        (Guid MembershipId, Guid ManagerMembershipId)[] edges = [(B, A), (C, B)];
        IReadOnlySet<Guid> result = ManagerHierarchyWalker.Subordinates(edges, A, 1);
        Assert.Equal([B], result);
        Assert.Empty(ManagerHierarchyWalker.Subordinates(edges, A, 0));
    }
}
