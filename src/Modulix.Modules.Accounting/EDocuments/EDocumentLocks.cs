namespace Modulix.Modules.Accounting.EDocuments;

/// <summary>e-belge işlem kilidi adları (<c>ITransactionLock</c>); kilit veritabanı genelinde olduğundan ad tenant kimliğini taşır.</summary>
internal static class EDocumentLocks
{
    /// <summary>Şirketin e-belge sayacı ve fatura–e-belge tutarlılığı: e-belge gönderimi ve satış faturası iptali bu kilidi alır.</summary>
    public static string Company(Guid? tenantId, Guid companyId) => $"accounting.e-document:{tenantId:N}:{companyId:N}";
}
