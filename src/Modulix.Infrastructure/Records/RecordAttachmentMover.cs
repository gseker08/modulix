using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Files;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Records;

/// <summary>
/// Birleştirmede kaynak kaydın notlarını ve dosyalarını hedefe bağlar (ADR-0013). Yalnızca tenant süzgeci ve RLS uygulanır. Notun yazarı,
/// tarihi ve sürümü değişmez; not ekleri not kimliğine bağlı olduğundan notla gelir. Dosyanın bütün sınıfları taşınır, ama modüle ait
/// olanlar etki sayısına girmez. Satır başına denetim kaydı yazılmaz.
/// </summary>
internal sealed class RecordAttachmentMover(ModulixDbContext db) : IRecordAttachmentMover
{
    public async Task<IReadOnlyList<MergeImpact>> PlanAsync(IReadOnlyList<RecordRebind> moves, CancellationToken cancellationToken)
    {
        int notes = 0;
        int files = 0;
        foreach (RecordRebind move in moves)
        {
            notes += await db.RecordNotes
                .CountAsync(n => n.ParentEntityKey == move.EntityKey && n.ParentId == move.SourceId, cancellationToken);
            files += await db.StoredFiles.CountAsync(
                f => f.EntityKey == move.EntityKey && f.RecordId == move.SourceId && f.Classification != FileClassification.ModuleOwned,
                cancellationToken);
        }

        List<MergeImpact> impacts = [];
        if (notes > 0)
        {
            impacts.Add(new MergeImpact("Not taşınır", notes));
        }

        if (files > 0)
        {
            impacts.Add(new MergeImpact("Dosya taşınır", files));
        }

        return impacts;
    }

    public async Task MoveAsync(IReadOnlyList<RecordRebind> moves, CancellationToken cancellationToken)
    {
        foreach (RecordRebind move in moves)
        {
            List<Modulix.Core.Notes.RecordNote> notes = await db.RecordNotes
                .Where(n => n.ParentEntityKey == move.EntityKey && n.ParentId == move.SourceId)
                .ToListAsync(cancellationToken);
            foreach (Modulix.Core.Notes.RecordNote note in notes)
            {
                note.ParentId = move.TargetId;
            }

            List<StoredFile> files = await db.StoredFiles
                .Where(f => f.EntityKey == move.EntityKey && f.RecordId == move.SourceId)
                .ToListAsync(cancellationToken);
            foreach (StoredFile file in files)
            {
                file.Rebind(move.TargetId);
            }
        }
    }
}
