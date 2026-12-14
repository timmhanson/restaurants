using Microsoft.EntityFrameworkCore;
using RestaurantFeedback.Api.Data;

namespace RestaurantFeedback.Api.Services;

/// <summary>
/// What an archive (Models.GroupArchive) means for billing. Archived comments and bills are hidden by the database
/// context itself (their ArchiveId). Charges are not rows of their own: they are worked out from cards, prints and
/// the assistant's requests, so an archive of a group's billing is a moment before which nothing is charged any
/// more. That moment is the latest billing archive that has not been recalled.
/// </summary>
public class Archives(AppDbContext db)
{
    /// <summary>The moment a group's billing starts from, or null when its billing was never archived (or every archive was recalled).</summary>
    public async Task<DateTime?> BillingFromAsync(int groupId, CancellationToken ct = default) =>
        (await AllAsync(ct)).TryGetValue(groupId, out var from) ? from : null;

    /// <summary>The same for every group that has one.</summary>
    public async Task<Dictionary<int, DateTime>> AllAsync(CancellationToken ct = default) =>
        (await db.GroupArchives.AsNoTracking().Where(a => a.Billing && a.RecalledAt == null).Select(a => new { a.GroupId, a.At }).ToListAsync(ct))
            .GroupBy(a => a.GroupId).ToDictionary(g => g.Key, g => g.Max(a => a.At));

    public static DateTime Later(DateTime a, DateTime? b) => b is { } other && other > a ? other : a;
}
