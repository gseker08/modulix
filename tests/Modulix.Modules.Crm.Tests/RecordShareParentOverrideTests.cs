using System.Reflection;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>
/// ADR-0069: alt kayıt deposunda <c>ParentIdOf</c> (tek kayıt/yazma kapısı) ve <c>SharedParentFilter</c> (liste) birlikte ya da hiç
/// geçersiz kılınmaz; biri eksikse paylaşılan ana kaydın alt kayıtları ya listede görünmez ya da yazma kapısı paylaşımı tanımaz.
/// Ana sahip kapsamını geçersiz kılmayan depo (kendi sahibi) ikisini de geçersiz kılmamalıdır.
/// </summary>
public class RecordShareParentOverrideTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void Parent_id_and_shared_parent_filter_are_overridden_together_or_not_at_all()
    {
        List<string> violations = [];
        var stores = typeof(CrmModule).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && InheritsCrmRecordStore(t))
            .ToList();
        Assert.NotEmpty(stores);

        foreach (Type store in stores)
        {
            bool scope = Overrides(store, "ScopeEntityKey");
            bool parentId = Overrides(store, "ParentIdOf");
            bool filter = Overrides(store, "SharedParentFilter");
            if (parentId != filter)
            {
                violations.Add($"{store.Name}: ParentIdOf={parentId}, SharedParentFilter={filter}");
            }
            else if (parentId && !scope)
            {
                violations.Add($"{store.Name}: ana sahipli depo alt kayıt üyelerini geçersiz kılıyor");
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    private static bool InheritsCrmRecordStore(Type type)
    {
        for (Type? t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(CrmRecordStore<>))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Üye, taban tanımdan farklı bir yöntemle (türetilmiş sınıfta) geçersiz kılınmış mı?</summary>
    private static bool Overrides(Type type, string name)
    {
        MethodInfo? method = name == "ScopeEntityKey"
            ? type.GetProperty(name, Members)?.GetGetMethod(nonPublic: true)
            : type.GetMethod(name, Members);
        if (method is null)
        {
            return false;
        }

        MethodInfo root = method.GetBaseDefinition();
        return root.MetadataToken != method.MetadataToken || root.Module != method.Module;
    }
}
