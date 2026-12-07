using System.Net;
using Modulix.Core.Contracts.Localization;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Lifecycle;

/// <summary>Müşteriye giden takip e-postası: konu, HTML ve düz metin gövde.</summary>
internal sealed record TrackingEmailContent(string Subject, string Html, string Text);

/// <summary>
/// Sevkiyat durum e-postasının saf kurulumu (kuyruk, kayıt ya da ağ yok; birim testlenir). Gövdede yalnız durum, güzergâh şehirleri ve takip bağlantısı vardır;
/// her değer HTML'e girerken <see cref="WebUtility.HtmlEncode(string?)"/> ile kodlanır.
/// </summary>
internal static class TrackingEmail
{
    /// <summary>E-posta gönderilen durumlar.</summary>
    public static bool IsNotifiable(string? status) =>
        status is Shipment.Statuses.InTransit or Shipment.Statuses.Delivered or Shipment.Statuses.Partial or Shipment.Statuses.Failed;

    public static TrackingEmailContent Build(LocalizedTexts t, string status, string? originCity, string? destinationCity, string url)
    {
        string headline = t.Get($"email.tracking.headline.{status}");
        string greeting = t.Get("email.common.greeting-anonymous");
        string? route = string.IsNullOrWhiteSpace(originCity) && string.IsNullOrWhiteSpace(destinationCity)
            ? null
            : t.Get("email.tracking.route", originCity?.Trim() ?? "-", destinationCity?.Trim() ?? "-");
        string action = t.Get("email.tracking.action");
        string footer = t.Get("email.tracking.footer");

        string html = $"<p>{WebUtility.HtmlEncode(greeting)}</p><p><strong>{WebUtility.HtmlEncode(headline)}</strong></p>"
            + (route is null ? string.Empty : $"<p>{WebUtility.HtmlEncode(route)}</p>")
            + $"<p><a href=\"{WebUtility.HtmlEncode(url)}\">{WebUtility.HtmlEncode(action)}</a></p>"
            + $"<p style=\"color:#666\">{WebUtility.HtmlEncode(footer)}</p>";
        string text = $"{greeting}\n\n{headline}\n\n" + (route is null ? string.Empty : $"{route}\n\n")
            + $"{t.Get("email.tracking.action-text", url)}\n\n{footer}";
        return new TrackingEmailContent(headline, html, text);
    }
}
