using System.Text.Json;
using System.Text.Json.Nodes;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Otomasyon kural düzenleyicisinin (ADR-0027, Dilim 5c) model sınıfları: sunucu JSON'unu okur, yazar, bilmediğini silmez.</summary>
public class AutomationEditorModelTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private const string InactivityRule = """
        {
          "trigger": { "type": "inactivity", "relation": "crm.lead.activities", "days": 7 },
          "actions": [
            { "id": "followup", "action": "crm.follow-up.create",
              "parameters": { "subject": "Yeniden iletişime geçin", "dueInDays": 1 } }
          ]
        }
        """;

    [Fact]
    public void A_simple_rule_round_trips_without_losing_anything()
    {
        var definition = EditorDefinition.Parse(Json(InactivityRule));

        Assert.Equal(EditorTrigger.Inactivity, definition.Trigger.Type);
        Assert.Equal("crm.lead.activities", definition.Trigger.Relation);
        Assert.Equal(7, definition.Trigger.Days);
        Assert.Empty(definition.Condition.Leaves);

        var built = definition.Build();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(InactivityRule), built));
        Assert.Null(built["condition"]);
    }

    /// <summary>Düzenleme penceresi kopya üzerinde çalışır: "İptal" özgün tanıma döner, kopyadaki değişiklik ona sızmaz.</summary>
    [Fact]
    public void A_clone_is_equal_but_independent()
    {
        var definition = EditorDefinition.Parse(Json(Full));
        var clone = definition.Clone();
        Assert.True(JsonNode.DeepEquals(definition.Build(), clone.Build()));

        clone.InsertAction(0);
        clone.Actions[1].SetValue("subject", "Text", "Değişti");
        clone.Condition.Leaves.Clear();
        clone.Trigger.Fields.Clear();

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Full), definition.Build()));
    }

    /// <summary>Core.Tests'teki <c>AutomationEditorJsonShapeTests.Full</c> ile aynı metin: sunucunun tipli modeline çözüldüğü orada sabitlenir.</summary>
    private const string Full =
        """{"trigger":{"type":"fieldChanged","fields":["crm.opportunity.status"]},"condition":{"type":"group","logic":"or","items":[{"type":"leaf","field":"crm.opportunity.status","operator":"changedTo","values":["Won"],"source":"old"},{"type":"leaf","field":"crm.opportunity.amount","operator":"gt","values":["1000"],"currency":"TRY"}]},"actions":[{"id":"adim1","action":"crm.follow-up.create","parameters":{"subject":"Ara","dueInDays":2}}]}""";

    [Fact]
    public void A_rule_built_from_scratch_writes_exactly_the_shape_the_server_model_reads()
    {
        var definition = new EditorDefinition();
        definition.Trigger.ChangeType(EditorTrigger.FieldChanged);
        definition.Trigger.Fields = ["crm.opportunity.status"];
        definition.Condition.Logic = EditorCondition.Or;
        definition.Condition.Leaves =
        [
            new EditorLeaf { Field = "crm.opportunity.status", Operator = "changedTo", Values = ["Won"], Source = "old" },
            new EditorLeaf { Field = "crm.opportunity.amount", Operator = "gt", Values = ["1000"], Currency = "TRY" },
        ];
        var step = new EditorAction { Id = definition.NextStepId(), Action = "crm.follow-up.create" };
        step.SetValue("subject", "Text", "Ara");
        step.SetValue("dueInDays", "Number", "2");
        definition.Actions.Add(step);

        Assert.Equal(Full, definition.Build().ToJsonString());
    }

    [Fact]
    public void A_single_root_leaf_becomes_a_one_item_group_with_the_same_meaning()
    {
        var definition = EditorDefinition.Parse(Json("""
            { "trigger": { "type": "dateRelative", "field": "crm.opportunity.expectedCloseDate", "offsetDays": -3 },
              "condition": { "type": "leaf", "field": "crm.opportunity.status", "operator": "in", "values": ["Open", "OnHold"] },
              "actions": [] }
            """));

        Assert.False(definition.Condition.IsLocked);
        var leaf = Assert.Single(definition.Condition.Leaves);
        Assert.Equal("in", leaf.Operator);
        Assert.Equal(["Open", "OnHold"], leaf.Values);

        var condition = (JsonObject)definition.Build()["condition"]!;
        Assert.Equal("group", condition["type"]!.GetValue<string>());
        Assert.Equal("and", condition["logic"]!.GetValue<string>());
        Assert.Single((JsonArray)condition["items"]!);
    }

    [Fact]
    public void A_flat_or_group_keeps_its_logic_and_the_old_value_source()
    {
        var definition = EditorDefinition.Parse(Json("""
            { "trigger": { "type": "fieldChanged", "fields": ["crm.lead.status"] },
              "condition": { "type": "group", "logic": "or", "items": [
                { "type": "leaf", "field": "crm.lead.status", "operator": "changedFrom", "values": ["New"], "source": "old" },
                { "type": "leaf", "field": "crm.lead.amount", "operator": "gt", "values": ["100"] } ] },
              "actions": [] }
            """));

        Assert.Equal(EditorCondition.Or, definition.Condition.Logic);
        Assert.Equal(2, definition.Condition.Leaves.Count);
        Assert.True(definition.Trigger.HasChanges);

        var items = (JsonArray)((JsonObject)definition.Build()["condition"]!)["items"]!;
        Assert.Equal("old", items[0]!["source"]!.GetValue<string>());
        Assert.Null(items[1]!["source"]); // varsayılan "new" yazılmaz
    }

    [Fact]
    public void Nested_groups_and_relation_conditions_are_kept_verbatim_and_not_editable()
    {
        const string nested = """
            { "type": "group", "logic": "and", "items": [
              { "type": "group", "logic": "or", "items": [ { "type": "leaf", "field": "a.b", "operator": "eq", "values": ["x"] } ] } ] }
            """;
        const string relation = """{ "type": "relation", "relation": "crm.lead.activities", "quantifier": "notExists" }""";

        foreach (var condition in new[] { nested, relation })
        {
            var definition = EditorDefinition.Parse(Json($$"""{ "trigger": { "type": "manual" }, "condition": {{condition}}, "actions": [] }"""));

            Assert.True(definition.Condition.IsLocked);
            Assert.Empty(definition.Condition.Leaves);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(condition), definition.Build()["condition"]));
        }
    }

    [Fact]
    public void A_domain_event_trigger_is_edited_by_its_event_key_and_an_unknown_trigger_stays_locked()
    {
        // İş olayı (ADR-0039) düzenlenebilir: olay anahtarı okunur ve yazılır.
        var definition = EditorDefinition.Parse(Json("""{ "trigger": { "type": "domainEvent", "eventKey": "crm.opportunity.won" }, "actions": [] }"""));

        Assert.False(definition.Trigger.IsLocked);
        Assert.Equal("crm.opportunity.won", definition.Trigger.EventKey);
        Assert.Equal("crm.opportunity.won", definition.Build()["trigger"]!["eventKey"]!.GetValue<string>());

        // Tür değişince olay anahtarı taşınmaz.
        definition.Trigger.ChangeType(EditorTrigger.Manual);
        Assert.Equal("manual", definition.Build()["trigger"]!["type"]!.GetValue<string>());
        Assert.Null(definition.Build()["trigger"]!["eventKey"]);

        // Düzenleyicinin tanımadığı tetikleyici ham olarak korunur; kullanıcı bilerek başka tür seçerse kilit kalkar.
        var unknown = EditorDefinition.Parse(Json("""{ "trigger": { "type": "futureTrigger", "x": 1 }, "actions": [] }"""));
        Assert.True(unknown.Trigger.IsLocked);
        Assert.Equal(1, unknown.Build()["trigger"]!["x"]!.GetValue<int>());
        unknown.Trigger.ChangeType(EditorTrigger.Manual);
        Assert.False(unknown.Trigger.IsLocked);
    }

    [Fact]
    public void Trigger_parameters_are_written_only_for_the_chosen_type()
    {
        var trigger = new EditorTrigger();
        trigger.ChangeType(EditorTrigger.StatusTransition);
        trigger.Field = "crm.opportunity.status";
        trigger.To = "Won";
        var node = trigger.Build();
        Assert.Null(node["from"]); // boş önceki değer yazılmaz: herhangi bir değerden
        Assert.Equal("Won", node["to"]!.GetValue<string>());

        trigger.ChangeType(EditorTrigger.Scheduled);
        Assert.Equal("06:00", trigger.Build()["timeOfDay"]!.GetValue<string>());
        Assert.Null(trigger.Build()["field"]);

        trigger.ChangeType(EditorTrigger.FieldChanged);
        trigger.Fields = ["a.b", "a.c"];
        Assert.Equal(2, ((JsonArray)trigger.Build()["fields"]!).Count);
    }

    [Fact]
    public void Action_parameters_are_typed_from_the_catalog_and_empty_values_are_removed()
    {
        var step = new EditorAction { Id = "adim1", Action = "crm.follow-up.create" };

        step.SetValue("dueInDays", "Number", "2");
        step.SetValue("score", "Number", "1,5");
        step.SetValue("urgent", "Boolean", "true");
        step.SetValue("subject", "Text", "Ara");

        Assert.Equal(2L, step.Parameters["dueInDays"]!.GetValue<long>());
        Assert.Equal(1.5m, step.Parameters["score"]!.GetValue<decimal>());
        Assert.True(step.Parameters["urgent"]!.GetValue<bool>());
        Assert.Equal("Ara", step.Parameters["subject"]!.GetValue<string>());

        step.SetValue("subject", "Text", "  ");
        Assert.Null(step.Parameters["subject"]);

        // Çözülemeyen sayı olduğu gibi gider; sunucu doğrulaması bunu kullanıcıya bildirir.
        step.SetValue("dueInDays", "Number", "iki");
        Assert.Equal("iki", step.Parameters["dueInDays"]!.GetValue<string>());
    }

    [Fact]
    public void Field_bindings_and_unknown_parameters_survive_editing()
    {
        var definition = EditorDefinition.Parse(Json("""
            { "trigger": { "type": "manual" },
              "actions": [ { "id": "s1", "action": "x.y", "parameters": { "owner": { "$field": "crm.lead.ownerId" }, "eski": 5 } } ] }
            """));
        var step = definition.Actions[0];

        Assert.Equal("crm.lead.ownerId", step.BoundField("owner"));
        Assert.Equal(string.Empty, step.ValueText("owner"));
        Assert.Null(step.BoundField("eski"));
        Assert.Equal("5", step.ValueText("eski"));

        var built = definition.Build()["actions"]![0]!["parameters"]!;
        Assert.Equal("crm.lead.ownerId", built["owner"]!["$field"]!.GetValue<string>());
        Assert.Equal(5, built["eski"]!.GetValue<int>());
    }

    [Fact]
    public void New_step_ids_are_unique_even_after_removing_steps()
    {
        var definition = new EditorDefinition();
        definition.Actions.Add(new EditorAction { Id = definition.NextStepId() });
        definition.Actions.Add(new EditorAction { Id = definition.NextStepId() });
        Assert.Equal(["adim1", "adim2"], definition.Actions.Select(a => a.Id));

        definition.Actions.RemoveAt(0);
        var next = definition.NextStepId();
        Assert.DoesNotContain(definition.Actions, a => a.Id == next);
    }

    [Fact]
    public void Operator_names_follow_the_server_contract_and_value_counts_match_it()
    {
        Assert.Equal("withinNextDays", EditorLeaf.OperatorKey("WithinNextDays"));
        Assert.Equal((0, 0), EditorLeaf.ValueCount("isEmpty"));
        Assert.Equal((0, 0), EditorLeaf.ValueCount("changed"));
        Assert.Equal((2, 2), EditorLeaf.ValueCount("between"));
        Assert.Equal((1, 50), EditorLeaf.ValueCount("in"));
        Assert.Equal((1, 1), EditorLeaf.ValueCount("gte"));
        Assert.True(EditorLeaf.IsChange("changedTo"));
        Assert.False(EditorLeaf.IsChange("eq"));

        // Sunucudaki 21 operatörün hepsinin Türkçe adı var (etiketsiz kalıp ekranda İngilizce görünmesin).
        string[] all =
        [
            "Eq", "Ne", "Gt", "Gte", "Lt", "Lte", "Between", "Contains", "StartsWith", "In", "NotIn", "IsEmpty", "IsNotEmpty",
            "Before", "After", "WithinNextDays", "WithinLastDays", "OlderThanDays", "Changed", "ChangedTo", "ChangedFrom",
        ];
        Assert.All(all, op => Assert.NotEqual(op, AutomationLabels.Operator(op)));
    }

    [Fact]
    public void Every_trigger_type_the_editor_offers_has_a_turkish_name()
    {
        Assert.All(EditorTrigger.Types, t => Assert.NotEqual(t, AutomationLabels.TriggerType(t)));
        Assert.Contains(EditorTrigger.DomainEvent, EditorTrigger.Types); // iş olayı tetikleyicisi ADR-0039 ile yayınlanabilir
    }

    /// <summary>Core.Tests'teki <c>AutomationEditorJsonShapeTests.Branch</c> ile aynı metin: adım koşulu (dallanma, Dilim 4c-5).</summary>
    private const string Branch =
        """{"trigger":{"type":"manual"},"actions":[{"id":"adim1","action":"core.flow.stop","parameters":{"reason":"Küçük"},"when":{"type":"group","logic":"and","items":[{"type":"leaf","field":"crm.opportunity.amount","operator":"lt","values":["50000"],"currency":"TRY"}]}},{"id":"adim2","action":"crm.follow-up.create","parameters":{"subject":"Ara","dueInDays":2}}]}""";

    [Fact]
    public void A_step_condition_is_written_only_when_the_step_has_one_and_round_trips()
    {
        var definition = new EditorDefinition();
        var stop = new EditorAction { Id = "adim1", Action = "core.flow.stop" };
        stop.SetValue("reason", "Text", "Küçük");
        stop.When.Leaves.Add(new EditorLeaf { Field = "crm.opportunity.amount", Operator = "lt", Values = ["50000"], Currency = "TRY" });
        var followUp = new EditorAction { Id = "adim2", Action = "crm.follow-up.create" };
        followUp.SetValue("subject", "Text", "Ara");
        followUp.SetValue("dueInDays", "Number", "2");
        definition.Actions.AddRange([stop, followUp]);

        var built = definition.Build();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Branch), built), built.ToJsonString());
        Assert.Null(built["actions"]![1]!["when"]); // koşulsuz adım eskisi gibi yazılır

        var parsed = EditorDefinition.Parse(Json(Branch));
        Assert.Single(parsed.Actions[0].When.Leaves);
        Assert.Empty(parsed.Actions[1].When.Leaves);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Branch), parsed.Build()));
    }

    [Fact]
    public void A_step_is_inserted_at_the_given_position_and_gets_a_unique_id()
    {
        var definition = new EditorDefinition();
        var first = definition.InsertAction(0);
        var last = definition.InsertAction(99);
        var middle = definition.InsertAction(1);

        Assert.Equal([first, middle, last], definition.Actions);
        Assert.Equal(3, definition.Actions.Select(a => a.Id).Distinct().Count());
        var clamped = definition.InsertAction(-5);
        Assert.Same(clamped, definition.Actions[0]);
    }

    [Fact]
    public void A_step_moves_within_bounds_only_and_removal_ignores_a_missing_position()
    {
        var definition = new EditorDefinition();
        var a = definition.InsertAction(0);
        var b = definition.InsertAction(1);

        Assert.False(definition.MoveAction(a, -1));
        Assert.False(definition.MoveAction(b, 1));
        Assert.True(definition.MoveAction(a, 1));
        Assert.Equal([b, a], definition.Actions);

        Assert.False(definition.RemoveActionAt(5));
        Assert.True(definition.RemoveActionAt(0));
        Assert.Equal([a], definition.Actions);
    }
}
