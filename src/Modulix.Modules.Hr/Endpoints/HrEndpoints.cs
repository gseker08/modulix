using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Hosting;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Hr;
using Modulix.Modules.Hr.Domain;
using Modulix.Modules.Hr.Records;
using Modulix.Shared.Hr;
using Modulix.Shared.Records;

namespace Modulix.Modules.Hr.Endpoints;

/// <summary>
/// İK iş akışı uçları (ADR-0042): izin talebi (dilim 2), masraf beyanı (dilim 3) ve zimmet (dilim 4, tutanak PDF'i dahil) işe giriş/çıkış (dilim 5), duyuru okundu işareti (dilim 6) ve anketler (dilim 7: durum, yanıt, sonuç; bölüm 23b: sonucun CSV dışa aktarımı) ve Core departmanları (bölüm 22: seçici, eski değerlerin eşlenmesi). Talepler, haklar ve tatiller genel kayıt uçlarındadır (<c>/api/records/hr.leave-request</c>,
/// <c>hr.leave-balance</c>, <c>hr.holiday</c>); talebin durumu yalnızca buradaki komutlarla değişir. Yetki ve onaylayan kuralı serviste denetlenir;
/// tenant oturumdan gelir. Önizleme yazmaz (yolu <c>/preview</c> ile biter); salt okunur lisans evresinde eylem POST'u 403'tür.
/// </summary>
internal static class HrEndpoints
{
    /// <summary><paramref name="routes"/> host tarafından <c>/api/hr</c> grubu olarak, oturum ve modül kontrolüyle sarılmış gelir (ADR-0046).</summary>
    public static void MapEndpoints(IEndpointRouteBuilder routes)
    {
        // Bordro komutları (ADR-0063): izinleri uç noktada denetlenir.
        PayrollEndpoints.Map(routes);

        // Rehber ve organizasyon şeması (ADR-0082): çalışan kartı kayıt kapsamındayken herkesin ad ve iletişim bilgisini dar alanlarla verir.
        MapDirectory(routes);

        // İzin uç noktada değil serviste denetlenir: eylemin izni kayda ve duruma göre iş akışında belirlenir.
        var group = routes.MapGroup(string.Empty)
            .WithTags("İnsan Kaynakları")
            .PermissionCheckedInService();

        group.MapGet("/leave-requests/{id:guid}/actions", async (Guid id, ILeaveWorkflow workflow, CancellationToken ct) =>
        {
            var result = await workflow.ActionsAsync(id, ct);
            return result.IsSuccess
                ? Results.Ok(result.Value!.Select(a => new HrActionDto(a.Action, a.Label, a.Allowed, a.Message, a.RequiresReason, a.Destructive)).ToList())
                : RecordProblems.ToProblem(result.Error!);
        });

        group.MapPost("/leave-requests/{id:guid}/actions", async (Guid id, RunHrActionRequest request, ILeaveWorkflow workflow, CancellationToken ct) =>
        {
            var result = await workflow.RunAsync(id, request.Action ?? string.Empty, request.Version, request.Reason, ct);
            return result.IsSuccess
                ? Results.Ok(new RecordResponse(result.Value!.EntityKey, result.Value.Id, result.Value.Version, result.Value.Values))
                : RecordProblems.ToProblem(result.Error!);
        });

        group.MapPost("/leave-requests/preview", async (LeavePreviewRequest request, ILeaveWorkflow workflow, CancellationToken ct) =>
        {
            var result = await workflow.PreviewAsync(request.EmployeeId, request.LeaveTypeKey, request.StartDate, request.EndDate, request.HalfDay, ct);
            return result.IsSuccess
                ? Results.Ok(new LeavePreviewDto(result.Value!.Days, result.Value.RemainingDays, result.Value.PendingDays))
                : RecordProblems.ToProblem(result.Error!);
        });

        // Masraf beyanı iş akışı (dilim 3): gönder, onayla, iade et, reddet, ödendi, iptal. Satırlar ve beyan alanları genel kayıt uçlarındadır.
        group.MapGet("/expense-claims/{id:guid}/actions", async (Guid id, IExpenseWorkflow workflow, CancellationToken ct) =>
        {
            var result = await workflow.ActionsAsync(id, ct);
            return result.IsSuccess
                ? Results.Ok(result.Value!.Select(a => new HrActionDto(a.Action, a.Label, a.Allowed, a.Message, a.RequiresReason, a.Destructive)).ToList())
                : RecordProblems.ToProblem(result.Error!);
        });

        group.MapPost("/expense-claims/{id:guid}/actions", async (Guid id, RunHrActionRequest request, IExpenseWorkflow workflow, CancellationToken ct) =>
        {
            var result = await workflow.RunAsync(id, request.Action ?? string.Empty, request.Version, request.Reason, request.PaymentMethod, ct);
            return result.IsSuccess
                ? Results.Ok(new RecordResponse(result.Value!.EntityKey, result.Value.Id, result.Value.Version, result.Value.Values))
                : RecordProblems.ToProblem(result.Error!);
        });

        // Zimmet iş akışı (dilim 4): teslim aldım, iade al, kayıp. Demirbaş ve zimmet kayıtları genel kayıt uçlarındadır.
        group.MapGet("/asset-assignments/{id:guid}/actions", async (Guid id, IAssetWorkflow workflow, CancellationToken ct) =>
        {
            var result = await workflow.ActionsAsync(id, ct);
            return result.IsSuccess
                ? Results.Ok(result.Value!.Select(a => new HrActionDto(a.Action, a.Label, a.Allowed, a.Message, a.RequiresReason, a.Destructive)).ToList())
                : RecordProblems.ToProblem(result.Error!);
        });

        group.MapPost("/asset-assignments/{id:guid}/actions", async (Guid id, RunHrActionRequest request, IAssetWorkflow workflow, CancellationToken ct) =>
        {
            var result = await workflow.RunAsync(id, request.Action ?? string.Empty, request.Version, request.Reason, ct);
            return result.IsSuccess
                ? Results.Ok(new RecordResponse(result.Value!.EntityKey, result.Value.Id, result.Value.Version, result.Value.Values))
                : RecordProblems.ToProblem(result.Error!);
        });

        // Zimmet tutanağı (PDF): zimmet, demirbaş ve çalışan kayıt boru hattından okunur; zimmeti göremeyen için 404.
        group.MapGet("/asset-assignments/{id:guid}/document", async (Guid id, IRecordPipeline pipeline, CancellationToken ct) =>
        {
            var assignment = await pipeline.GetAsync(new RecordRef(HrModule.Entities.AssetAssignment, id), ct);
            if (!assignment.IsSuccess)
            {
                return RecordProblems.ToProblem(assignment.Error!);
            }

            var values = assignment.Value!.Values;
            var assetId = Guid.Parse(values["assetId"]!.GetValue<string>());
            var employeeId = Guid.Parse(values["employeeId"]!.GetValue<string>());
            var asset = (await pipeline.GetAsync(new RecordRef(HrModule.Entities.Asset, assetId), ct)).Value?.Values;
            var employee = await AssetAssignmentPdf.EmployeeFieldsAsync(pipeline, employeeId, ct);
            string? Text(System.Text.Json.Nodes.JsonObject? source, string field) => source?[field]?.GetValue<string>();
            string? Day(string? iso) => DateOnly.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture) : null;
            string? Moment(string? iso) => DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var m)
                ? m.ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null;

            var status = Text(values, "status") switch { "returned" => "İade alındı", "lost" => "Kayıp", _ => "Zimmette" };
            var model = new AssetAssignmentPdfModel(
                Text(values, "assetTag") ?? string.Empty, Text(values, "assetName") ?? string.Empty, Text(asset, "categoryKey"), Text(asset, "brand"),
                Text(asset, "model"), Text(asset, "serialNumber"), Text(values, "employeeName") ?? string.Empty, employee.EmployeeNumber,
                employee.JobTitle, Day(Text(values, "assignedOn")) ?? string.Empty, Day(Text(values, "expectedReturnOn")), Text(values, "conditionOut"),
                Moment(Text(values, "acknowledgedAt")), Day(Text(values, "returnedOn")), Text(values, "conditionIn"), status,
                DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture));
            return Results.File(AssetAssignmentPdf.Render(model), "application/pdf", $"zimmet-{model.AssetTag}.pdf");
        });

        // İşe giriş/çıkış (dilim 5): süreç başlatma (şablondan görevler tek işlemde), görev ve süreç eylemleri.
        group.MapPost("/employee-checklists/start", async (StartChecklistRequest request, IChecklistWorkflow workflow, CancellationToken ct) =>
        {
            var result = await workflow.StartAsync(request.EmployeeId, request.TemplateId, request.StartDate, ct);
            return result.IsSuccess
                ? Results.Ok(new RecordResponse(result.Value!.EntityKey, result.Value.Id, result.Value.Version, result.Value.Values))
                : RecordProblems.ToProblem(result.Error!);
        });

        group.MapGet("/employee-checklists/{id:guid}/actions", async (Guid id, IChecklistWorkflow workflow, CancellationToken ct) =>
            Actions(await workflow.ChecklistActionsAsync(id, ct)));

        group.MapPost("/employee-checklists/{id:guid}/actions", async (Guid id, RunHrActionRequest request, IChecklistWorkflow workflow, CancellationToken ct) =>
            Record(await workflow.RunChecklistAsync(id, request.Action ?? string.Empty, request.Version, request.Reason, ct)));

        group.MapGet("/checklist-tasks/{id:guid}/actions", async (Guid id, IChecklistWorkflow workflow, CancellationToken ct) =>
            Actions(await workflow.TaskActionsAsync(id, ct)));

        group.MapPost("/checklist-tasks/{id:guid}/actions", async (Guid id, RunHrActionRequest request, IChecklistWorkflow workflow, CancellationToken ct) =>
            Record(await workflow.RunTaskAsync(id, request.Action ?? string.Empty, request.Version, request.Reason, ct)));

        // Duyurular (dilim 6): okundu işareti. Duyuruyu göremeyen için 404; daha önce okunduysa yeniden yazılmaz.
        group.MapPost("/announcements/{id:guid}/read", async (Guid id, IAnnouncementService announcements, CancellationToken ct) =>
            Record(await announcements.MarkReadAsync(id, ct)));

        // Anketler (dilim 7): yanıta aç / kapat, yanıt gönderme (katılım ve cevaplar tek işlemde) ve özet sonuç.
        group.MapGet("/surveys/{id:guid}/actions", async (Guid id, ISurveyService surveys, CancellationToken ct) =>
            Actions(await surveys.ActionsAsync(id, ct)));

        group.MapPost("/surveys/{id:guid}/actions", async (Guid id, RunHrActionRequest request, ISurveyService surveys, CancellationToken ct) =>
            Record(await surveys.RunAsync(id, request.Action ?? string.Empty, request.Version, ct)));

        group.MapPost("/surveys/{id:guid}/responses", async (Guid id, SubmitSurveyRequest request, ISurveyService surveys, CancellationToken ct) =>
            Record(await surveys.SubmitAsync(id, [.. (request.Answers ?? []).Select(a => new SurveyAnswerInput(a.QuestionId, a.Rating, a.Choice, a.Text, a.Choices))], ct)));

        group.MapGet("/surveys/{id:guid}/results", async (Guid id, ISurveyService surveys, CancellationToken ct) =>
        {
            var result = await surveys.ResultsAsync(id, ct);
            return result.IsSuccess
                ? Results.Ok(new SurveyResultsDto(result.Value!.SurveyId, result.Value.ResponseCount, result.Value.HiddenReason,
                    [.. result.Value.Questions.Select(q => new SurveyQuestionResultDto(q.QuestionId, q.Text, q.QuestionType, q.AnswerCount, q.Average,
                        [.. q.Counts.Select(c => new SurveyOptionCountDto(c.Option, c.Count))], q.Texts))]))
                : RecordProblems.ToProblem(result.Error!);
        });

        // Blog onay akışı (bölüm 27): yazar onaya gönderir, yöneten yayınlar ya da gerekçeyle geri çevirir.
        group.MapGet("/blog-posts/{id:guid}/actions", async (Guid id, IBlogReview review, CancellationToken ct) =>
            Actions(await review.ActionsAsync(id, ct)));

        group.MapPost("/blog-posts/{id:guid}/actions", async (Guid id, RunHrActionRequest request, IBlogReview review, CancellationToken ct) =>
            Record(await review.RunAsync(id, request.Action ?? string.Empty, request.Version, request.Reason, ct)));

        // Yorum ve beğeni (bölüm 23d): içeriği görebilen yazar ve beğenir; yorumu yazarı siler, içeriği yöneten gizler/gösterir/siler.
        foreach (var (route, contentEntity, commentEntity) in new[]
        {
            ("announcements", HrModule.Entities.Announcement, HrModule.Entities.AnnouncementComment),
            ("blog-posts", HrModule.Entities.BlogPost, HrModule.Entities.BlogComment),
        })
        {
            group.MapPost($"/{route}/{{id:guid}}/comments", async (Guid id, WriteCommentRequest request, IContentInteractions interactions, CancellationToken ct) =>
            {
                var result = await interactions.CommentAsync(contentEntity, id, request.Body, ct);
                return result.IsSuccess
                    ? Results.Ok(new RecordResponse(result.Value!.EntityKey, result.Value.Id, result.Value.Version, result.Value.Values))
                    : RecordProblems.ToProblem(result.Error!);
            });

            group.MapPost($"/{route}/{{id:guid}}/like", async (Guid id, IContentInteractions interactions, CancellationToken ct) =>
                Record(await interactions.ToggleLikeAsync(contentEntity, id, ct)));

            group.MapPost($"/{commentEntity["hr.".Length..]}s/{{id:guid}}/actions", async (Guid id, RunHrActionRequest request, IContentInteractions interactions, CancellationToken ct) =>
            {
                var result = await interactions.ModerateAsync(commentEntity, id, request.Action ?? string.Empty, request.Version, ct);
                return !result.IsSuccess ? RecordProblems.ToProblem(result.Error!)
                    : result.Value is { } comment ? Results.Ok(new RecordResponse(comment.EntityKey, comment.Id, comment.Version, comment.Values))
                    : Results.NoContent();
            });
        }

        // Sonucun CSV dışa aktarımı (bölüm 23b): sonuç ekranıyla aynı özet, aynı izin ve kimliği gizli ankette aynı eşik (eşik altında 409).
        group.MapGet("/surveys/{id:guid}/results/export", async (Guid id, ISurveyService surveys, CancellationToken ct) =>
        {
            var result = await surveys.ResultsAsync(id, ct);
            if (!result.IsSuccess)
            {
                return RecordProblems.ToProblem(result.Error!);
            }

            return result.Value!.HiddenReason is { } hidden
                ? Results.Problem(statusCode: StatusCodes.Status409Conflict, title: hidden)
                : Results.File(SurveyResultsCsv.Render(result.Value), "text/csv; charset=utf-8",
                    FormattableString.Invariant($"anket-sonuclari-{DateTime.UtcNow:yyyy-MM-dd}.csv"));
        });

        // Departmanlar Core'dan (ADR-0042 bölüm 22): seçici için ağaç; eski İK departman değerlerinin adla eşlenmesi (önizleme + uygulama).
        group.MapGet("/business-units", async (IDepartmentMapping mapping, CancellationToken ct) =>
        {
            var result = await mapping.UnitsAsync(ct);
            return result.IsSuccess
                ? Results.Ok(result.Value!.Select(u => new HrBusinessUnitDto(u.Id, u.ParentId, u.Name, u.PathNames, u.Depth, u.IsActive)).ToList())
                : RecordProblems.ToProblem(result.Error!);
        });

        group.MapGet("/department-mapping", async (IDepartmentMapping mapping, CancellationToken ct) =>
        {
            var result = await mapping.PreviewAsync(ct);
            return result.IsSuccess
                ? Results.Ok(result.Value!.Select(r => new DepartmentMappingRowDto(
                    r.DepartmentKey, r.Label, r.BusinessUnitId, r.BusinessUnitName, r.EmployeeCount, r.AnnouncementCount, r.SurveyCount)).ToList())
                : RecordProblems.ToProblem(result.Error!);
        });

        group.MapPost("/department-mapping", async (IDepartmentMapping mapping, CancellationToken ct) =>
        {
            var result = await mapping.ApplyAsync(ct);
            return result.IsSuccess ? Results.Ok(new DepartmentMappingResultDto(result.Value)) : RecordProblems.ToProblem(result.Error!);
        });
    }

    /// <summary>Rehberde bir sayfada ya da tek istekte çözülebilecek en çok çalışan.</summary>
    private const int MaxDirectoryPageSize = 200;

    /// <summary>Organizasyon şemasında en çok bu kadar çalışan çizilir.</summary>
    private const int MaxOrgChartEmployees = 2000;

    /// <summary>
    /// Rehber ve organizasyon şeması (ADR-0082). Okuma boru hattından geçer (tenant, lisans, izin, gizli alan) ama sorumlu kapsamı uygulanmaz;
    /// bunun karşılığında yanıt <see cref="HrDirectoryEntryDto"/> ile dar tutulur ve arama sicil numarasıyla eşleşmez.
    /// </summary>
    private static void MapDirectory(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/directory", async (
            string? search, Guid? businessUnitId, Guid[]? ids, int? page, int? pageSize, bool? includeFormer,
            IRecordPipeline pipeline, ICurrentAccess access, CancellationToken ct) =>
        {
            // Ayrılanların listesi ve iletişim bilgisi yalnızca kartı yazan ya da bordroyu gören içindir (bordro çalışan seçimi).
            var seesFormer = await access.HasPermissionAsync(HrModule.Permissions.EmployeesWrite, ct)
                || await access.HasPermissionAsync(HrModule.Permissions.PayrollView, ct);
            var filters = new Dictionary<string, string>();
            if (ids is { Length: > 0 })
            {
                // Kimlikle çözümleme (yönetici adı, bordro satırı) ayrılmış çalışanı da verir.
                filters["ids"] = string.Join(',', ids);
            }
            else if (includeFormer != true || !seesFormer)
            {
                filters["current"] = "true";
            }

            if (businessUnitId is { } unit)
            {
                filters["businessUnitId"] = unit.ToString();
            }

            // Kimlikle çözümlemede arama uygulanmaz: ayrılanın boş dönen e-posta ve telefonu aramayla sınanamasın.
            if (ids is not { Length: > 0 } && search?.Trim() is { Length: > 0 } term)
            {
                filters["q"] = term[..Math.Min(term.Length, RecordQuery.MaxSearchLength)];
            }

            var result = await pipeline.QueryAsync(new RecordQuery(HrModule.Entities.Employee, page ?? 1,
                Math.Clamp(pageSize ?? 50, 1, MaxDirectoryPageSize), Filters: filters)
            {
                IgnoreOwnerScope = true,
            }, ct);
            return result.IsSuccess
                ? Results.Ok(new HrDirectoryPageDto([.. result.Value!.Items.Select(i => Entry(i, seesFormer))], result.Value.Page, result.Value.PageSize, result.Value.TotalCount))
                : RecordProblems.ToProblem(result.Error!);
        })
            .WithTags("İnsan Kaynakları")
            .RequirePermission(HrModule.Permissions.EmployeesRead);

        routes.MapGet("/org-chart", async (IRecordPipeline pipeline, CancellationToken ct) =>
        {
            var items = new List<HrDirectoryEntryDto>();
            var total = 0;
            for (var page = 1; items.Count < MaxOrgChartEmployees; page++)
            {
                var result = await pipeline.QueryAsync(new RecordQuery(HrModule.Entities.Employee, page, RecordQuery.MaxBulkPageSize,
                    Filters: new Dictionary<string, string> { ["current"] = "true" })
                {
                    Bulk = true,
                    IgnoreOwnerScope = true,
                }, ct);
                if (!result.IsSuccess)
                {
                    return RecordProblems.ToProblem(result.Error!);
                }

                total = result.Value!.TotalCount;
                items.AddRange(result.Value.Items.Select(i => Entry(i, formerContact: false)));
                if (result.Value.Items.Count == 0 || items.Count >= total)
                {
                    break;
                }
            }

            return Results.Ok(new HrOrgChartDto(items, total > items.Count));
        })
            .WithTags("İnsan Kaynakları")
            .RequirePermission(HrModule.Permissions.EmployeesRead);
    }

    // Boru hattının gizlediği alan değerlerde bulunmaz; rehberde de boş kalır. Ayrılan çalışanın e-posta ve telefonu yalnız yetkiliye verilir
    // (durum okunamıyorsa ayrılmış sayılır).
    private static HrDirectoryEntryDto Entry(RecordData record, bool formerContact)
    {
        string? Text(string field) =>
            record.Values[field] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;
        Guid? Key(string field) => Guid.TryParse(Text(field), out var id) ? id : null;
        var contact = formerContact || Text("status") is Employee.Statuses.Active or Employee.Statuses.OnLeave;
        return new HrDirectoryEntryDto(
            record.Id, Text("fullName") ?? string.Empty, Text("jobTitle"), Key("businessUnitId"), Text("businessUnitName"), Key("managerEmployeeId"),
            contact ? Text("email") : null, contact ? Text("phone") : null, Text("status") == Employee.Statuses.OnLeave);
    }

    private static IResult Actions(RecordResult<IReadOnlyList<LeaveActionState>> result) =>
        result.IsSuccess
            ? Results.Ok(result.Value!.Select(a => new HrActionDto(a.Action, a.Label, a.Allowed, a.Message, a.RequiresReason, a.Destructive)).ToList())
            : RecordProblems.ToProblem(result.Error!);

    private static IResult Record(RecordResult<RecordData> result) =>
        result.IsSuccess
            ? Results.Ok(new RecordResponse(result.Value!.EntityKey, result.Value.Id, result.Value.Version, result.Value.Values))
            : RecordProblems.ToProblem(result.Error!);
}
