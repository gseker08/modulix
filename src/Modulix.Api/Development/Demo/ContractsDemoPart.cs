using System.Text;
using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Sözleşme modülünün örnek verisi: şablonlar, onay kuralları ve vekâlet, sözleşmeler (taraflar, kalemler), iç onay, belge,
/// imza (manuel doğrulama ve simülasyon sağlayıcısı), taahhütler, yenileme, fesih ve zamanlanmış tur. Her adım işi yapan
/// demo üyesinin oturumuyla modül uçlarından geçer.
/// </summary>
public sealed partial class ContractsDemoPart : IDemoSeedPart
{
    private const string Base = "/api/contracts";
    private const string Signer = "ayse";
    private const string Verifier = "deniz";
    private const string Delegate = "zeynep";

    public string Name => "Sözleşmeler (onay, imza, taahhüt, yenileme)";

    public string? ModuleKey => "contracts";

    public int Order => 32;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync("contracts.contract", cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        // Sözleşme tarihleri firmanın saat dilimindeki bugüne göre hesaplanır (yürürlük ve yenileme kuralları o günü kullanır).
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(context.Now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

        await SettingsAsync(context, cancellationToken);
        Dictionary<string, Guid> templates = await TemplatesAsync(context, cancellationToken);
        await ApprovalSetupAsync(context, cancellationToken);
        foreach (DemoContract contract in Contracts)
        {
            await SeedContractAsync(context, contract, templates, today, cancellationToken);
        }

        // Zamanlanmış tur: yürürlük geçişleri, süre dolumu, otomatik yenileme, yenileme hatırlatmaları ve taahhüt ihlalleri.
        await context.Api.PostAsync($"{Base}/scheduler/run", null, cancellationToken);
        await context.Api.PostAsync($"{Base}/scheduler/run", null, cancellationToken);
    }

    // ---- Ayarlar, şablonlar, onay kuralları

    private static async Task SettingsAsync(DemoSeedContext context, CancellationToken ct)
    {
        Dictionary<string, string> wanted = new()
        {
            ["contracts.signature.provider"] = "simulation",
            ["contracts.renewal.allow-auto"] = "true",
            ["contracts.document.provider-name"] = context.Tenant.Name,
            ["contracts.document.provider-details"] = "Gebze Antreposu, Kocaeli · 0262 555 00 00 · sozlesme@acmelojistik.demo",
            ["contracts.document.footer-note"] = "Bu belge sözleşme yönetim sisteminden üretilmiştir.",
        };
        JsonArray current = (await context.Api.GetAsync("/api/settings", ct))!["settings"]!.AsArray();
        Dictionary<string, object> values = wanted.ToDictionary(
            w => w.Key,
            w => (object)new { value = w.Value, version = current.FirstOrDefault(s => s!["key"]!.GetValue<string>() == w.Key)?["version"]?.GetValue<long>() ?? 0 });
        await context.Api.PutAsync("/api/settings", new { values }, ct);
    }

    /// <summary>Şablonları açar ve yayımlar; sözleşme türü → şablon kimliği döner. Ayrıca bir örnek taslak ve bir arşivli şablon bırakır.</summary>
    private static async Task<Dictionary<string, Guid>> TemplatesAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi api = context.Api;
        Dictionary<string, Guid> byType = [];
        foreach ((string name, string? type, string scope, string description, string heading, string[] clauses) in Templates)
        {
            JsonNode template = (await api.PostAsync($"{Base}/templates", new
            {
                name, body = Body(heading, clauses, type is not ("Nda" or "Employment")), language = "tr", contractType = type, usageScope = scope, description,
            }, ct))!;
            template = (await api.PostAsync($"{Base}/templates/{Id(template)}/publish", new { version = Version(template), reason = "İlk yayım" }, ct))!;
            byType.TryAdd(type!, Id(template));
            if (type == "Service" && byType[type] == Id(template))
            {
                // Taşıma şablonu hukuk görüşünden sonra güncellenip ikinci sürümüyle yeniden yayımlanır.
                string[] revised = [.. clauses, "Taraflar, mücbir sebep hâllerinde yükümlülüklerini ifa edememekten sorumlu tutulamaz."];
                template = (await api.PutAsync($"{Base}/templates/{Id(template)}", new
                {
                    name, body = Body(heading, revised), language = "tr", contractType = type, usageScope = scope, description, version = Version(template),
                }, ct))!;
                await api.PostAsync($"{Base}/templates/{Id(template)}/publish", new { version = Version(template), reason = "Mücbir sebep maddesi eklendi" }, ct);
            }
        }

        JsonNode sample = (await api.GetAsync($"{Base}/templates/sample", ct))!;
        await api.PostAsync($"{Base}/templates", new
        {
            name = sample["name"]!.GetValue<string>(), body = sample["body"]!.GetValue<string>(), isExample = true,
            description = "Ürünle gelen örnek metin; hukuki inceleme yapılmadan kullanılmaz.",
        }, ct);

        JsonNode old = (await api.PostAsync($"{Base}/templates", new
        {
            name = "Taşıma hizmet sözleşmesi (2024 metni)", body = Body("TAŞIMA HİZMET SÖZLEŞMESİ", ["Taşıma bedelleri sefer bazında faturalanır."]),
            contractType = "Service", description = "2024 yılında kullanılan eski metin.",
        }, ct))!;
        old = (await api.PostAsync($"{Base}/templates/{Id(old)}/publish", new { version = Version(old) }, ct))!;
        await api.PostAsync($"{Base}/templates/{Id(old)}/archive", new { version = Version(old), reason = "Yerini güncel taşıma sözleşmesi metni aldı." }, ct);
        return byType;
    }

    private static string Body(string heading, string[] clauses, bool priced = true)
    {
        StringBuilder text = new();
        text.Append($"# {heading}\n\nSözleşme no: {{{{sozlesme.numara}}}} (sürüm {{{{sozlesme.surum}}}})\nDüzenleme tarihi: {{{{tarih.bugun}}}}\n\n");
        text.Append("## 1. Taraflar\n\n{{hizmet_veren.unvan}} ile {{musteri.unvan}} (vergi dairesi {{musteri.vergi_dairesi}}, vergi no {{musteri.vergi_no}}, adres: {{musteri.adres}}) arasında düzenlenmiştir.\n\n{{taraflar_listesi}}\n\n");
        text.Append("## 2. Konu\n\n{{sozlesme.baslik}}\n{{sozlesme.aciklama}}\n\n");
        text.Append("## 3. Süre ve yenileme\n\nSözleşme {{sozlesme.baslangic_tarihi}} tarihinde başlar, bitiş: {{sozlesme.bitis_tarihi}}. Yenileme yöntemi: {{sozlesme.yenileme_yontemi}}.\n\n");
        text.Append(priced
            ? "## 4. Kapsam ve bedel\n\n{{kalem_tablosu}}\n\nÖdeme koşulları: {{sozlesme.odeme_kosullari}}\n\n## 5. Özel hükümler\n\n"
            : "## 4. Mali hükümler\n\n{{sozlesme.odeme_kosullari}}\n\n## 5. Özel hükümler\n\n");
        for (int i = 0; i < clauses.Length; i++)
        {
            text.Append($"5.{i + 1}. {clauses[i]}\n\n");
        }

        text.Append("## 6. İmza\n\n{{imza_alani}}\n");
        return text.ToString();
    }

    private static async Task ApprovalSetupAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi api = context.Api;
        Guid ceo = context.User(Signer).UserId;
        Guid finance = context.User(Verifier).UserId;
        object[] rules =
        [
            new { name = "Mali İşler onayı: 500.000 TL üzeri", description = "Toplamı 500.000 TL'yi aşan sözleşmeler mali işler onayından geçer.", priority = 10, step = 1, currency = "TRY", minGrossTotal = 500000m, approverId = finance },
            new { name = "Genel Müdür onayı: 2.000.000 TL üzeri", description = "Büyük tutarlı sözleşmelerde ikinci adım genel müdür onayıdır.", priority = 20, step = 2, currency = "TRY", minGrossTotal = 2000000m, approverId = ceo },
            new { name = "Standart dışı madde: Genel Müdür onayı", description = "Standart metinden sapan maddeler genel müdür onayı gerektirir.", priority = 30, step = 2, requiresNonStandardTerms = true, approverId = ceo },
            new { name = "Yüksek riskli sözleşme", description = "Risk düzeyi yüksek işaretlenen sözleşmeler genel müdür onayına gider.", priority = 40, step = 2, minRiskLevel = "High", approverId = ceo },
            new { name = "36 aydan uzun süreli sözleşmeler", description = "Uzun süreli bağlayıcı sözleşmeler (kural şimdilik kapalı).", priority = 50, step = 1, minTermMonths = 36, isActive = false, approverId = ceo },
        ];
        foreach (object rule in rules)
        {
            await api.PostAsync($"{Base}/approval-rules", rule, ct);
        }

        await api.PostAsync($"{Base}/approval-delegations", new
        {
            fromUserId = finance, toUserId = context.User(Delegate).UserId, startsAt = context.Now.AddDays(-1), endsAt = context.Now.AddDays(14),
            note = "Yıl sonu kapanışı ve denetim süresince sözleşme onayları vekâleten verilir.",
        }, ct);
        await api.PostAsync($"{Base}/approval-delegations", new
        {
            fromUserId = ceo, toUserId = finance, startsAt = context.Now.AddDays(20), endsAt = context.Now.AddDays(27), note = "Yurt dışı fuar ziyareti.",
        }, ct);
    }

    // ---- Sözleşme yaşam döngüsü

    private static async Task SeedContractAsync(DemoSeedContext context, DemoContract spec, Dictionary<string, Guid> templates, DateOnly today, CancellationToken ct)
    {
        DemoApi owner = await context.AsAsync(spec.OwnerKey);
        DateOnly start = spec.Stage == DemoContractStage.Signed && spec.RenewalMode == "Automatic" ? today.AddYears(-1).AddDays(1) : today.AddDays(spec.StartDay);
        DateOnly? end = spec.TermMonths == 0 ? null : start.AddMonths(spec.TermMonths).AddDays(-1);
        Guid? partyId = await PartyAsync(context, spec, ct);
        if (partyId is null)
        {
            return;
        }

        Guid id = await CreateAsync(context, owner, spec, partyId.Value, start, end, ct);
        string url = $"{Base}/contracts/{id}";
        if (spec.Stage == DemoContractStage.Draft)
        {
            return;
        }

        if (spec.Stage == DemoContractStage.CancelledDraft)
        {
            await ActionAsync(owner, id, "cancel", spec.StageNote, ct);
            return;
        }

        await ActionAsync(owner, id, "send-to-review", null, ct);
        if (spec.Stage == DemoContractStage.InReview)
        {
            return;
        }

        await ActionAsync(await context.AsAsync(spec.OwnerKey == Verifier ? Signer : Verifier), id, "mark-ready", null, ct);
        Guid templateId = templates[spec.Type];
        if (spec.Stage == DemoContractStage.Ready)
        {
            // Taslak kopya: onay öncesi üretilen belge kesin değildir.
            await owner.PostAsync($"{url}/documents", new { templateId }, ct);
            return;
        }

        await ActionAsync(owner, id, "submit-for-approval", null, ct);
        if (spec.Stage is DemoContractStage.ApprovalRejected or DemoContractStage.ReturnedForChanges)
        {
            string decision = spec.Stage == DemoContractStage.ApprovalRejected ? "reject-approval" : "return-for-changes";
            await ActionAsync(await context.AsAsync(await ApproverAsync(context, owner, id, spec, ct)), id, decision, spec.StageNote, ct);
            return;
        }

        int limit = spec.Stage == DemoContractStage.PendingApproval ? spec.ApprovalsGiven : 9;
        for (int given = 0; given < limit && await IsPendingAsync(owner, id, ct); given++)
        {
            string approver = await ApproverAsync(context, owner, id, spec, ct);
            await ActionAsync(await context.AsAsync(approver == Verifier && spec.DelegatedApproval ? Delegate : approver), id, "approve", null, ct);
        }

        if (spec.Stage == DemoContractStage.PendingApproval)
        {
            return;
        }

        JsonNode document = (await owner.PostAsync($"{url}/documents", new { templateId }, ct))!;
        if (spec.Stage == DemoContractStage.Approved)
        {
            return;
        }

        await SignAsync(context, owner, id, spec, Id(document), today, ct);
        if (spec.Stage != DemoContractStage.Signed)
        {
            return;
        }

        foreach (DemoCommitment commitment in spec.Commitments)
        {
            await CommitmentAsync(context, id, commitment, start, end, today, ct);
        }

        await AfterAsync(context, owner, id, spec, today, ct);
    }

    /// <summary>Sözleşmenin karşı tarafı: ana verideki firma; personel sözleşmesinde gerçek kişi ortak kaydı (yoksa açılır).</summary>
    private static async Task<Guid?> PartyAsync(DemoSeedContext context, DemoContract spec, CancellationToken ct)
    {
        if (!spec.Individual)
        {
            return await context.Api.RequireRecordAsync(OperationsDemoHelper.PartyKey, spec.Party, ct);
        }

        if (await context.Api.FindRecordAsync(OperationsDemoHelper.PartyKey, spec.Party, ct) is { } existing)
        {
            return existing;
        }

        try
        {
            return await context.Api.CreateRecordAsync(OperationsDemoHelper.PartyKey, new JsonObject
            {
                ["name"] = spec.Party, ["kind"] = "Individual", ["city"] = "Kocaeli", ["phone"] = "0532 555 14 41", ["email"] = "kemal.arslan@acmelojistik.demo",
                ["taxOffice"] = "Gebze", ["taxNumber"] = "38421765208", ["address"] = "Güzeller Mah. Bağdat Cad. No: 18 D: 5, Gebze",
            }, ct);
        }
        catch (DemoSeedException)
        {
            // Gerçek kişi ortak kaydı açılamıyorsa personel sözleşmesi atlanır.
            return null;
        }
    }

    private static async Task<Guid> CreateAsync(DemoSeedContext context, DemoApi owner, DemoContract spec, Guid partyId, DateOnly start, DateOnly? end, CancellationToken ct)
    {
        DemoCompany? company = DemoMasterData.Acme.FirstOrDefault(c => c.Name == spec.Party);
        List<Guid> people = [];
        foreach (DemoPerson person in company?.People ?? [])
        {
            if ((await owner.FindRecordAsync("core.person", person.Email, ct) ?? await owner.FindRecordAsync("core.person", person.LastName, ct)) is { } personId)
            {
                people.Add(personId);
            }
        }

        string renewal = spec.RenewalMode;
        Guid id;
        if (spec.FromQuote && context.HasModule("crm"))
        {
            // Kabul edilmiş tekliften sözleşme: kalemler ve müşteri tekliften gelir.
            Guid quoteId = await DemoAcceptedQuotes.CreateAsync(
                context, spec.OwnerKey, spec.Party, spec.Title, spec.Currency,
                [.. spec.Lines.Select(l => new DemoQuoteLine("Service", l.Name, l.Quantity, l.Unit, l.UnitPrice, l.Period, l.TaxRate))],
                spec.PaymentTerms, "Randevulu teslimat; hat duruşuna yol açan gecikmeler ayrıca raporlanır", ct);
            JsonArray source = (await owner.GetAsync($"{Base}/from-quote/{quoteId}", ct))!["lines"]!.AsArray();
            id = await owner.CreateAsync($"{Base}/from-quote/{quoteId}", new
            {
                lineKeys = source.Select(l => l!["stableKey"]!.GetValue<Guid>()).ToList(),
                type = spec.Type, startDate = start, termMonths = spec.TermMonths, renewalMode = renewal,
                renewalPeriodMonths = renewal == "None" ? (int?)null : 12, noticePeriodDays = spec.NoticeDays,
            }, ct);
        }
        else
        {
            id = await owner.CreateAsync($"{Base}/contracts", new
            {
                title = spec.Title,
                partyId,
                type = spec.Type,
                description = spec.Description,
                personId = people.Count > 0 ? people[0] : (Guid?)null,
                ownerId = context.User(spec.OwnerKey).UserId,
                startDate = start,
                endDate = end,
                isIndefinite = end is null,
                currency = spec.Currency,
                paymentTerms = spec.PaymentTerms,
                renewalMode = renewal,
                renewalPeriodMonths = renewal == "None" ? (int?)null : 12,
                noticePeriodDays = spec.NoticeDays,
                confidentiality = spec.Confidentiality,
                hasNonStandardTerms = spec.NonStandard,
                riskLevel = spec.Risk,
                escalationUserId = renewal == "None" ? (Guid?)null : context.User(Signer).UserId,
            }, ct);
            foreach (DemoContractLine line in spec.Lines)
            {
                await owner.PostAsync($"{Base}/contract-lines", new
                {
                    contractId = id, name = line.Name, kind = line.Kind, quantity = line.Quantity, unitName = line.Unit, unitPrice = line.UnitPrice,
                    discountPercent = line.Discount, taxRatePercent = line.TaxRate, billingPeriod = line.Period,
                }, ct);
            }
        }

        // Taraflar: karşı tarafın imza yetkilisi ve (varsa) operasyon ilgilisi; taşeronda alt yüklenici rolü.
        string[] roles = ["Signatory", "TechnicalContact"];
        for (int i = 0; i < people.Count && i < roles.Length; i++)
        {
            await owner.PostAsync($"{Base}/contract-parties", new
            {
                contractId = id, role = roles[i], partyId, personId = people[i], notes = i == 0 ? "Sözleşmeyi imzalamaya yetkili." : "Günlük operasyon ve mutabakat ilgilisi.",
            }, ct);
        }

        if (spec.Type == "Purchase")
        {
            await owner.PostAsync($"{Base}/contract-parties", new
            {
                contractId = id, role = spec.Party == DemoMasterData.YildizNakliyat ? "Subcontractor" : "Provider", partyId, notes = "Tedarikçi firma.",
            }, ct);
        }

        return id;
    }

    private static async Task<bool> IsPendingAsync(DemoApi api, Guid id, CancellationToken ct) =>
        (await api.GetAsync($"{Base}/contracts/{id}", ct))!["approvalStatus"]!.GetValue<string>() == "Pending";

    /// <summary>Geçerli onay adımının onaylayanı (kural atamışsa o kişi); kural eşleşmediyse sahibi olmayan bir yönetici.</summary>
    private static async Task<string> ApproverAsync(DemoSeedContext context, DemoApi api, Guid id, DemoContract spec, CancellationToken ct)
    {
        JsonNode approval = (await api.GetAsync($"{Base}/contracts/{id}/approval", ct))!;
        JsonNode? step = approval["steps"]!.AsArray().FirstOrDefault(s => s!["isCurrent"]!.GetValue<bool>());
        HashSet<Guid> approved = [.. step?["approvedBy"]!.AsArray().Select(a => a!.GetValue<Guid>()) ?? []];
        foreach (Guid userId in step?["approvers"]!.AsArray().Select(a => a!.GetValue<Guid>()) ?? [])
        {
            if (!approved.Contains(userId) && context.Users.FirstOrDefault(u => u.UserId == userId) is { } user && user.Key != spec.OwnerKey)
            {
                return user.Key;
            }
        }

        return spec.OwnerKey == Signer ? Verifier : Signer;
    }

    // ---- İmza

    private static async Task SignAsync(DemoSeedContext context, DemoApi owner, Guid id, DemoContract spec, Guid documentId, DateOnly signedOn, CancellationToken ct)
    {
        string url = $"{Base}/contracts/{id}";
        DemoPerson? contact = DemoMasterData.Acme.FirstOrDefault(c => c.Name == spec.Party)?.People[0];
        bool provider = spec.Signature == "Provider";
        object counterparty = new
        {
            kind = "External", name = contact is null ? spec.Party : $"{contact.FirstName} {contact.LastName}",
            email = contact?.Email ?? "kemal.arslan@acmelojistik.demo", capacity = contact?.Title ?? "Çalışan",
        };
        object company = provider
            ? new { kind = "External", name = context.User(Signer).DisplayName, email = context.User(Signer).Email, capacity = "Genel Müdür" }
            : new { kind = "Internal", userId = (Guid?)context.User(Signer).UserId, capacity = "Genel Müdür" };

        long version = Version((await owner.GetAsync(url, ct))!);
        JsonNode signature = (await owner.PostAsync($"{url}/signature", new
        {
            version, documentId, method = provider ? "Provider" : "Manual", mode = "Sequential", signatories = new[] { counterparty, company },
        }, ct))!;
        JsonArray signatories = signature["requests"]!.AsArray().OrderBy(r => r!["createdAt"]!.GetValue<DateTimeOffset>()).Last()!["signatories"]!.AsArray();
        Guid Signatory(int position) => Id(signatories.First(s => s!["position"]!.GetValue<int>() == position)!);

        switch (spec.Stage)
        {
            case DemoContractStage.SignaturePending:
                await owner.PostAsync($"{url}/signature/signatories/{Signatory(1)}/remind", null, ct);
                return;
            case DemoContractStage.SignatureCancelled:
                await owner.PostAsync($"{url}/signature/cancel", new { reason = spec.StageNote }, ct);
                return;
            case DemoContractStage.SignatureDeclined when provider:
                await owner.PostAsync($"{url}/signature/simulate", new { signatoryPosition = 1, type = "Declined", note = spec.StageNote }, ct);
                return;
            case DemoContractStage.SignatureDeclined:
                await owner.PostAsync($"{url}/signature/signatories/{Signatory(1)}/decline", new { reason = spec.StageNote }, ct);
                return;
        }

        int count = spec.Stage == DemoContractStage.PartiallySigned ? 1 : 2;
        for (int position = 1; position <= count; position++)
        {
            if (provider)
            {
                await owner.PostAsync($"{url}/signature/simulate", new { signatoryPosition = position, type = "Signed" }, ct);
                continue;
            }

            // Manuel imza: imzalı nüshayı imzacının kendisi değil, doğrulama yetkilisi kaydeder.
            DemoApi verifier = await context.AsAsync(Verifier);
            await verifier.PostAsync($"{url}/signature/signatories/{Signatory(position)}/manual", new
            {
                signedOn, fileName = $"imzali-sozlesme-{position}.pdf", contentBase64 = Convert.ToBase64String(DemoFiles.Pdf($"Imzali sozlesme nushasi {position}")),
                note = position == 1 ? "Karşı tarafın ıslak imzalı nüshası kargo ile ulaştı." : "Şirket kaşesi ve yetkili imzası tamamlandı.",
            }, ct);
        }
    }

    // ---- Taahhütler

    private static async Task CommitmentAsync(DemoSeedContext context, Guid contractId, DemoCommitment spec, DateOnly start, DateOnly? end, DateOnly today, CancellationToken ct)
    {
        DemoApi responsible = await context.AsAsync(spec.ResponsibleKey);
        Guid id = await responsible.CreateAsync($"{Base}/commitments", new
        {
            contractId,
            title = spec.Title,
            startDate = start,
            dueDate = start.AddDays(spec.FirstDueDay),
            category = spec.Category,
            obligor = spec.Obligor,
            responsibleUserId = context.User(spec.ResponsibleKey).UserId,
            escalationUserId = spec.EscalateAfterDays > 0 ? context.User(Signer).UserId : (Guid?)null,
            kind = spec.Recurrence is null ? "OneTime" : "Periodic",
            recurrence = spec.Recurrence,
            recurrenceEndDate = spec.Recurrence is null ? null : end,
            graceDays = spec.GraceDays,
            escalateAfterDays = spec.EscalateAfterDays,
            metricName = spec.Metric,
            unit = spec.Unit,
            direction = spec.Direction,
            targetValue = spec.Target,
            tolerance = spec.Tolerance,
            consequenceNote = spec.Consequence,
        }, ct);

        JsonArray all = (await responsible.GetAsync($"{Base}/commitments/occurrences?contractId={contractId}&includeClosed=true", ct))!.AsArray();
        List<JsonNode> due = [.. all.Select(o => o!)
            .Where(o => o["commitmentId"]!.GetValue<Guid>() == id && DateOnly.Parse(o["dueDate"]!.GetValue<string>()) <= today)
            .OrderBy(o => o["dueDate"]!.GetValue<string>())];
        string url = $"{Base}/commitments/{id}";
        for (int i = 0; i < due.Count && i < spec.Completed; i++)
        {
            bool evidence = spec.Evidence && i == 0;
            await responsible.PostAsync($"{url}/occurrences/{Id(due[i])}/complete", new
            {
                completedOn = DateOnly.Parse(due[i]["dueDate"]!.GetValue<string>()),
                actualValue = i < spec.Actuals.Length ? spec.Actuals[i] : (decimal?)null,
                note = spec.Metric is null ? "Zamanında tamamlandı." : "Dönem mutabakat raporundan alındı.",
                fileName = evidence ? "taahhut-kaniti.pdf" : null,
                contentBase64 = evidence ? Convert.ToBase64String(DemoFiles.Pdf($"Taahhut kaniti: {contractId:N}")) : null,
            }, ct);
        }

        if (spec.After == "Waive" && due.Count > spec.Completed)
        {
            await context.Api.PostAsync($"{url}/occurrences/{Id(due[spec.Completed])}/waive", new { reason = spec.AfterReason }, ct);
        }
        else if (spec.After == "Cancel")
        {
            await context.Api.PostAsync($"{url}/cancel", new { reason = spec.AfterReason }, ct);
        }
    }

    // ---- Yenileme, fesih, revizyon

    private static async Task AfterAsync(DemoSeedContext context, DemoApi owner, Guid id, DemoContract spec, DateOnly today, CancellationToken ct)
    {
        string url = $"{Base}/contracts/{id}";
        DemoApi manager = await context.AsAsync(Signer);
        switch (spec.After)
        {
            case "RenewalDraft":
                await owner.PostAsync($"{url}/renewal/draft", new { termMonths = 12 }, ct);
                break;
            case "DeclineRenewal":
                await manager.PostAsync($"{url}/renewal/decline", new
                {
                    reason = spec.AfterReason, note = "Yeni dönem için üç tedarikçiden teklif alındı; iskonto oranı daha yüksek olan teklifle ilerlenecek.",
                }, ct);
                break;
            case "Terminate":
                await manager.PostAsync($"{url}/terminate", new { effectiveDate = today, reason = spec.AfterReason, confirmShortNotice = true }, ct);
                break;
            case "TerminatePlanned":
                await manager.PostAsync($"{url}/terminate", new { effectiveDate = today.AddDays(60), reason = spec.AfterReason, confirmShortNotice = true }, ct);
                break;
            case "Revise":
                await ActionAsync(owner, id, "revise", spec.AfterReason, ct);
                break;
        }
    }

    // ---- Ortak

    private static async Task ActionAsync(DemoApi api, Guid id, string action, string? reason, CancellationToken ct)
    {
        JsonNode contract = (await api.GetAsync($"{Base}/contracts/{id}", ct))!;
        await api.PostAsync($"{Base}/contracts/{id}/{action}", new { version = Version(contract), reason }, ct);
    }

    private static Guid Id(JsonNode node) => node["id"]!.GetValue<Guid>();

    private static long Version(JsonNode node) => node["version"]!.GetValue<long>();
}
