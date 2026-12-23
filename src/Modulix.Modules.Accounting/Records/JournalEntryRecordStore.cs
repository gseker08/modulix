using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Yevmiye fişleri (dilim 3). Genel kayıt uçlarından yalnızca elle fiş taslağı açılır, düzenlenir ve silinir; satırların hesapları fişin şirketinin
/// hesap planından olmalıdır. Kesinleştirme ve ters kayıt <see cref="JournalWorkflow"/> ile (kapı açıkken) yapılır; kesinleşmiş fiş değişmez,
/// silinmez. Otomatik fişler (fatura, tahsilat, ödeme) <see cref="JournalPoster"/> ile kaynak belgenin işlemi içinde yazılır.
/// </summary>
internal sealed class JournalEntryRecordStore(AccountingStoreContext context) : AccountingRecordStore<JournalEntry>(context)
{
    public override string EntityKey => AccountingModule.Entities.JournalEntry;

    protected override string ReadPermission => AccountingModule.Permissions.JournalRead;

    protected override string WritePermission => AccountingModule.Permissions.JournalWrite;

    protected override IReadOnlyList<RecordField<JournalEntry>> Fields { get; } =
    [
        Field.Company<JournalEntry>(CompanyField, e => e.CompanyId, (e, v) => e.CompanyId = v),
        Field.Computed<JournalEntry>("number", e => e.Number),
        Field.Computed<JournalEntry>("status", e => e.Status),
        Field.Computed<JournalEntry>("source", e => e.Source),
        Field.Computed<JournalEntry>("sourceId", e => e.SourceId?.ToString()),
        Field.Computed<JournalEntry>("sourceNumber", e => e.SourceNumber),
        Field.Date<JournalEntry>("entryDate", e => e.EntryDate == default ? null : e.EntryDate, (e, v) => e.EntryDate = v ?? default, required: true),
        Field.Text<JournalEntry>("description", JournalEntry.DescriptionMaxLength, e => e.Description, (e, v) => e.Description = string.IsNullOrEmpty(v) ? null : v),
        Field.Computed<JournalEntry>("totalDebit", e => JsonValue.Create(e.TotalDebit)),
        Field.Computed<JournalEntry>("totalCredit", e => JsonValue.Create(e.TotalCredit)),
        Field.Computed<JournalEntry>("reversalOfId", e => e.ReversalOfId?.ToString()),
        Field.Computed<JournalEntry>("reversedById", e => e.ReversedById?.ToString()),
        Field.Computed<JournalEntry>("reverseReason", e => e.ReverseReason),
        Field.Computed<JournalEntry>("postedAt", e => e.PostedAt is { } at ? JsonValue.Create(at) : null),
        Field.Computed<JournalEntry>("postedBy", e => e.PostedBy?.ToString()),
        Field.Computed<JournalEntry>("createdBy", e => e.CreatedBy?.ToString()),
        JournalLines.Field(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<JournalEntry>> Filters { get; } = new Dictionary<string, RecordFilter<JournalEntry>>
    {
        ["status"] = (q, v) => JournalEntry.Statuses.All.Contains(v) ? q.Where(e => e.Status == v) : null,
        ["source"] = (q, v) => JournalEntry.Sources.All.Contains(v) ? q.Where(e => e.Source == v) : null,
        ["sourceId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(e => e.SourceId == id) : null,
        ["ledgerAccountId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(e => e.Lines.Any(l => l.LedgerAccountId == id)) : null,
        ["accountId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(e => e.Lines.Any(l => l.AccountId == id)) : null,
        ["dateFrom"] = (q, v) => FilterValue.Day(v) is { } day ? q.Where(e => e.EntryDate >= day) : null,
        ["dateTo"] = (q, v) => FilterValue.Day(v) is { } day ? q.Where(e => e.EntryDate <= day) : null,
    };

    protected override IQueryable<JournalEntry> Load(IQueryable<JournalEntry> source) => source.Include(e => e.Lines);

    protected override IOrderedQueryable<JournalEntry> Order(IQueryable<JournalEntry> source) =>
        source.OrderByDescending(e => e.EntryDate).ThenByDescending(e => e.CreatedAt);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("entryDate", "number", "totalDebit", "status", "source", "createdAt");

    protected override IOrderedQueryable<JournalEntry> Order(IQueryable<JournalEntry> source, string? sort)
    {
        bool desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "entryDate" => By(source, e => e.EntryDate, desc).ThenByDescending(e => e.CreatedAt),
            "number" => By(source, e => e.Number, desc),
            "totalDebit" => By(source, e => e.TotalDebit, desc),
            "status" => By(source, e => e.Status, desc),
            "source" => By(source, e => e.Source, desc),
            "createdAt" => By(source, e => e.CreatedAt, desc),
            _ => Order(source),
        };
    }

    protected override IQueryable<JournalEntry> Search(IQueryable<JournalEntry> source, string term) =>
        source.Where(e => (e.Number != null && e.Number.Contains(term))
            || (e.Description != null && e.Description.Contains(term))
            || (e.SourceNumber != null && e.SourceNumber.Contains(term)));

    protected override async Task DecorateAsync(IReadOnlyList<JournalEntry> entities, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. entities.SelectMany(e => e.Lines).Select(l => l.LedgerAccountId).Distinct()];
        if (ids.Count == 0)
        {
            return;
        }

        Dictionary<Guid, (string Code, string Name)> accounts = await Context.Data.Set<LedgerAccount>().AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => (a.Code, a.Name), cancellationToken);
        foreach (JournalLine line in entities.SelectMany(e => e.Lines))
        {
            if (accounts.TryGetValue(line.LedgerAccountId, out (string Code, string Name) account))
            {
                (line.LedgerCode, line.LedgerName) = account;
            }
        }
    }

    protected override void BeforeUpdate(JournalEntry entity, JsonObject values)
    {
        if (!Context.Gate.IsOpen && entity.Status != JournalEntry.Statuses.Draft)
        {
            throw new RecordConflictException(AccountingMessages.Journal.Locked);
        }
    }

    protected override Task BeforeDeleteAsync(JournalEntry entity, CancellationToken cancellationToken) =>
        entity.Status == JournalEntry.Statuses.Draft ? Task.CompletedTask : throw new RecordConflictException(AccountingMessages.Journal.Locked);

    protected override async Task AppliedAsync(JournalEntry entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (Context.Gate.IsOpen && !isNew)
        {
            if (Context.Gate.Effect is { } effect)
            {
                await effect(Context, entity, cancellationToken);
            }

            return;
        }

        if (isNew)
        {
            entity.Status = JournalEntry.Statuses.Draft;
            entity.Source = JournalEntry.Sources.Manual;
        }

        // Taslakta satır hesapları ve cariler fişin şirketine ait olmalı (pasiflik kesinleştirmede denetlenir).
        List<Guid> ledgerIds = [.. entity.Lines.Select(l => l.LedgerAccountId).Distinct()];
        Guid companyId = entity.CompanyId;
        int found = await Context.Data.Set<LedgerAccount>().AsNoTracking()
            .CountAsync(a => ledgerIds.Contains(a.Id) && a.CompanyId == companyId, cancellationToken);
        List<RecordFieldError> errors = [];
        if (found != ledgerIds.Count)
        {
            errors.Add(new RecordFieldError(JournalLines.Name, AccountingMessages.Journal.LineAccountInvalid));
        }

        List<Guid> cariIds = [.. entity.Lines.Where(l => l.AccountId is not null).Select(l => l.AccountId!.Value).Distinct()];
        if (cariIds.Count > 0
            && await Context.Data.Set<Account>().AsNoTracking().CountAsync(a => cariIds.Contains(a.Id) && a.CompanyId == companyId, cancellationToken) != cariIds.Count)
        {
            errors.Add(new RecordFieldError(JournalLines.Name, AccountingMessages.Journal.LineCariInvalid));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        foreach (JournalLine line in entity.Lines)
        {
            line.CompanyId = entity.CompanyId;
            line.JournalEntryId = entity.Id;
        }

        JournalPoster.Total(entity);

        // İş akışının oluşturduğu fiş kaynağını taşır ve aynı işlemde kesinleşir; numara en son alınır.
        if (isNew && Context.Gate.JournalCreation is { } creation)
        {
            entity.Source = creation.Source;
            entity.SourceId = creation.SourceId;
            entity.SourceNumber = creation.SourceNumber;
            await JournalPoster.EnsurePostableAsync(Context, entity, cancellationToken);
            await JournalPoster.PostAsync(Context, entity, cancellationToken);
        }
    }
}

/// <summary>Fiş satırlarının JSON alanı (<c>lines</c>): okuma, ayrıştırma ve yazma.</summary>
internal static class JournalLines
{
    public const string Name = "lines";

    internal sealed record Input(Guid LedgerAccountId, decimal Debit, decimal Credit, string? Description, Guid? AccountId);

    public static RecordField<JournalEntry> Field() =>
        new(Name, required: false, nullable: true, Parse, Read, Write);

    private static JsonNode Read(JournalEntry entry) =>
        new JsonArray([.. entry.Lines.OrderBy(l => l.Position).Select(l => (JsonNode)new JsonObject
        {
            ["position"] = l.Position,
            ["ledgerAccountId"] = l.LedgerAccountId.ToString(),
            ["ledgerCode"] = l.LedgerCode,
            ["ledgerName"] = l.LedgerName,
            ["debit"] = l.Debit,
            ["credit"] = l.Credit,
            ["description"] = l.Description,
            ["accountId"] = l.AccountId?.ToString(),
        })]);

    private static void Write(JournalEntry entry, object? value)
    {
        entry.Lines.Clear();
        int position = 1;
        foreach (Input input in value as IReadOnlyList<Input> ?? [])
        {
            entry.Lines.Add(new JournalLine
            {
                JournalEntryId = entry.Id,
                CompanyId = entry.CompanyId,
                Position = position++,
                LedgerAccountId = input.LedgerAccountId,
                Debit = input.Debit,
                Credit = input.Credit,
                Description = input.Description,
                AccountId = input.AccountId,
            });
        }
    }

    internal static ParsedValue Parse(JsonNode node)
    {
        if (node is not JsonArray array)
        {
            return ParsedValue.Fail(AccountingMessages.Journal.LineFormat);
        }

        if (array.Count > JournalEntry.MaxLines)
        {
            return ParsedValue.Fail(AccountingMessages.Journal.TooManyLines(JournalEntry.MaxLines));
        }

        List<Input> lines = [];
        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject line || Id(line, "ledgerAccountId") is not { } ledger)
            {
                return ParsedValue.Fail(AccountingMessages.Journal.LineFormat);
            }

            decimal? debit = Amount(line, "debit");
            decimal? credit = Amount(line, "credit");
            if (debit is null || credit is null)
            {
                return ParsedValue.Fail(AccountingMessages.Journal.LineFormat);
            }

            if (!JournalRules.IsOneSided(debit.Value, credit.Value))
            {
                return ParsedValue.Fail(AccountingMessages.Journal.LineSide);
            }

            string? description = line["description"] is JsonValue d && d.GetValueKind() == JsonValueKind.String ? d.GetValue<string>().Trim() : null;
            if (description is { Length: > JournalLine.DescriptionMaxLength })
            {
                return ParsedValue.Fail(AccountingMessages.Journal.LineFormat);
            }

            Guid? cari = null;
            if (line["accountId"] is { } cariNode && !(cariNode.GetValueKind() == JsonValueKind.String && string.IsNullOrEmpty(cariNode.GetValue<string>())))
            {
                cari = Id(line, "accountId");
                if (cari is null)
                {
                    return ParsedValue.Fail(AccountingMessages.Journal.LineFormat);
                }
            }

            lines.Add(new Input(ledger, debit.Value, credit.Value, string.IsNullOrEmpty(description) ? null : description, cari));
        }

        return ParsedValue.Of(lines);
    }

    private static Guid? Id(JsonObject line, string name) =>
        line[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String && Guid.TryParse(value.GetValue<string>(), out Guid id) && id != Guid.Empty
            ? id
            : null;

    /// <summary>Tutar: verilmemişse 0; sayı, 0 ile üst sınır arasında ve en çok 2 ondalık olmalı (değilse null).</summary>
    private static decimal? Amount(JsonObject line, string name)
    {
        if (!line.TryGetPropertyValue(name, out JsonNode? node) || node is null)
        {
            return 0m;
        }

        return node.GetValueKind() == JsonValueKind.Number && node.AsValue().TryGetValue(out decimal value)
            && value >= 0m && value <= JournalLine.MaxAmount && decimal.Round(value, 2) == value
            ? value
            : null;
    }
}
