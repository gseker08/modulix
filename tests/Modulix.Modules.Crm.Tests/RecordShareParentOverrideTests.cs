using System.Reflection;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>
/// ADR-0069: alt kayıt deposunda <c>ParentIdOf</c> (tek kayıt/yazma kapısı) ve <c>SharedParentFilter</c> (liste) birlikte ya da hiç
/// geçersiz kılınmaz; biri eksikse paylaşılan ana kaydın alt kayıtları ya listede görünmez ya da yazma kapısı paylaşımı tanımaz.
/// Ana sahip kapsamını geçersiz kılmayan depo (kendi sahibi) ikisini de geçersiz kılmamalıdır. Kapsamı ana kayıttan türeyen her depo
/// paylaşımı ya bu çiftle ya da çok uçlu yolla (<see cref="IMultiParentScopedRecordStore"/> + <c>ScopeWithShares</c>) izler; izlemeyenler
/// aşağıdaki sabit listededir.
/// </summary>
public class RecordShareParentOverrideTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // Paylaşımı bilinçli izlemeyen alt kayıt depoları (ADR-0069): tahmin akışının salt okunur anlık görüntüsü; paylaşım fail-closed kalır.
    // Liste yalnız küçülür.
    private static readonly string[] IgnoresShares = ["ForecastAdjustmentRecordStore", "ForecastItemRecordStore"];

    [Fact]
    public void Parent_id_and_shared_parent_filter_are_overridden_together_or_not_at_all()
    {
        List<string> violations = [];

        foreach (Type store in Stores())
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

    [Fact]
    public void Every_parent_scoped_store_follows_shares_unless_listed()
    {
        List<string> violations = [];
        List<string> ignoring = [];

        foreach (Type store in Stores().Where(s => Overrides(s, "ScopeEntityKey")))
        {
            bool pair = Overrides(store, "ParentIdOf") && Overrides(store, "SharedParentFilter");
            bool multi = typeof(IMultiParentScopedRecordStore).IsAssignableFrom(store);
            bool hook = Overrides(store, "ScopeWithShares");
            if (multi != hook)
            {
                violations.Add($"{store.Name}: IMultiParentScopedRecordStore={multi}, ScopeWithShares={hook}");
            }
            else if (!pair && !multi)
            {
                ignoring.Add(store.Name);
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));

        // Listede olmayan yeni depo da, listede kalmış bayat satır da testi kırar.
        Assert.Equal(IgnoresShares, ignoring.Order(StringComparer.Ordinal));
    }

    private static List<Type> Stores()
    {
        var stores = typeof(CrmModule).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && InheritsCrmRecordStore(t))
            .ToList();
        Assert.NotEmpty(stores);
        return stores;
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
