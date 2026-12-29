namespace Modulix.Modules.Marketing.Domain;

/// <summary>
/// Etkinlik kanalı ile eski tür sütununun eşlemesi. Kanal asıldır; tür, önceki sürüme geri dönülebilsin diye ters eşlemeyle birlikte yazılır.
/// </summary>
public static class CampaignActivityChannelRules
{
    /// <summary>Eski türden kanal (veri taşıma ve eski istemci).</summary>
    public static string FromType(string? type) => type switch
    {
        CampaignActivityTypes.PhoneRound => CampaignActivityChannels.Phone,
        CampaignActivityTypes.Event => CampaignActivityChannels.Appointment,
        CampaignActivityTypes.Mail => CampaignActivityChannels.Letter,
        _ => CampaignActivityChannels.Other,
    };

    /// <summary>Kanaldan eski tür; mektup ve e-posta eski modelde aynı türdür.</summary>
    public static string ToType(string? channel) => channel switch
    {
        CampaignActivityChannels.Phone => CampaignActivityTypes.PhoneRound,
        CampaignActivityChannels.Appointment => CampaignActivityTypes.Event,
        CampaignActivityChannels.Letter or CampaignActivityChannels.Email => CampaignActivityTypes.Mail,
        _ => CampaignActivityTypes.Other,
    };

    /// <summary>Okunan kanal: kanal "Diğer" iken tür doluysa (yayın sırasında eski sürümün yazdığı satır) türden türetilir.</summary>
    public static string Effective(string channel, string? type) =>
        channel == CampaignActivityChannels.Other ? FromType(type) : channel;

    /// <summary>
    /// Yazımdan sonra kanal ve türü eşitler. Kanal verildiyse kazanır. Yalnız tür verildiyse (eski istemci) ve mevcut kanalın ters eşlemesinden
    /// farklıysa kanal güncellenir; aynıysa korunur (e-posta, eski istemcinin "Mail" yazımıyla mektuba dönmez).
    /// </summary>
    public static (string Channel, string Type) Resolve(string channel, string type, bool channelGiven, bool typeGiven)
    {
        if (channelGiven)
        {
            return (channel, ToType(channel));
        }

        return typeGiven && type != ToType(channel) ? (FromType(type), type) : (channel, type);
    }
}
