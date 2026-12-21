using Microsoft.AspNetCore.Routing;
using Modulix.Core.Hosting;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Satış belgesi uç noktaları (/api/crm/sales-documents ve /sales-document-links). CRUD kayıt boru hattındandır; dışa aktarma ve silme izni yoktur
/// (belge silinmez, arşivlenir). Bağ uçları belgeyle aynı izinlere bağlıdır.
/// </summary>
internal static class SalesDocumentEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        ResourceEndpoints.MapResource<SalesDocumentDto, SaveSalesDocumentRequest>(crm, "/api/crm", "sales-documents", CrmModule.Entities.SalesDocument,
            CrmModule.Permissions.SalesDocumentsRead, CrmModule.Permissions.SalesDocumentsWrite);
        ResourceEndpoints.MapResource<SalesDocumentLinkDto, SaveSalesDocumentLinkRequest>(crm, "/api/crm", "sales-document-links", CrmModule.Entities.SalesDocumentLink,
            CrmModule.Permissions.SalesDocumentsRead, CrmModule.Permissions.SalesDocumentsWrite);
    }
}
