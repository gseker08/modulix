using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Hesap planı (dilim 3). Kod ve şirket oluştururken verilir, sonra değişmez; kod şirket içinde tektir. Fişte kullanılmış hesap silinmez
/// (pasife alınır). Tekdüzen şablonu <see cref="LedgerTemplateLoader"/> ile aynı boru hattından yüklenir.
/// </summary>
internal sealed partial class LedgerAccountRecordStore(AccountingStoreContext context) : AccountingRecordStore<LedgerAccount>(context)
{
    public override string EntityKey => AccountingModule.Entities.LedgerAccount;

    protected override string ReadPermission => AccountingModule.Permissions.LedgerRead;

    protected override string WritePermission => AccountingModule.Permissions.LedgerWrite;

    protected override IReadOnlyList<RecordField<LedgerAccount>> Fields { get; } =
    [
        Field.Company<LedgerAccount>(CompanyField, a => a.CompanyId, (a, v) => a.CompanyId = v),
        Field.Text<LedgerAccount>("code", LedgerAccount.CodeMaxLength, a => a.Code, (a, v) => a.Code = v ?? string.Empty, required: true, createOnly: true),
        Field.Text<LedgerAccount>("name", LedgerAccount.NameMaxLength, a => a.Name, (a, v) => a.Name = v ?? string.Empty, required: true),
        Field.Flag<LedgerAccount>("allowsPosting", a => a.AllowsPosting, (a, v) => a.AllowsPosting = v),
        Field.Choice<LedgerAccount>("status", LedgerAccount.Statuses.All, a => a.Status, (a, v) => a.Status = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<LedgerAccount>> Filters { get; } = new Dictionary<string, RecordFilter<LedgerAccount>>
    {
        ["status"] = (q, v) => LedgerAccount.Statuses.All.Contains(v) ? q.Where(a => a.Status == v) : null,
        ["postable"] = (q, v) => v switch
        {
            "true" => q.Where(a => a.AllowsPosting && a.Status == LedgerAccount.Statuses.Active),
            "false" => q.Where(a => !a.AllowsPosting),
            _ => null,
        },
    };

    protected override IOrderedQueryable<LedgerAccount> Order(IQueryable<LedgerAccount> source) => source.OrderBy(a => a.Code);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("code", "name", "status");

    protected override IOrderedQueryable<LedgerAccount> Order(IQueryable<LedgerAccount> source, string? sort)
    {
        bool desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "code" => By(source, a => a.Code, desc),
            "name" => By(source, a => a.Name, desc).ThenBy(a => a.Code),
            "status" => By(source, a => a.Status, desc).ThenBy(a => a.Code),
            _ => Order(source),
        };
    }

    // Kodun başıyla ya da adın içinden aranır (120 yazan 120 ve alt hesaplarını bulur).
    protected override IQueryable<LedgerAccount> Search(IQueryable<LedgerAccount> source, string term) =>
        source.Where(a => a.Code.StartsWith(term) || a.Name.Contains(term));

    protected override async Task AppliedAsync(LedgerAccount entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (!isNew)
        {
            return;
        }

        if (!CodeRegex().IsMatch(entity.Code))
        {
            throw new RecordValidationException([new RecordFieldError("code", AccountingMessages.Ledger.CodeFormat)]);
        }

        Guid companyId = entity.CompanyId;
        string code = entity.Code;
        if (await Context.Data.Set<LedgerAccount>().AnyAsync(a => a.CompanyId == companyId && a.Code == code, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("code", AccountingMessages.Ledger.CodeTaken)]);
        }
    }

    protected override async Task BeforeDeleteAsync(LedgerAccount entity, CancellationToken cancellationToken)
    {
        Guid id = entity.Id;
        if (await Context.Data.Set<JournalLine>().AnyAsync(l => l.LedgerAccountId == id, cancellationToken))
        {
            throw new RecordConflictException(AccountingMessages.Ledger.InUseNoDelete);
        }
    }

    [GeneratedRegex(LedgerAccount.CodePattern, RegexOptions.CultureInvariant)]
    private static partial Regex CodeRegex();
}
