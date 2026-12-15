namespace Modulix.Shared.Crm;

// Kayıt paylaşımı uçlarının (/api/crm/<tür>/{id}/shares, ADR-0069) sözleşmeleri.

/// <summary>Paylaşım hakları (bayrak, <see cref="RecordShareRightsDto"/> değerlerinin toplamı).</summary>
public static class RecordShareRightsDto
{
    public const int Read = 1;
    public const int Update = 2;
    public const int Delete = 4;
    public const int Assign = 8;
    public const int Share = 16;
}

/// <summary>Paylaşım hedef türleri.</summary>
public static class RecordShareTargetKindDto
{
    /// <summary>Tek üye; <c>TargetId</c> kullanıcı (hesap) kimliğidir.</summary>
    public const int User = 1;

    /// <summary>Elle kurulan ekip; <c>TargetId</c> ekip kimliğidir (departman ekibi hedef olamaz).</summary>
    public const int Team = 2;
}

/// <summary>Kaydın paylaşım satırı. <c>Rights</c> her zaman Okuma bayrağını taşır.</summary>
public sealed record RecordShareDto(
    Guid Id,
    int TargetKind,
    Guid TargetId,
    string TargetName,
    int Rights,
    string? GrantedByName,
    DateTimeOffset CreatedAt);

/// <summary>Paylaşım ekler ya da aynı hedefin haklarını değiştirir (PUT, upsert).</summary>
public sealed record SaveRecordShareRequest(int TargetKind, Guid TargetId, int Rights);
