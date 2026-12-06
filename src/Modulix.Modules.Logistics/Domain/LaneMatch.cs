namespace Modulix.Modules.Logistics.Domain;

/// <summary>
/// Müşteri güzergâhı için eşleşen taşıyıcı güzergâhları (saf yüklem; sorguya çevrilir). Taşıyıcı güzergâhı etkin olmalı, çıkış ve varış
/// anahtarı ile ülkesi birebir eşit olmalı (yön önemli: ters yön eşleşmez), taşıma türü iki taraftan biri boşsa ya da eşitse uyar ve
/// kaynakla aynı firma dışlanır.
/// </summary>
public static class LaneMatch
{
    /// <summary><paramref name="all"/> içinde <paramref name="customerLaneId"/> müşteri güzergâhına uyan etkin taşıyıcı güzergâhları.</summary>
    public static IQueryable<Lane> Candidates(IQueryable<Lane> all, Guid customerLaneId)
    {
        IQueryable<Lane> source = all.Where(s => s.Id == customerLaneId && s.Role == Lane.CustomerRole);
        return all.Where(c => c.Role == Lane.CarrierRole && c.IsActive
            && source.Any(s => s.PartyId != c.PartyId
                && s.OriginKey == c.OriginKey && s.OriginCountry == c.OriginCountry
                && s.DestinationKey == c.DestinationKey && s.DestinationCountry == c.DestinationCountry
                && (s.TransportModeKey == null || c.TransportModeKey == null || s.TransportModeKey == c.TransportModeKey)));
    }
}
