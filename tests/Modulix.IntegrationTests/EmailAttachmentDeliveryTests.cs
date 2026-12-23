using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Events;
using Modulix.Core.Files;
using Modulix.Core.Templates;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Platform;
using Modulix.Infrastructure.Tenancy;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0066 dilim d2 (D1): e-posta kuyruğunda ek altyapısı. Sahte taşıyıcı ve yerel dosya deposu kullanılır; Mailpit gerekmez.
/// </summary>
// Aynı kuyruğu işleyen başka sınıflarla aynı koleksiyonda olmalı; yoksa paralel koşuda satır çalarlar.
[Collection("EmailDispatch")]
public sealed class EmailAttachmentDeliveryTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly byte[] Content = [1, 2, 3, 4, 5];

    private sealed record Attachment(Guid Id, Guid TemplateId, string Key);

    [Fact]
    public async Task Queued_attachments_are_sent_with_the_message()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        Attachment attachment = await AddAttachmentAsync(tenant, "teklif.pdf");
        Guid row = Enqueue(tenant, attachment.Id);

        FakeTransport transport = new();
        await DispatchAsync(transport);

        OutgoingEmail sent = Assert.Single(transport.Sent, m => m.Id == row);
        OutgoingAttachment file = Assert.Single(sent.Attachments!);
        Assert.Equal(("teklif.pdf", "application/pdf"), (file.FileName, file.ContentType));
        Assert.Equal(Content, file.Content);

        // SmtpEmailTransport internal olduğundan yansıma ile çağrılır.
        Type smtp = typeof(QueuedEmail).Assembly.GetType("Modulix.Infrastructure.Email.SmtpEmailTransport", throwOnError: true)!;
        MethodInfo build = smtp.GetMethod("BuildMessage", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        using MimeMessage message = (MimeMessage)build.Invoke(null, [sent, new EmailOptions { FromAddress = "gonderen@test.modulix" }])!;
        MimePart part = Assert.IsType<MimePart>(Assert.Single(message.Attachments));
        Assert.Equal(("teklif.pdf", "application/pdf"), (part.FileName, part.ContentType.MimeType));
    }

    [Fact]
    public async Task A_missing_blob_fails_the_message_instead_of_sending_it_without_the_attachment()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        Attachment attachment = await AddAttachmentAsync(tenant, "kayip.pdf");
        Guid row = Enqueue(tenant, attachment.Id);
        File.Delete(BlobPath(tenant, attachment.Key));

        FakeTransport transport = new();
        await DispatchAsync(transport);

        Assert.DoesNotContain(transport.Sent, m => m.Id == row);
        Assert.Equal(EmailStatus.Failed, (await ReadRowAsync(row)).Status);
    }

    [Fact]
    public async Task An_unreachable_store_keeps_the_message_pending_for_a_retry()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        Attachment attachment = await AddAttachmentAsync(tenant, "gecici.pdf");
        Guid row = Enqueue(tenant, attachment.Id);

        FakeTransport transport = new();
        await DispatchAsync(transport, new UnreachableStorage());

        Assert.DoesNotContain(transport.Sent, m => m.Id == row);
        QueuedEmail mail = await ReadRowAsync(row);
        Assert.Equal((EmailStatus.Pending, 1), (mail.Status, mail.AttemptCount));
    }

    [Fact]
    public async Task An_unreachable_store_does_not_leak_its_own_message_into_the_queue_row()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        Attachment attachment = await AddAttachmentAsync(tenant, "gizli.pdf");
        Guid row = Enqueue(tenant, attachment.Id);

        await DispatchAsync(new FakeTransport(), new UnreachableStorage());

        string error = (await ReadRowAsync(row)).LastError ?? string.Empty;
        Assert.Contains("E-posta eki depodan okunamadı.", error);
        Assert.DoesNotContain("Depoya erişilemiyor", error);
    }

    [Fact]
    public async Task The_queue_rejects_more_files_or_more_bytes_than_one_message_may_carry()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        Guid[] many = await AddRowsAsync(tenant, EmailTemplateAttachment.MaxPerTemplate + 1, sizeBytes: 10);
        Guid[] heavy = await AddRowsAsync(tenant, 2, sizeBytes: (EmailTemplateAttachment.MaxTotalBytes / 2) + 1);

        Assert.Throws<ArgumentException>(() => Enqueue(tenant, many));
        Assert.Throws<ArgumentException>(() => Enqueue(tenant, heavy));

        // Sınırın tam üstünde olmayan kümeler kabul edilir.
        Enqueue(tenant, many[..EmailTemplateAttachment.MaxPerTemplate]);
        Enqueue(tenant, heavy[0]);

        using IServiceScope scope = factory.OpenScope(tenant);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(2, await db.EmailMessages.CountAsync(e => e.TenantId == tenant));
    }

    [Fact]
    public async Task Inside_an_event_delivery_the_message_and_its_attachments_are_saved_only_with_the_delivery()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        Attachment attachment = await AddAttachmentAsync(tenant, "olay.pdf");
        string kept = $"test.attachment:{Guid.NewGuid():N}";
        string dropped = $"test.attachment:{Guid.NewGuid():N}";

        // İptal edilen teslim: bağlam kaydedilmez, kuyruğa hiçbir şey düşmez.
        await using (AsyncServiceScope scope = BeginDelivery(tenant))
        {
            scope.ServiceProvider.GetRequiredService<IEmailQueue>().Enqueue(
                new EmailMessage("alici@test.modulix", "Konu", "<p>x</p>") { Reference = dropped, AttachmentIds = [attachment.Id] });
        }

        await using (AsyncServiceScope scope = BeginDelivery(tenant))
        {
            scope.ServiceProvider.GetRequiredService<IEmailQueue>().Enqueue(
                new EmailMessage("alici@test.modulix", "Konu", "<p>x</p>") { Reference = kept, AttachmentIds = [attachment.Id] });
            Assert.False(await AnyQueuedAsync(kept));
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().SaveChangesAsync();
        }

        Assert.False(await AnyQueuedAsync(dropped));
        using IServiceScope read = factory.Services.CreateScope();
        ModulixDbContext db = read.ServiceProvider.GetRequiredService<ModulixDbContext>();
        QueuedEmail mail = await db.EmailMessages.AsNoTracking().SingleAsync(e => e.Reference == kept);
        QueuedEmailAttachment file = await db.EmailAttachments.AsNoTracking().SingleAsync(a => a.EmailMessageId == mail.Id);
        Assert.Equal((tenant, "olay.pdf", attachment.Key), (file.TenantId, file.FileName, file.StorageKey));
    }

    [Fact]
    public async Task Another_tenants_attachment_cannot_be_queued_or_read()
    {
        Guid a = (await factory.CreateTenantAsync()).Id;
        Guid b = (await factory.CreateTenantAsync()).Id;
        Attachment foreign = await AddAttachmentAsync(b, "b.pdf");
        Attachment own = await AddAttachmentAsync(a, "a.pdf");

        Assert.Throws<ArgumentException>(() => Enqueue(a, foreign.Id));
        Assert.Throws<ArgumentException>(() => Enqueue(a, own.Id, foreign.Id));
        Assert.Throws<ArgumentException>(() => Enqueue(null, own.Id));

        using IServiceScope scope = factory.OpenScope(a);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.False(await db.EmailMessages.AnyAsync(e => e.TenantId == a));

        // Sorgu süzgeci kaldırılsa da Row-Level Security B'nin ekini göstermez.
        Assert.Equal([own.Id], await db.EmailTemplateAttachments.IgnoreQueryFilters().Select(x => x.Id).ToListAsync());
    }

    [Fact]
    public async Task The_sweep_keeps_unsent_attachments_and_removes_sent_and_unreferenced_contents()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        Attachment onTemplate = await AddAttachmentAsync(tenant, "sablonda.pdf");
        Attachment pending = await AddAttachmentAsync(tenant, "bekleyen.pdf");
        Attachment failed = await AddAttachmentAsync(tenant, "basarisiz.pdf");
        Attachment sent = await AddAttachmentAsync(tenant, "gonderilen.pdf");
        Enqueue(tenant, pending.Id);
        Guid failedRow = Enqueue(tenant, failed.Id);
        Guid sentRow = Enqueue(tenant, sent.Id);
        string orphan = StoredFile.NewStorageKey();

        using (IServiceScope scope = factory.OpenScope(tenant))
        {
            await scope.ServiceProvider.GetRequiredService<IBlobStorage>().PutAsync(tenant, orphan, new MemoryStream(Content), CancellationToken.None);
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.EmailMessages.Where(e => e.Id == failedRow).ExecuteUpdateAsync(set => set.SetProperty(e => e.Status, EmailStatus.Failed));
            await db.EmailMessages.Where(e => e.Id == sentRow).ExecuteUpdateAsync(set => set.SetProperty(e => e.Status, EmailStatus.Sent));
            Guid[] deleted = [pending.TemplateId, failed.TemplateId, sent.TemplateId];
            await db.EmailTemplates.Where(t => deleted.Contains(t.Id)).ExecuteDeleteAsync();
        }

        using (IServiceScope scope = factory.OpenScope(tenant))
        {
            // Negatif bekleme: yeni yazılan içerikler de temizlik adayı olur.
            Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<IOrphanBlobSweeper>().SweepAsync(TimeSpan.FromMinutes(-1), CancellationToken.None));
        }

        Assert.True(File.Exists(BlobPath(tenant, onTemplate.Key)));
        Assert.True(File.Exists(BlobPath(tenant, pending.Key)));
        Assert.True(File.Exists(BlobPath(tenant, failed.Key)));
        Assert.False(File.Exists(BlobPath(tenant, sent.Key)));
        Assert.False(File.Exists(BlobPath(tenant, orphan)));
    }

    [Fact]
    public async Task Tenant_export_and_delete_cover_the_attachment_tables_and_contents()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        Attachment attachment = await AddAttachmentAsync(tenant, "aktarilan.pdf");
        Enqueue(tenant, attachment.Id);
        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();

            var export = await transfer.ExportAsync(tenant, directory, CancellationToken.None);
            Assert.Contains(export.Tables, t => t is { Schema: "core", Table: "EmailTemplateAttachments", Rows: 1 });
            Assert.Contains(export.Tables, t => t is { Schema: "platform", Table: "EmailAttachments", Rows: 1 });
            Assert.True(File.Exists(Path.Combine(directory, "files", attachment.Key)));

            await transfer.DeleteAsync(tenant, CancellationToken.None);
            Assert.False(File.Exists(BlobPath(tenant, attachment.Key)));
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.False(await db.EmailAttachments.AnyAsync(x => x.TenantId == tenant));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    // ---------- yardımcılar ----------

    private async Task<Attachment> AddAttachmentAsync(Guid tenantId, string fileName)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Guid user = Guid.CreateVersion7();
        EmailTemplate template = EmailTemplate.Create(
            $"Şablon {Guid.NewGuid():N}", null, null, TemplateScope.Organization, null, TemplateStatus.Active, user, DateTimeOffset.UtcNow);
        string key = StoredFile.NewStorageKey();
        await scope.ServiceProvider.GetRequiredService<IBlobStorage>().PutAsync(tenantId, key, new MemoryStream(Content), CancellationToken.None);
        EmailTemplateAttachment attachment = new(
            template.Id, fileName, "application/pdf", Content.Length, Convert.ToHexString(SHA256.HashData(Content)), key, user, DateTimeOffset.UtcNow);
        db.EmailTemplates.Add(template);
        db.EmailTemplateAttachments.Add(attachment);
        await db.SaveChangesAsync();
        return new Attachment(attachment.Id, template.Id, key);
    }

    // Yalnızca satır: sınır denetimi içerik okumaz, depoya dosya yazılmaz.
    private async Task<Guid[]> AddRowsAsync(Guid tenantId, int count, long sizeBytes)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Guid user = Guid.CreateVersion7();
        List<Guid> ids = [];
        for (int i = 0; i < count; i++)
        {
            // Şablon başına sınır bu satırlarda aşılmasın diye her ek kendi şablonunda durur.
            EmailTemplate template = EmailTemplate.Create(
                $"Şablon {Guid.NewGuid():N}", null, null, TemplateScope.Organization, null, TemplateStatus.Active, user, DateTimeOffset.UtcNow);
            EmailTemplateAttachment attachment = new(
                template.Id, $"ek-{i}.pdf", "application/pdf", sizeBytes, new string('0', 64), StoredFile.NewStorageKey(), user, DateTimeOffset.UtcNow);
            db.EmailTemplates.Add(template);
            db.EmailTemplateAttachments.Add(attachment);
            ids.Add(attachment.Id);
        }

        await db.SaveChangesAsync();
        return [.. ids];
    }

    private AsyncServiceScope BeginDelivery(Guid tenantId)
    {
        AsyncServiceScope scope = factory.Services.GetRequiredService<ITenantScopeFactory>().Create(new TenantContext(tenantId, Guid.Empty, Guid.Empty));
        EventEnvelope envelope = new(
            Guid.CreateVersion7(), tenantId, "test.attachment", 1, "test.entity", Guid.CreateVersion7(), 1, Guid.Empty, ExecutionSource.Api,
            Guid.CreateVersion7().ToString("N"), null, 0, new JsonObject(), DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<EventHandlingScope>().Begin(envelope, "test.attachment-subscription");
        return scope;
    }

    private async Task<bool> AnyQueuedAsync(string reference)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking().AnyAsync(e => e.Reference == reference);
    }

    private Guid Enqueue(Guid? tenantId, params Guid[] attachmentIds)
    {
        string reference = $"test.attachment:{Guid.NewGuid():N}";
        using IServiceScope scope = factory.OpenScope(tenantId);
        scope.ServiceProvider.GetRequiredService<IEmailQueue>().Enqueue(
            new EmailMessage("alici@test.modulix", "Konu", "<p>x</p>") { Reference = reference, AttachmentIds = attachmentIds });
        return scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking().Single(e => e.Reference == reference).Id;
    }

    private string BlobPath(Guid tenantId, string key) => Path.Combine(factory.BlobRoot, tenantId.ToString("N"), key[..2], key);

    private async Task<QueuedEmail> ReadRowAsync(Guid id)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking().SingleAsync(e => e.Id == id);
    }

    private async Task DispatchAsync(FakeTransport transport, IBlobStorage? storage = null)
    {
        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.AddSingleton<IEmailTransport>(transport);
            if (storage is not null)
            {
                services.AddSingleton(storage);
            }
        }));
        for (int i = 0; i < 50; i++)
        {
            using IServiceScope scope = host.Services.CreateScope();
            if (await scope.ServiceProvider.GetRequiredService<EmailDispatcher>().DispatchPendingAsync(CancellationToken.None) == 0)
            {
                break;
            }
        }
    }

    private sealed class FakeTransport : IEmailTransport
    {
        public ConcurrentQueue<OutgoingEmail> Sent { get; } = new();

        public Task SendAsync(OutgoingEmail email, CancellationToken cancellationToken)
        {
            Sent.Enqueue(email);
            return Task.CompletedTask;
        }
    }

    private sealed class UnreachableStorage : IBlobStorage
    {
        public Task<Stream?> OpenReadAsync(Guid tenantId, string key, CancellationToken cancellationToken) => throw new IOException("Depoya erişilemiyor.");

        public Task PutAsync(Guid tenantId, string key, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteAsync(Guid tenantId, string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> ExportTenantAsync(Guid tenantId, string directory, CancellationToken cancellationToken) => throw new NotSupportedException();

        public IAsyncEnumerable<StoredBlob> ListAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> DeleteTenantAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task CheckAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
