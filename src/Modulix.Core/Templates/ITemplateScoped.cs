namespace Modulix.Core.Templates;

/// <summary>Kapsamlı şablon (e-posta ve belge şablonu, ADR-0066): görünürlük ve yazma kuralları bu üç alana dayanır.</summary>
public interface ITemplateScoped
{
    TemplateScope Scope { get; }

    Guid? TeamId { get; }

    Guid OwnerUserId { get; }
}
