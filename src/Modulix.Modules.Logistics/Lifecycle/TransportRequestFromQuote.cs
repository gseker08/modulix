using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Logistics.Domain;
using Modulix.Modules.Logistics.Records;
using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Lifecycle;

/// <summary>
/// Kabul edilmiş tekliften taşıma talebi açma (ADR-0038, köprü). Teklif <see cref="IAcceptedQuoteSource"/> ile (CRM'e bağlanmadan) okunur; kabul
/// edilmemiş, kapsam dışı ya da başka tenant'ın teklifi kaynak tarafından zaten verilmez ("bulunamadı"). Tekliften yalnızca müşteri, teslimat
/// adresi, yük tanımı ve not taşınır; fiyat, indirim ve koşul hiçbir yanıta ya da nota girmez (navlun hassas alandır, talepte tutulmaz). Talep
/// "Yeni" durumunda kayıt boru hattından geçerek açılır (izin, kapsam, audit, outbox); sevkiyat, sefer ya da fatura otomatik oluşmaz.
/// Bağ <c>source=quote</c>, <c>externalRef={quoteId:N}/{istekAnahtarı}</c> ile kurulur; aynı anahtarla yeniden gönderim ikinci talep açmaz (409).
/// </summary>
public interface ITransportRequestFromQuote
{
    Task<RecordResult<TransportRequestFromQuotePreviewDto>> PreviewAsync(Guid quoteId, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> CreateAsync(Guid quoteId, CreateTransportRequestFromQuoteRequest request, CancellationToken cancellationToken);
}

/// <summary>Köprünün saf kuralları (istek anahtarı, dış referans, ön doldurma); birim testle denetlenir.</summary>
internal static partial class TransportRequestFromQuoteRules
{
    public const string NotesPrefix = "Teklif";

    [GeneratedRegex("^[A-Za-z0-9]{8,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex RequestKeyPattern();

    public static bool IsValidRequestKey(string? key) => key is not null && RequestKeyPattern().IsMatch(key);

    /// <summary>Talebin dış referansı: <c>{quoteId:N}/{istekAnahtarı}</c> (en çok 32 + 1 + 32 karakter; sütun sınırı 100).</summary>
    public static string ExternalRef(Guid quoteId, string requestKey) => quoteId.ToString("N") + "/" + requestKey;

    /// <summary>Yük tanımı ön dolumu: <c>Başlık: kalem1, kalem2…</c>. Yalnızca kalem adı kullanılır (açıklama ve tutar değil); sınıra kırpılır.</summary>
    public static string CargoDescription(string title, IEnumerable<string> lineNames)
    {
        var names = lineNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
        var text = names.Count == 0 ? title.Trim() : $"{title.Trim()}: {string.Join(", ", names)}";
        return Trim(text, CargoEntity.TextMaxLength) ?? string.Empty;
    }

    public static string Notes(string quoteNumber, int revisionNo) =>
        string.Create(CultureInfo.InvariantCulture, $"{NotesPrefix} {quoteNumber} V{revisionNo}");

    public static string? Trim(string? text, int max) => text is { Length: > 0 } && text.Length > max ? text[..max] : text;
}

internal sealed class TransportRequestFromQuote(
    IRecordPipeline pipeline,
    LogisticsWorkflowGate gate,
    ICurrentAccess access,
    IAcceptedQuoteSource? quotes = null,
    IFeatureAccess? features = null) : ITransportRequestFromQuote
{
    public async Task<RecordResult<TransportRequestFromQuotePreviewDto>> PreviewAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        var (quote, error) = await LoadAsync<TransportRequestFromQuotePreviewDto>(quoteId, cancellationToken);
        if (quote is null)
        {
            return error!;
        }

        var names = quote.Lines.OrderBy(l => l.Position).Select(l => l.Name).ToList();
        var existing = await ExistingRequestsAsync(quoteId, cancellationToken);
        return RecordResult<TransportRequestFromQuotePreviewDto>.Ok(new TransportRequestFromQuotePreviewDto(
            quote.QuoteId, quote.QuoteNumber, quote.RevisionNo, quote.Title, quote.PartyId, quote.CustomerName, quote.PartyId is not null,
            TransportRequestFromQuoteRules.Trim(quote.DeliveryAddress, CargoEntity.AddressMaxLength), names,
            TransportRequestFromQuoteRules.CargoDescription(quote.Title, names), TransportRequestFromQuoteRules.Notes(quote.QuoteNumber, quote.RevisionNo), existing));
    }

    public async Task<RecordResult<RecordData>> CreateAsync(Guid quoteId, CreateTransportRequestFromQuoteRequest request, CancellationToken cancellationToken)
    {
        var (quote, error) = await LoadAsync<RecordData>(quoteId, cancellationToken);
        if (quote is null)
        {
            return error!;
        }

        if (quote.PartyId is not { } partyId)
        {
            return Invalid("customerPartyId", LogisticsMessages.FromQuote.PartyMissing);
        }

        if (!TransportRequestFromQuoteRules.IsValidRequestKey(request.RequestKey))
        {
            return Invalid("requestKey", LogisticsMessages.FromQuote.RequestKeyFormat);
        }

        var names = quote.Lines.OrderBy(l => l.Position).Select(l => l.Name).ToList();
        var values = new JsonObject
        {
            ["customerPartyId"] = partyId.ToString(),
            ["source"] = TransportRequest.Sources.Quote,
            ["externalRef"] = TransportRequestFromQuoteRules.ExternalRef(quote.QuoteId, request.RequestKey!),
            ["cargoDescription"] = string.IsNullOrWhiteSpace(request.CargoDescription)
                ? TransportRequestFromQuoteRules.CargoDescription(quote.Title, names)
                : TransportRequestFromQuoteRules.Trim(request.CargoDescription.Trim(), CargoEntity.TextMaxLength),
            ["notes"] = string.IsNullOrWhiteSpace(request.Notes)
                ? TransportRequestFromQuoteRules.Notes(quote.QuoteNumber, quote.RevisionNo)
                : TransportRequestFromQuoteRules.Trim(request.Notes.Trim(), CargoEntity.TextMaxLength),
            ["deliveryAddress"] = TransportRequestFromQuoteRules.Trim(
                string.IsNullOrWhiteSpace(request.DeliveryAddress) ? quote.DeliveryAddress : request.DeliveryAddress.Trim(), CargoEntity.AddressMaxLength),
            ["hazardous"] = request.Hazardous,
        };
        Set(values, "transportModeKey", request.TransportModeKey);
        Set(values, "pickupCity", request.PickupCity);
        Set(values, "pickupCountry", request.PickupCountry);
        Set(values, "pickupAddress", request.PickupAddress);
        Set(values, "deliveryCity", request.DeliveryCity);
        Set(values, "deliveryCountry", request.DeliveryCountry);
        Set(values, "pickupDate", request.PickupDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Set(values, "deliveryBy", request.DeliveryBy?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Set(values, "senderPartyId", request.SenderPartyId?.ToString());
        Set(values, "receiverPartyId", request.ReceiverPartyId?.ToString());
        values["weightKg"] = request.WeightKg;
        values["volumeM3"] = request.VolumeM3;
        values["palletCount"] = request.PalletCount;
        values["loadingMeters"] = request.LoadingMeters;

        // Kapı açıkken kaynağı teklif olan talep yazılabilir (genel uçtan yazılamaz); talep "Yeni" durumunda doğar.
        using var _ = gate.Open(LogisticsModule.Permissions.RequestsWrite, status: null, reason: null);
        var created = await pipeline.CreateAsync(
            new RecordCommand(LogisticsModule.Entities.TransportRequest, null, values) { Reason = "transportRequest.CreatedFromQuote" }, cancellationToken);
        if (!created.IsSuccess
            && (created.Error!.Code == RecordErrorCode.Conflict || created.Error.FieldErrors?.Any(f => f.Field == "externalRef") == true))
        {
            // Aynı istek anahtarı daha önce kullanılmış: çift tıklama ve yeniden deneme tek kayıt üretir. Eşzamanlı iki istekte ön denetimi
            // ikisi de geçer; ikincisini benzersiz indeks durdurur ve boru hattı bunu çakışma olarak bildirir (yeni kayıtta başka çakışma olmaz).
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, LogisticsMessages.FromQuote.AlreadyCreated,
                [new RecordFieldError("requestKey", LogisticsMessages.FromQuote.AlreadyCreated)]);
        }

        return created;
    }

    /// <summary>Teklifin açılmış talepleri; yalnızca çağıranın görebildikleri (kapsam kayıt boru hattında uygulanır).</summary>
    private async Task<IReadOnlyList<ExistingTransportRequestDto>> ExistingRequestsAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        var result = await pipeline.QueryAsync(
            new RecordQuery(LogisticsModule.Entities.TransportRequest, 1, 20, null, new Dictionary<string, string> { ["quoteId"] = quoteId.ToString() }), cancellationToken);
        return result.IsSuccess
            ? [.. result.Value!.Items.Select(r => new ExistingTransportRequestDto(
                r.Id, r.Values["pickupCity"]?.GetValue<string>(), r.Values["deliveryCity"]?.GetValue<string>(),
                DateOnly.TryParse(r.Values["pickupDate"]?.GetValue<string>(), CultureInfo.InvariantCulture, out var day) ? day : null,
                r.Values["status"]?.GetValue<string>() ?? string.Empty))]
            : [];
    }

    /// <summary>İzin, kaynak ve kabul denetimi; sorun varsa hazır hata sonucu döner.</summary>
    private async Task<(AcceptedQuote? Quote, RecordResult<T>? Error)> LoadAsync<T>(Guid quoteId, CancellationToken cancellationToken)
    {
        var granted = await access.GetPermissionsAsync(cancellationToken);
        if (!granted.Contains(LogisticsModule.Permissions.RequestsWrite))
        {
            return (null, RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, LogisticsMessages.FromQuote.PermissionNeeded(LogisticsModule.Permissions.RequestsWrite)));
        }

        if (quotes is null)
        {
            return (null, RecordResult<T>.Fail(RecordErrorCode.NotFound, LogisticsMessages.FromQuote.SourceUnavailable));
        }

        // Teklifler bölümü firmada kapalıysa (ADR-0062) kabul edilmiş teklif de devredilmez; kaynak okunmadan reddedilir.
        if (features is not null && !await features.IsEntityOpenAsync(IAcceptedQuoteSource.QuoteEntityKey, cancellationToken))
        {
            return (null, RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, LogisticsMessages.FromQuote.SectionClosed));
        }

        var quote = await quotes.GetAsync(quoteId, cancellationToken);
        // Paketin bileşenleri yük tanımına girmez (paket adı yeterlidir).
        quote = quote is null ? null : quote with { Lines = [.. quote.Lines.Where(l => !l.IsPackageComponent)] };
        return quote is null
            ? (null, RecordResult<T>.Fail(RecordErrorCode.NotFound, LogisticsMessages.FromQuote.QuoteNotFound))
            : (quote, null);
    }

    private static void Set(JsonObject values, string field, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            values[field] = value.Trim();
        }
    }

    private static RecordResult<RecordData> Invalid(string field, ServerMessage message) =>
        RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]);
}
