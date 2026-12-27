using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Credentials;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Modules;
using Modulix.Modules.Hr.Domain;
using Modulix.Modules.Hr.Records;
using Modulix.Shared.Credentials;
using Modulix.Shared.Hr;

namespace Modulix.Modules.Hr.Tests;

/// <summary>
/// ADR-0042 dilim 1: İK modülü Core ve başka modül olmadan, yalnızca sözleşmeyle kaydolur; özlük alanları hassastır; varsayılan form
/// sekmelidir; T.C. kimlik no ve IBAN denetimi doğrudur; arayüzün kullandığı anahtarlar sunucudaki modülle aynıdır (veritabanı gerektirmez).
/// </summary>
public class HrModuleTests
{
    private static readonly IModule Module = new HrModule();

    [Fact]
    public void Catalog_with_only_core_and_hr_registers_the_module_and_its_employee_rules()
    {
        var catalog = ModuleCatalog.Create(new HrModule());

        Assert.Equal(["core", "hr"], catalog.Modules.Select(m => m.Key));
        var employee = catalog.FindAutomationEntity(HrModule.Entities.Employee)!.Value;
        Assert.Equal(HrModule.ModuleKey, employee.ModuleKey);
        Assert.Equal(HrModule.Permissions.EmployeesRead, employee.Entity.ReadPermission);
        Assert.Equal(Employee.Statuses.All, catalog.FindAutomationField("hr.employee.status")!.Options.Select(o => o.Key));
        Assert.Equal(AutomationFieldType.Date, catalog.FindAutomationField("hr.employee.hireDate")!.Type);
    }

    [Fact]
    public void Permissions_and_role_templates_belong_to_the_module_and_staff_cannot_see_personal_data()
    {
        var own = Module.Permissions.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);

        Assert.All(own, key => Assert.StartsWith(HrModule.ModuleKey + ".", key, StringComparison.Ordinal));
        Assert.All(Module.RoleTemplates, template =>
        {
            Assert.StartsWith(HrModule.ModuleKey + ".", template.Key, StringComparison.Ordinal);
            Assert.All(template.Permissions, permission => Assert.Contains(permission, own));
        });

        var staff = Assert.Single(Module.RoleTemplates, t => t.Key == "hr.staff");
        Assert.Contains(HrModule.Permissions.EmployeesRead, staff.Permissions);
        Assert.DoesNotContain(HrModule.Permissions.EmployeesPersonal, staff.Permissions);
        Assert.DoesNotContain(HrModule.Permissions.EmployeesWrite, staff.Permissions);
    }

    [Fact]
    public void Personal_fields_are_sensitive_and_audited_with_their_own_permission()
    {
        var sensitive = Assert.Single(Module.SensitiveFields, s => s.EntityKey == HrModule.Entities.Employee);
        Assert.Equal(HrModule.Permissions.EmployeesPersonal, sensitive.Permission);
        Assert.Equal(HrModule.PersonalFields, sensitive.Fields);
        Assert.Contains("nationalId", sensitive.Fields);
        Assert.Contains("iban", sensitive.Fields);

        var audited = Assert.Single(Module.AuditedEntities, a => a.EntityKey == HrModule.Entities.Employee);
        Assert.All(sensitive.Fields, field => Assert.True(audited.Fields.ContainsKey(field), field));
    }

    [Fact]
    public void Default_form_has_several_tabs_keeps_identity_first_and_groups_personal_data_on_its_own_tab()
    {
        Assert.Equal(
            [
                HrModule.Entities.Employee, HrModule.Entities.LeaveRequest, HrModule.Entities.LeaveBalance, HrModule.Entities.ExpenseClaim,
                HrModule.Entities.ExpenseLine, HrModule.Entities.Asset, HrModule.Entities.AssetAssignment, HrModule.Entities.ChecklistTemplate,
                HrModule.Entities.ChecklistTemplateItem, HrModule.Entities.Announcement, HrModule.Entities.Survey, HrModule.Entities.SurveyQuestion,
                HrModule.Entities.BlogPost, HrModule.Entities.PhotoAlbum,
            ],
            HrForms.All.Select(f => f.EntityKey));
        foreach (var definition in HrForms.All)
        {
            Assert.True(definition.Tabs.Count >= 2, definition.EntityKey);
            Assert.Equal("genel", definition.Tabs[0].Key);
            Assert.All(definition.Tabs, tab => Assert.Contains(definition.Sections, s => s.Tab == tab.Key));
            Assert.Contains(definition.Sections, s => s.Key == FormDefinition.ExtrasSection);
            var firstTab = definition.Sections.Where(s => s.Tab == definition.Tabs[0].Key).Select(s => s.Key).ToHashSet();
            Assert.All(definition.Fields.Where(f => f is { Required: true, Fixed: true }), f => Assert.Contains(f.Section, firstTab));
            Assert.All(definition.Fields, f => Assert.Contains(f.Span, FormSpans.Allowed));
            Assert.Contains(definition.EntityKey, Module.CustomizableEntities.Select(c => c.EntityKey));
        }

        var form = HrForms.All[0];

        // Özlük alanları ayrı sekmede: izni olmayan kullanıcıda bu sekme boş kalır, diğerleri etkilenmez.
        var personalSections = form.Fields.Where(f => HrModule.PersonalFields.Contains(f.Key)).Select(f => f.Section).ToHashSet();
        Assert.Equal(HrModule.PersonalFields.Count, form.Fields.Count(f => HrModule.PersonalFields.Contains(f.Key)));
        Assert.All(form.Sections.Where(s => personalSections.Contains(s.Key)), s => Assert.Equal("ozluk", s.Tab));
    }

    [Fact]
    public void Lookups_point_at_people_employees_or_members_and_employees_are_credential_owners()
    {
        Assert.All(Module.Lookups, lookup => Assert.StartsWith(HrModule.ModuleKey + ".", lookup.Key, StringComparison.Ordinal));
        Assert.Equal(SharedEntities.Person, Module.Lookups.Single(l => l.Key == HrLookupDefinitions.EmployeePerson).TargetEntityKey);
        Assert.Equal(HrModule.Entities.Employee, Module.Lookups.Single(l => l.Key == HrLookupDefinitions.EmployeeManager).TargetEntityKey);
        Assert.Equal(HrModule.Entities.Employee, Module.Lookups.Single(l => l.Key == HrLookupDefinitions.LeaveRequestEmployee).TargetEntityKey);
        Assert.Equal(HrModule.Entities.Employee, Module.Lookups.Single(l => l.Key == HrLookupDefinitions.LeaveBalanceEmployee).TargetEntityKey);
        Assert.True(Module.Lookups.Single(l => l.Key == HrLookupDefinitions.EmployeeUser).IsMember);
        Assert.Equal(["personId"], Module.SharedRecordReferences.Select(r => r.Field));

        var owner = Assert.Single(Module.CredentialOwners);
        Assert.Equal(CredentialCategories.Employee, owner.Category);
        Assert.Equal(HrModule.Permissions.EmployeesRead, owner.ReadPermission);
        Assert.Contains(CredentialCategories.Employee, CredentialCategories.All);
    }

    [Fact]
    public void Department_list_has_a_value_for_every_default_and_no_categories()
    {
        var list = Assert.Single(Module.ChoiceLists, l => l.Key == HrModule.Lists.Department);
        Assert.False(list.Required);
        Assert.Empty(list.Categories);
        Assert.NotEmpty(list.Values);
    }

    [Fact]
    public void Leave_types_are_categorised_and_only_the_annual_category_is_the_default()
    {
        var list = Assert.Single(Module.ChoiceLists, l => l.Key == HrModule.Lists.LeaveType);
        Assert.Equal(
            [HrModule.LeaveCategories.Annual, HrModule.LeaveCategories.Excuse, HrModule.LeaveCategories.Sick, HrModule.LeaveCategories.Unpaid],
            list.Categories.Select(c => c.Key));
        Assert.All(list.Values, v => Assert.Contains(v.Category, list.Categories.Select(c => c.Key)));
        Assert.All(list.Categories, c => Assert.Contains(list.Values, v => v.Category == c.Key)); // her kategoride en az bir değer
        Assert.Equal(HrModule.LeaveCategories.Annual, list.Values.Single(v => v.Key == list.Default).Category);
    }

    [Fact]
    public void Expense_types_are_categorised_and_finance_only_pays()
    {
        var list = Assert.Single(Module.ChoiceLists, l => l.Key == HrModule.Lists.ExpenseType);
        Assert.Equal(
            [HrModule.ExpenseCategories.Transport, HrModule.ExpenseCategories.Accommodation, HrModule.ExpenseCategories.Meal, HrModule.ExpenseCategories.Other],
            list.Categories.Select(c => c.Key));
        Assert.All(list.Categories, c => Assert.Contains(list.Values, v => v.Category == c.Key));
        Assert.Contains(list.Values, v => v.Key == list.Default);

        var finance = Module.RoleTemplates.Single(t => t.Key == "hr.finance");
        Assert.Contains(HrModule.Permissions.ExpensesPay, finance.Permissions);
        Assert.DoesNotContain(HrModule.Permissions.ExpensesApprove, finance.Permissions);
        Assert.Equal(Core.Contracts.Authorization.RecordScope.All, finance.Scope);
        Assert.Contains(HrModule.Permissions.ExpensesRequest, Module.RoleTemplates.Single(t => t.Key == "hr.staff").Permissions);
        Assert.Contains(HrModule.Permissions.ExpensesApprove, Module.RoleTemplates.Single(t => t.Key == "hr.manager").Permissions);
        Assert.DoesNotContain(HrModule.Permissions.ExpensesPay, Module.RoleTemplates.Single(t => t.Key == "hr.specialist").Permissions);
        Assert.Equal(HrModule.Entities.Employee, Module.Lookups.Single(l => l.Key == HrLookupDefinitions.ExpenseClaimEmployee).TargetEntityKey);
    }

    [Fact]
    public void Asset_categories_exist_staff_only_read_and_the_asset_lookup_lists_stock()
    {
        var list = Assert.Single(Module.ChoiceLists, l => l.Key == HrModule.Lists.AssetCategory);
        Assert.Equal(
            [HrModule.AssetCategories.It, HrModule.AssetCategories.Access, HrModule.AssetCategories.Furniture, HrModule.AssetCategories.Equipment],
            list.Categories.Select(c => c.Key));
        Assert.All(list.Categories, c => Assert.Contains(list.Values, v => v.Category == c.Key));
        Assert.Contains(list.Values, v => v.Key == list.Default);

        var staff = Module.RoleTemplates.Single(t => t.Key == "hr.staff");
        Assert.Contains(HrModule.Permissions.AssetsRead, staff.Permissions);
        Assert.DoesNotContain(HrModule.Permissions.AssetsManage, staff.Permissions);
        var keeper = Module.RoleTemplates.Single(t => t.Key == "hr.asset-keeper");
        Assert.Contains(HrModule.Permissions.AssetsManage, keeper.Permissions);
        Assert.DoesNotContain(HrModule.Permissions.EmployeesPersonal, keeper.Permissions);

        var asset = Module.Lookups.Single(l => l.Key == HrLookupDefinitions.AssignmentAsset);
        Assert.Equal((HrModule.Entities.Asset, "status", Asset.Statuses.InStock), (asset.TargetEntityKey, asset.FixedFilterName, asset.FixedFilterValue));
        Assert.Equal(Asset.Statuses.All.Except([Asset.Statuses.Assigned]), Asset.Statuses.Manual);
    }

    [Fact]
    public void Blog_and_gallery_are_read_by_staff_and_managed_by_the_specialist()
    {
        foreach (var template in new[] { "hr.staff", "hr.manager" })
        {
            var permissions = Module.RoleTemplates.Single(t => t.Key == template).Permissions;
            Assert.Contains(HrModule.Permissions.BlogRead, permissions);
            Assert.Contains(HrModule.Permissions.BlogWrite, permissions); // kendi yazısını yazar ve onaya gönderir (bölüm 27)
            Assert.Contains(HrModule.Permissions.GalleryRead, permissions);
            Assert.DoesNotContain(HrModule.Permissions.BlogManage, permissions);
            Assert.DoesNotContain(HrModule.Permissions.GalleryManage, permissions);
        }

        var specialist = Module.RoleTemplates.Single(t => t.Key == "hr.specialist").Permissions;
        Assert.Contains(HrModule.Permissions.BlogManage, specialist);
        Assert.Contains(HrModule.Permissions.BlogWrite, specialist); // yöneten yazmak için yazma iznini de taşır
        Assert.Contains(HrModule.Permissions.GalleryManage, specialist);
        Assert.Equal(HrModule.Permissions.GalleryRead, Assert.Single(Module.AuditedEntities, a => a.EntityKey == HrModule.Entities.PhotoAlbum).ReadPermission);
    }

    [Fact]
    public void Survey_permissions_go_to_staff_as_respond_and_answer_values_are_audited_under_a_permission_in_no_template()
    {
        Assert.Contains(HrModule.Permissions.SurveysRespond, Module.RoleTemplates.Single(t => t.Key == "hr.staff").Permissions);
        Assert.Contains(HrModule.Permissions.SurveysRespond, Module.RoleTemplates.Single(t => t.Key == "hr.manager").Permissions);
        Assert.Contains(HrModule.Permissions.SurveysManage, Module.RoleTemplates.Single(t => t.Key == "hr.specialist").Permissions);
        Assert.All(Module.RoleTemplates, t => Assert.DoesNotContain(HrModule.Permissions.SurveysAnswers, t.Permissions));

        var answers = Assert.Single(Module.AuditedEntities, a => a.EntityKey == HrModule.Entities.SurveyAnswer);
        Assert.Equal(HrModule.Permissions.SurveysAnswers, answers.ReadPermission);
        Assert.DoesNotContain(Module.SensitiveFields, s => s.EntityKey == HrModule.Entities.SurveyAnswer); // yanıtlayan yazabilsin

        var question = new SurveyQuestion { Options = " Evet \n\nHayır\n" };
        Assert.Equal(["Evet", "Hayır"], question.OptionList());
        Assert.Empty(new SurveyQuestion().OptionList());
        Assert.True(new SurveyQuestion().IsRequired);
        Assert.Equal(Survey.Statuses.Draft, new Survey().Status);
    }

    [Fact]
    public void Checklist_permissions_go_to_staff_as_read_and_to_the_specialist_as_manage_and_progress_follows_tasks()
    {
        Assert.Contains(HrModule.Permissions.ChecklistsRead, Module.RoleTemplates.Single(t => t.Key == "hr.staff").Permissions);
        Assert.DoesNotContain(HrModule.Permissions.ChecklistsManage, Module.RoleTemplates.Single(t => t.Key == "hr.manager").Permissions);
        Assert.Contains(HrModule.Permissions.ChecklistsManage, Module.RoleTemplates.Single(t => t.Key == "hr.specialist").Permissions);
        var template = Module.Lookups.Single(l => l.Key == HrLookupDefinitions.ChecklistTemplate);
        Assert.Equal((HrModule.Entities.ChecklistTemplate, "isActive", "true"), (template.TargetEntityKey, template.FixedFilterName, template.FixedFilterValue));

        // İlerleme: bütün görevler kapanınca tamamlanır, biri yeniden açılınca açılır; iptal edilmiş süreç durumunu korur.
        var checklist = new EmployeeChecklist();
        checklist.SetProgress(3, 2);
        Assert.Equal((EmployeeChecklist.Statuses.Open, (DateTimeOffset?)null), (checklist.Status, checklist.CompletedAt));
        checklist.SetProgress(3, 3);
        Assert.Equal(EmployeeChecklist.Statuses.Completed, checklist.Status);
        Assert.NotNull(checklist.CompletedAt);
        checklist.SetProgress(3, 2);
        Assert.Equal(EmployeeChecklist.Statuses.Open, checklist.Status);
        checklist.Status = EmployeeChecklist.Statuses.Cancelled;
        checklist.SetProgress(3, 3);
        Assert.Equal(EmployeeChecklist.Statuses.Cancelled, checklist.Status);
    }

    [Fact]
    public void Staff_and_managers_see_their_own_records_and_only_the_specialist_manages_leave()
    {
        var staff = Module.RoleTemplates.Single(t => t.Key == "hr.staff");
        var manager = Module.RoleTemplates.Single(t => t.Key == "hr.manager");
        var specialist = Module.RoleTemplates.Single(t => t.Key == "hr.specialist");

        Assert.Equal(Core.Contracts.Authorization.RecordScope.Own, staff.Scope);
        Assert.Equal(Core.Contracts.Authorization.RecordScope.Own, manager.Scope);
        Assert.Contains(HrModule.Permissions.LeavesRequest, staff.Permissions);
        Assert.DoesNotContain(HrModule.Permissions.LeavesApprove, staff.Permissions);
        Assert.Contains(HrModule.Permissions.LeavesApprove, manager.Permissions);
        Assert.DoesNotContain(HrModule.Permissions.LeavesManage, manager.Permissions);
        Assert.Contains(HrModule.Permissions.LeavesManage, specialist.Permissions);
    }

    [Theory]
    [InlineData("2026-11-16", "2026-11-20", false, 5)] // pazartesi–cuma
    [InlineData("2026-11-13", "2026-11-16", false, 2)] // cuma–pazartesi: hafta sonu düşülür
    [InlineData("2026-11-14", "2026-11-15", false, 0)] // yalnızca hafta sonu
    [InlineData("2026-11-17", "2026-11-17", true, 0.5)] // yarım gün
    [InlineData("2026-10-28", "2026-10-30", false, 1.5)] // 28 yarım gün tatil, 29 tam gün tatil, 30 iş günü
    [InlineData("2026-10-29", "2026-10-29", true, 0)] // tatil gününde yarım gün sayılmaz
    [InlineData("2026-11-20", "2026-11-16", false, 0)] // ters aralık
    public void Leave_days_skip_weekends_and_holidays(string start, string end, bool halfDay, double expected)
    {
        var holidays = new Dictionary<DateOnly, bool> { [new DateOnly(2026, 10, 28)] = true, [new DateOnly(2026, 10, 29)] = false };

        Assert.Equal((decimal)expected, LeaveCalendar.WorkingDays(DateOnly.Parse(start), DateOnly.Parse(end), halfDay, holidays));
    }

    [Theory]
    // 2026-11-16 Pazartesi … 2026-11-22 Pazar (ADR-0049 dilim 6c: çalışma günleri firma ayarıdır).
    [InlineData("mon-fri", "2026-11-16", "2026-11-22", false, 5)]
    [InlineData("mon-sat", "2026-11-16", "2026-11-22", false, 6)]
    [InlineData("mon-fri-sat-half", "2026-11-16", "2026-11-22", false, 5.5)]
    [InlineData("mon-fri-sat-half", "2026-11-21", "2026-11-21", true, 0.5)] // yarım Cumartesi yarım gün talebi
    [InlineData("sun-thu", "2026-11-16", "2026-11-22", false, 5)]
    [InlineData("sun-thu", "2026-11-20", "2026-11-21", false, 0)] // Cuma–Cumartesi hafta sonu
    public void Leave_days_follow_the_company_work_week(string days, string start, string end, bool halfDay, double expected)
    {
        var worths = LeaveCalendar.DayWorths(Modulix.Core.Contracts.Calendar.WorkWeek.Weekly(days, "09:00-18:00"));

        Assert.Equal((decimal)expected, LeaveCalendar.WorkingDays(DateOnly.Parse(start), DateOnly.Parse(end), halfDay, new Dictionary<DateOnly, bool>(), worths));
    }

    [Fact]
    public void A_holiday_on_a_half_working_saturday_removes_it_and_a_half_holiday_keeps_at_most_half()
    {
        var worths = LeaveCalendar.DayWorths(Modulix.Core.Contracts.Calendar.WorkWeek.Weekly("mon-fri-sat-half", "09:00-18:00"));
        var saturday = new DateOnly(2026, 11, 21);

        Assert.Equal(0m, LeaveCalendar.WorkingDays(saturday, saturday, false, new Dictionary<DateOnly, bool> { [saturday] = false }, worths));
        Assert.Equal(0.5m, LeaveCalendar.WorkingDays(saturday, saturday, false, new Dictionary<DateOnly, bool> { [saturday] = true }, worths));
    }

    [Theory]
    [InlineData("10000000146", true)]
    [InlineData("12345678950", true)]
    [InlineData("10000000147", false)] // son hane yanlış
    [InlineData("01234567890", false)] // ilk hane 0 olamaz
    [InlineData("1000000014", false)] // 10 hane
    [InlineData("1000000014A", false)]
    public void National_id_check_digits_are_validated(string value, bool valid) =>
        Assert.Equal(valid, EmployeeRecordStore.IsValidNationalId(value));

    [Theory]
    [InlineData("TR330006100519786457841326", true)]
    [InlineData("TR330006100519786457841327", false)] // denetim tutmuyor
    [InlineData("DE89370400440532013000", false)] // Türkiye dışı
    [InlineData("TR33000610051978645784132", false)] // 25 karakter
    public void Iban_is_validated_with_mod_97(string value, bool valid) =>
        Assert.Equal(valid, EmployeeRecordStore.IsValidIban(value));

    [Fact]
    public void Client_access_constants_match_the_server_module()
    {
        Assert.Equal(HrModule.ModuleKey, HrAccess.ModuleKey);
        Assert.Equal(HrModule.Permissions.EmployeesRead, HrAccess.EmployeesRead);
        Assert.Equal(HrModule.Permissions.EmployeesWrite, HrAccess.EmployeesWrite);
        Assert.Equal(HrModule.Permissions.EmployeesPersonal, HrAccess.EmployeesPersonal);
        Assert.Equal(HrModule.Entities.Employee, HrAccess.EmployeeEntityKey);
        Assert.Equal(HrModule.Lists.Department, HrAccess.DepartmentList);
        Assert.Equal(HrLookupDefinitions.EmployeePerson, HrAccess.EmployeePersonLookup);
        Assert.Equal(HrLookupDefinitions.EmployeeManager, HrAccess.EmployeeManagerLookup);
        Assert.Equal(HrLookupDefinitions.EmployeeUser, HrAccess.EmployeeUserLookup);
        Assert.Equal(Employee.Statuses.All, HrAccess.Statuses.Select(s => s.Key));
        Assert.Equal(Employee.EmploymentTypes.All, HrAccess.EmploymentTypes.Select(s => s.Key));
        Assert.Equal(Employee.Statuses.Terminated, HrAccess.Terminated);
        Assert.Equal(HrModule.PersonalFields, HrAccess.PersonalFields);
        Assert.Equal(CredentialCategories.Employee, CredentialAccess.Employee);
        Assert.Equal(HrModule.Permissions.LeavesRead, HrAccess.LeavesRead);
        Assert.Equal(HrModule.Permissions.LeavesRequest, HrAccess.LeavesRequest);
        Assert.Equal(HrModule.Permissions.LeavesApprove, HrAccess.LeavesApprove);
        Assert.Equal(HrModule.Permissions.LeavesManage, HrAccess.LeavesManage);
        Assert.Equal(HrModule.Entities.LeaveRequest, HrAccess.LeaveRequestEntityKey);
        Assert.Equal(HrModule.Entities.LeaveBalance, HrAccess.LeaveBalanceEntityKey);
        Assert.Equal(HrModule.Lists.LeaveType, HrAccess.LeaveTypeList);
        Assert.Equal(HrLookupDefinitions.LeaveRequestEmployee, HrAccess.LeaveRequestEmployeeLookup);
        Assert.Equal(HrLookupDefinitions.LeaveBalanceEmployee, HrAccess.LeaveBalanceEmployeeLookup);
        Assert.Equal(HrModule.LeaveCategories.Annual, HrAccess.AnnualCategory);
        Assert.Equal(LeaveRequest.Statuses.All, HrAccess.LeaveStatuses.Select(s => s.Key));
        Assert.Equal(HrModule.Permissions.ExpensesRead, HrAccess.ExpensesRead);
        Assert.Equal(HrModule.Permissions.ExpensesRequest, HrAccess.ExpensesRequest);
        Assert.Equal(HrModule.Permissions.ExpensesApprove, HrAccess.ExpensesApprove);
        Assert.Equal(HrModule.Permissions.ExpensesManage, HrAccess.ExpensesManage);
        Assert.Equal(HrModule.Permissions.ExpensesPay, HrAccess.ExpensesPay);
        Assert.Equal(HrModule.Entities.ExpenseClaim, HrAccess.ExpenseClaimEntityKey);
        Assert.Equal(HrModule.Entities.ExpenseLine, HrAccess.ExpenseLineEntityKey);
        Assert.Equal(HrModule.Lists.ExpenseType, HrAccess.ExpenseTypeList);
        Assert.Equal(HrLookupDefinitions.ExpenseClaimEmployee, HrAccess.ExpenseClaimEmployeeLookup);
        Assert.Equal(ExpenseClaim.Statuses.All, HrAccess.ExpenseStatuses.Select(s => s.Key));
        Assert.Equal(HrModule.Permissions.AssetsRead, HrAccess.AssetsRead);
        Assert.Equal(HrModule.Permissions.AssetsManage, HrAccess.AssetsManage);
        Assert.Equal(HrModule.Entities.Asset, HrAccess.AssetEntityKey);
        Assert.Equal(HrModule.Entities.AssetAssignment, HrAccess.AssetAssignmentEntityKey);
        Assert.Equal(HrModule.Lists.AssetCategory, HrAccess.AssetCategoryList);
        Assert.Equal(HrLookupDefinitions.AssignmentEmployee, HrAccess.AssignmentEmployeeLookup);
        Assert.Equal(HrLookupDefinitions.AssignmentAsset, HrAccess.AssignmentAssetLookup);
        Assert.Equal(Asset.Statuses.All, HrAccess.AssetStatuses.Select(s => s.Key));
        Assert.Equal(AssetAssignment.Statuses.All, HrAccess.AssignmentStatuses.Select(s => s.Key));
        Assert.Equal(HrModule.Permissions.ChecklistsRead, HrAccess.ChecklistsRead);
        Assert.Equal(HrModule.Permissions.ChecklistsManage, HrAccess.ChecklistsManage);
        Assert.Equal(HrModule.Entities.ChecklistTemplate, HrAccess.ChecklistTemplateEntityKey);
        Assert.Equal(HrModule.Entities.ChecklistTemplateItem, HrAccess.ChecklistTemplateItemEntityKey);
        Assert.Equal(HrModule.Entities.EmployeeChecklist, HrAccess.EmployeeChecklistEntityKey);
        Assert.Equal(HrModule.Entities.ChecklistTask, HrAccess.ChecklistTaskEntityKey);
        Assert.Equal(HrModule.Permissions.AnnouncementsRead, HrAccess.AnnouncementsRead);
        Assert.Equal(HrModule.Permissions.AnnouncementsManage, HrAccess.AnnouncementsManage);
        Assert.Equal(HrModule.Entities.Announcement, HrAccess.AnnouncementEntityKey);
        Assert.Equal(HrModule.Entities.AnnouncementRead, HrAccess.AnnouncementReadEntityKey);
        Assert.Equal(HrModule.Permissions.SurveysRespond, HrAccess.SurveysRespond);
        Assert.Equal(HrModule.Permissions.SurveysManage, HrAccess.SurveysManage);
        Assert.Equal(HrModule.Entities.Survey, HrAccess.SurveyEntityKey);
        Assert.Equal(HrModule.Entities.SurveyQuestion, HrAccess.SurveyQuestionEntityKey);
        Assert.Equal(HrModule.Entities.SurveyResponse, HrAccess.SurveyResponseEntityKey);
        Assert.Equal([.. Survey.Statuses.All], HrAccess.SurveyStatuses.Select(s => s.Key));
        Assert.Equal([.. SurveyQuestion.Types.All], HrAccess.QuestionTypes.Select(s => s.Key));
        Assert.Equal(HrModule.Permissions.BlogRead, HrAccess.BlogRead);
        Assert.Equal(HrModule.Permissions.BlogManage, HrAccess.BlogManage);
        Assert.Equal(HrModule.Permissions.BlogWrite, HrAccess.BlogWrite);
        Assert.Equal(BlogPost.Statuses.All.Count, BlogPost.Statuses.All.Select(status => HrAccess.BlogStatus(status).Label).Distinct().Count());
        Assert.Equal([BlogPost.Statuses.Draft, BlogPost.Statuses.Returned], BlogPost.Statuses.All.Where(HrAccess.BlogEditableByAuthor));
        Assert.Equal(HrModule.Permissions.GalleryRead, HrAccess.GalleryRead);
        Assert.Equal(HrModule.Permissions.GalleryManage, HrAccess.GalleryManage);
        Assert.Equal(HrModule.Entities.BlogPost, HrAccess.BlogPostEntityKey);
        Assert.Equal(HrModule.Entities.PhotoAlbum, HrAccess.PhotoAlbumEntityKey);
        Assert.Equal(HrLookupDefinitions.ChecklistEmployee, HrAccess.ChecklistEmployeeLookup);
        Assert.Equal(HrLookupDefinitions.ChecklistTemplate, HrAccess.ChecklistTemplateLookup);
        Assert.Equal(Checklists.Kinds.All, HrAccess.ChecklistKinds.Select(s => s.Key));
        Assert.Equal(Checklists.Responsibles.All, HrAccess.ChecklistResponsibles.Select(s => s.Key));
        Assert.Equal(Checklists.TaskTypes.All, HrAccess.ChecklistTaskTypes.Select(s => s.Key));
        Assert.Equal(EmployeeChecklist.Statuses.All, HrAccess.ChecklistStatuses.Select(s => s.Key));
        Assert.Equal(ChecklistTask.Statuses.All, HrAccess.TaskStatuses.Select(s => s.Key));
    }
}
