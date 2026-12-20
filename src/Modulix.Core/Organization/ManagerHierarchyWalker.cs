namespace Modulix.Core.Organization;

/// <summary>
/// Yönetici hiyerarşisinde bir yöneticinin altındaki üyelikleri bulur (ADR-0070). Saf hesaptır (veritabanı yok): kenarlar bellekte
/// verilir, yöneticiden aşağı genişlik öncelikli gezilir. Ziyaret kümesi döngülü (bozuk) veride de gezintiyi sonlandırır.
/// </summary>
public static class ManagerHierarchyWalker
{
    /// <summary>Bir yöneticinin görebileceği ast sayısı üst sınırı; aşılırsa gezinti keser (kapsam sorgusunun boyutunu sınırlar).</summary>
    public const int MaxSubordinates = 5000;

    /// <summary>
    /// <paramref name="rootMembershipId"/> yöneticisinin en çok <paramref name="depth"/> seviye altındaki üyelik kimlikleri
    /// (yöneticinin kendisi dahil değildir). Kenar: (üyelik, doğrudan yöneticisi).
    /// </summary>
    public static IReadOnlySet<Guid> Subordinates(
        IEnumerable<(Guid MembershipId, Guid ManagerMembershipId)> edges, Guid rootMembershipId, int depth, int maxCount = MaxSubordinates)
    {
        ArgumentNullException.ThrowIfNull(edges);
        HashSet<Guid> result = [];
        if (depth < 1 || maxCount < 1)
        {
            return result;
        }

        ILookup<Guid, Guid> reports = edges.ToLookup(e => e.ManagerMembershipId, e => e.MembershipId);
        HashSet<Guid> visited = [rootMembershipId];
        List<Guid> level = [rootMembershipId];
        for (int d = 0; d < depth && level.Count > 0; d++)
        {
            List<Guid> next = [];
            foreach (Guid manager in level)
            {
                foreach (Guid report in reports[manager])
                {
                    if (!visited.Add(report))
                    {
                        continue;
                    }

                    result.Add(report);
                    if (result.Count >= maxCount)
                    {
                        return result;
                    }

                    next.Add(report);
                }
            }

            level = next;
        }

        return result;
    }
}
