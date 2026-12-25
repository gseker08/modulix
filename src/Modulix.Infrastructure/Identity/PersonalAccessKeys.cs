using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Identity;

/// <summary>Anahtar listesi satırı; özet ve ham değer içermez.</summary>
public sealed record AccessKeyInfo(Guid Id, string Name, string Hint, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt, bool Revoked, string Scope);

/// <summary>Yönetici listesi satırı: sahibin görünen adı ve e-postası dahil; özet ve ham değer içermez.</summary>
public sealed record TenantAccessKeyInfo(
    Guid Id, Guid UserId, string Name, string Hint, string OwnerName, string? OwnerEmail,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt, bool Revoked, string Scope);

/// <summary>Yönetici iptalinin sonucu: anahtarın sahibi ve adı (bildirim ve denetim için).</summary>
public sealed record RevokedAccessKey(Guid UserId, string Name, string OwnerName, string? OwnerEmail);

/// <summary>Doğrulanmış anahtarın kimliği (kimlik doğrulama şeması için).</summary>
public sealed record ActiveAccessKey(Guid Id, Guid UserId, Guid TenantId, string Scope);

/// <summary>Üretilen anahtar: <see cref="RawKey"/> yalnızca burada vardır, saklanmaz.</summary>
public sealed record IssuedAccessKey(string RawKey, AccessKeyInfo Key);

/// <summary>Anahtar üretimi geçersiz istek ya da sınır nedeniyle reddedildi.</summary>
public sealed class AccessKeyException(AccessKeyError error) : Exception(error.ToString())
{
    public AccessKeyError Error { get; } = error;
}

public enum AccessKeyError
{
    InvalidName = 1,
    InvalidDuration = 2,
    LimitReached = 3,
}

/// <summary>
/// Kişisel erişim anahtarları (ADR-0047 Ek A). Ham anahtar <c>mxk_</c> + 32 bayt rastgele (base64url); veritabanında yalnızca
/// SHA-256 özeti durur. Kullanıcı ve firma başına en çok <see cref="MaxActivePerUser"/> etkin anahtar bulunur.
/// </summary>
public sealed class PersonalAccessKeys(ModulixDbContext db, TimeProvider time)
{
    public const string Prefix = "mxk_";
    public const int MaxActivePerUser = 5;

    /// <summary>Geçerli sürelerin gün sayısı.</summary>
    public static readonly IReadOnlyList<int> AllowedDays = [30, 90, 365];

    /// <summary>Son kullanım en fazla bu aralıkla yazılır (her istekte yazmamak için).</summary>
    public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    private const int RandomBytes = 32;

    /// <summary>Ham anahtarın özeti: SHA-256, büyük harf onaltılık.</summary>
    public static string Hash(string rawKey) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawKey)));

    /// <summary>Biçim ön denetimi (veritabanına gitmeden): <c>mxk_</c> öneki ve base64url gövde.</summary>
    public static bool LooksValid(string? rawKey)
    {
        if (rawKey is null || rawKey.Length != Prefix.Length + 43 || !rawKey.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in rawKey.AsSpan(Prefix.Length))
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    public Task<IssuedAccessKey> IssueAsync(Guid userId, Guid tenantId, string name, int days, CancellationToken cancellationToken) =>
        IssueAsync(userId, tenantId, name, days, AccessKeyScopes.McpRead, cancellationToken);

    /// <summary><paramref name="scope"/> <see cref="AccessKeyScopes"/> değerlerinden biridir; mevcut anahtarın kapsamı sonradan değişmez.</summary>
    public async Task<IssuedAccessKey> IssueAsync(
        Guid userId, Guid tenantId, string name, int days, string scope, CancellationToken cancellationToken)
    {
        if (scope is not (AccessKeyScopes.McpRead or AccessKeyScopes.McpPropose))
        {
            throw new ArgumentOutOfRangeException(nameof(scope));
        }

        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > AccessKey.NameMaxLength)
        {
            throw new AccessKeyException(AccessKeyError.InvalidName);
        }

        if (!AllowedDays.Contains(days))
        {
            throw new AccessKeyException(AccessKeyError.InvalidDuration);
        }

        DateTimeOffset now = time.GetUtcNow();

        // Sınır kontrolü ile ekleme arasında eşzamanlı istek yarışmasın: kişi + firma başına işlem kapsamlı kilit alınır
        // (sp_getapplock); kilidi bekleyen istek öncekinin yazdığını görerek sayar. Zaten açık bir işlem varsa ona katılır.
        bool ownsTransaction = db.Database.CurrentTransaction is null;
        await using IDbContextTransaction? transaction = ownsTransaction ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        string resource = $"mxk:{userId:N}:{tenantId:N}";
        await db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource = {0}, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 15000; IF @r < 0 THROW 51000, 'Kaynak kilidi alinamadi.', 1;",
            [resource], cancellationToken);

        int active = await db.AccessKeys.CountAsync(
            k => k.UserId == userId && k.TenantId == tenantId && k.RevokedAt == null && k.ExpiresAt > now, cancellationToken);
        if (active >= MaxActivePerUser)
        {
            throw new AccessKeyException(AccessKeyError.LimitReached);
        }

        string raw = Prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(RandomBytes));
        var key = new AccessKey(userId, tenantId, trimmed, Hash(raw), raw[^AccessKey.HintLength..], scope, now, now.AddDays(days));
        db.AccessKeys.Add(key);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return new IssuedAccessKey(raw, ToInfo(key));
    }

    /// <summary>Kişinin bu firmadaki anahtarları (iptal edilenler dahil), yeniden eskiye.</summary>
    public async Task<IReadOnlyList<AccessKeyInfo>> ListAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken)
    {
        List<AccessKey> keys = await db.AccessKeys.AsNoTracking()
            .Where(k => k.UserId == userId && k.TenantId == tenantId)
            .OrderByDescending(k => k.CreatedAt)
            .ToListAsync(cancellationToken);
        return keys.Select(ToInfo).ToList();
    }

    /// <summary>Anahtarı iptal eder; başkasının, başka firmanın ya da zaten iptal edilmiş anahtar için <c>false</c>.</summary>
    public async Task<bool> RevokeAsync(Guid id, Guid userId, Guid tenantId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        int changed = await db.AccessKeys
            .Where(k => k.Id == id && k.UserId == userId && k.TenantId == tenantId && k.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.RevokedAt, now), cancellationToken);
        return changed > 0;
    }

    /// <summary>Firmadaki bütün anahtarlar (sahibi fark etmez; iptal ve süresi dolanlar dahil), yeniden eskiye, en çok 200.</summary>
    public async Task<IReadOnlyList<TenantAccessKeyInfo>> ListForTenantAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        List<TenantAccessKeyInfo> list = await (
                from k in db.AccessKeys.AsNoTracking()
                join u in db.Users.AsNoTracking() on k.UserId equals u.Id
                where k.TenantId == tenantId
                orderby k.CreatedAt descending
                select new TenantAccessKeyInfo(k.Id, k.UserId, k.Name, k.Hint, u.DisplayName, u.Email, k.CreatedAt, k.ExpiresAt, k.LastUsedAt, k.RevokedAt != null, k.Scope))
            .Take(200)
            .ToListAsync(cancellationToken);
        return list;
    }

    /// <summary>
    /// Yönetici iptali: sahibi fark etmez, yalnızca bu firma. Bulunamayan, başka firmanın ya da zaten iptal edilmiş anahtar için <c>null</c>.
    /// </summary>
    public async Task<RevokedAccessKey?> RevokeInTenantAsync(Guid id, Guid tenantId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        int changed = await db.AccessKeys
            .Where(k => k.Id == id && k.TenantId == tenantId && k.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.RevokedAt, now), cancellationToken);
        if (changed == 0)
        {
            return null;
        }

        // Sahip ve ad aynı firma süzgeciyle okunur (iptal yazıldıktan sonra).
        return await (
                from k in db.AccessKeys.AsNoTracking()
                join u in db.Users.AsNoTracking() on k.UserId equals u.Id
                where k.Id == id && k.TenantId == tenantId
                select new RevokedAccessKey(k.UserId, k.Name, u.DisplayName, u.Email))
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Ham anahtara karşılık gelen etkin (iptal edilmemiş, süresi dolmamış) anahtar; yoksa <c>null</c>.</summary>
    public async Task<ActiveAccessKey?> FindActiveAsync(string? rawKey, CancellationToken cancellationToken)
    {
        if (!LooksValid(rawKey))
        {
            return null;
        }

        string hash = Hash(rawKey!);
        DateTimeOffset now = time.GetUtcNow();

        // Sahibi olmayan ya da kilitli kullanıcının anahtarı etkin sayılmaz (çerez yoluyla aynı kilit ölçütü).
        return await (
                from k in db.AccessKeys.AsNoTracking()
                join u in db.Users.AsNoTracking() on k.UserId equals u.Id
                where k.TokenHash == hash && k.RevokedAt == null && k.ExpiresAt > now
                    && (u.LockoutEnd == null || u.LockoutEnd <= now)
                select new ActiveAccessKey(k.Id, k.UserId, k.TenantId, k.Scope))
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Son kullanımı işaretler; en fazla <see cref="TouchInterval"/> aralıkla yazar.</summary>
    public Task TouchAsync(Guid id, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset before = now - TouchInterval;
        return db.AccessKeys
            .Where(k => k.Id == id && (k.LastUsedAt == null || k.LastUsedAt < before))
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, now), cancellationToken);
    }

    private AccessKeyInfo ToInfo(AccessKey k) =>
        new(k.Id, k.Name, k.Hint, k.CreatedAt, k.ExpiresAt, k.LastUsedAt, k.RevokedAt is not null, k.Scope);
}
