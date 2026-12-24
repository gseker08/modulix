using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Contracts.Domain;

namespace Modulix.Modules.Contracts.Records;

/// <summary>Belge üst bilgisi (PDF baytları olmadan; listelerde bayt yüklenmez).</summary>
internal sealed record ContractDocumentMeta(
    Guid Id, Guid ContractId, int ContractVersionNo, bool IsFinal, Guid TemplateId, int TemplateVersionNo, string TemplateName, bool IsExample,
    string FileName, int SizeBytes, string Sha256, Guid? CreatedBy, DateTimeOffset CreatedAt);

// Şablon, şablon sürümü, belge ve ortak taraf okumaları. Çağıran sözleşmenin/şablonun görünürlüğünü (izin ve kapsam) kayıt boru hattında doğrulamış olmalıdır.
internal sealed partial class ContractReader
{
    public Task<ContractTemplate?> TemplateAsync(Guid templateId, CancellationToken cancellationToken) =>
        data.Set<ContractTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == templateId, cancellationToken);

    public async Task<List<ContractTemplateVersion>> TemplateVersionsAsync(Guid templateId, CancellationToken cancellationToken) =>
        await data.Set<ContractTemplateVersion>().AsNoTracking().Where(v => v.TemplateId == templateId).OrderByDescending(v => v.VersionNo).ToListAsync(cancellationToken);

    public Task<ContractTemplateVersion?> TemplateVersionAsync(Guid templateId, int versionNo, CancellationToken cancellationToken) =>
        data.Set<ContractTemplateVersion>().AsNoTracking().SingleOrDefaultAsync(v => v.TemplateId == templateId && v.VersionNo == versionNo, cancellationToken);

    public async Task<List<ContractDocumentMeta>> DocumentsAsync(Guid contractId, CancellationToken cancellationToken) =>
        await Metas(data.Set<ContractDocument>().AsNoTracking().Where(d => d.ContractId == contractId).OrderByDescending(d => d.CreatedAt)).ToListAsync(cancellationToken);

    public Task<ContractDocumentMeta?> DocumentMetaAsync(Guid contractId, Guid documentId, CancellationToken cancellationToken) =>
        Metas(data.Set<ContractDocument>().AsNoTracking().Where(d => d.ContractId == contractId && d.Id == documentId)).SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Belgenin PDF baytları: dosya kimliği varsa ortak depodan, yoksa eski içerik sütunundan. Kimlik dolu ama depoda içerik yoksa sütuna
    /// düşülmez, <c>null</c> döner. Çağıran, belgenin görülebildiğini ve indirme iznini önceden denetlemiş olmalıdır.
    /// </summary>
    public async Task<byte[]?> DocumentContentAsync(Guid contractId, Guid documentId, CancellationToken cancellationToken)
    {
        var document = data.Set<ContractDocument>().AsNoTracking().Where(d => d.ContractId == contractId && d.Id == documentId);
        var fileId = await document.Select(d => d.FileId).SingleOrDefaultAsync(cancellationToken);
        if (fileId is not { } stored)
        {
            return await document.Select(d => (byte[]?)d.Content).SingleOrDefaultAsync(cancellationToken);
        }

        return await StoredContentAsync(stored, cancellationToken);
    }

    /// <summary>
    /// İmza ve taahhüt kanıtının baytları: dosya kimliği varsa ortak depodan (içerik yoksa <c>null</c>, sütuna düşülmez), yoksa eski içerik
    /// sütunundan. Çağıran, dosyanın görülebildiğini ve indirme iznini önceden denetlemiş olmalıdır.
    /// </summary>
    public async Task<byte[]?> EvidenceContentAsync(Guid? fileId, byte[] legacy, CancellationToken cancellationToken) =>
        fileId is { } stored ? await StoredContentAsync(stored, cancellationToken) : legacy;

    private async Task<byte[]?> StoredContentAsync(Guid stored, CancellationToken cancellationToken)
    {
        await using var file = await files.OpenAsync(stored, ContractsModule.Entities.Contract, cancellationToken);
        if (file is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        await file.Content.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    /// <summary>
    /// İçeriği hâlâ satırda duran belgeler (eski önce). <b>İzlenen</b> satırlardır: yalnızca <c>contracts.document-move</c> işi kullanır, dosya
    /// kimliğini işler ve zamanlayıcı tur sonunda kaydeder.
    /// </summary>
    public async Task<List<ContractDocument>> UnmovedDocumentsAsync(int take, CancellationToken cancellationToken) =>
        await data.Set<ContractDocument>().Where(d => d.FileId == null && d.SizeBytes > 0 && d.SizeBytes <= ContractDocument.MaxStoredBytes)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).Take(take).ToListAsync(cancellationToken);

    public Task<Party?> PartyAsync(Guid partyId, CancellationToken cancellationToken) =>
        data.Set<Party>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == partyId, cancellationToken);

    public Task<Person?> PersonAsync(Guid personId, CancellationToken cancellationToken) =>
        data.Set<Person>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == personId, cancellationToken);

    private static IQueryable<ContractDocumentMeta> Metas(IQueryable<ContractDocument> source) =>
        source.Select(d => new ContractDocumentMeta(
            d.Id, d.ContractId, d.ContractVersionNo, d.IsFinal, d.TemplateId, d.TemplateVersionNo, d.TemplateName, d.IsExample, d.FileName, d.SizeBytes, d.Sha256, d.CreatedBy, d.CreatedAt));
}
