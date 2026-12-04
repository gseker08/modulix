using Modulix.Core.Contracts.Modules;
using Modulix.Core.Modules;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0062 dilim 3: kapalı bölüme referans veren alan yazımda yok sayılır. Böyle bir alan kodda zorunlu tanımlanırsa bölüm kapalıyken
/// kayıt hiç açılamaz; bu yüzden bütün modüllerin varsayılan form tanımlarında bölüme bağlı alan zorunlu olamaz (firmanın form
/// düzeniyle eklediği zorunluluk okumada süzülür).
/// </summary>
public class FeatureFieldCatalogTests
{
    private static readonly ModuleCatalog Catalog = ModuleCatalog.Create(
        (IModule[])typeof(Program).Assembly.GetType("ModulixModules", throwOnError: true)!.GetMethod("Create")!.Invoke(null, null)!);

    [Fact]
    public void No_default_form_makes_a_field_of_an_optional_feature_required()
    {
        var wrong = Catalog.Forms
            .SelectMany(f => f.Form.Fields
                .Where(x => x.Required && Catalog.FeatureOfField(f.Form.EntityKey, x.Key) is not null)
                .Select(x => $"{f.Form.EntityKey}.{x.Key} → {Catalog.FeatureOfField(f.Form.EntityKey, x.Key)}"))
            .ToList();

        Assert.True(wrong.Count == 0, "Bölüme bağlı zorunlu alan:\n" + string.Join('\n', wrong));
    }
}
