using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RestaurantFeedback.Api.Auth;
using RestaurantFeedback.Api.Dtos;
using RestaurantFeedback.Api.Models;
using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Controllers;

/// <summary>
/// The copies of the site's database (each with how it came to be made, and a way to delete it): how the last backup went, every copy there is, a copy made now, and a copy
/// downloaded. For System Administrators only: a copy holds everything the site knows. Making and downloading one
/// are audited.
/// </summary>
[ApiController]
[Route("api/system/backups")]
[Authorize(Roles = "SuperAdmin")]
public class SystemBackupsController(DatabaseBackups backups, AuditService audit, CurrentUserProvider users) : ControllerBase
{
    [HttpGet]
    public async Task<BackupsDto> Get(CancellationToken ct) => await Dto(ct);

    [HttpPost]
    public async Task<BackupsDto> Run(CancellationToken ct)
    {
        var me = await users.GetAsync();
        await backups.RunAsync(me.Username, BackupKinds.AdHoc, ct);
        return await Dto(ct);
    }

    /// <summary>
    /// Deletes one copy for good, from the site's disk and from storage. The newest copy cannot be deleted. Audited
    /// with what was deleted.
    /// </summary>
    [HttpDelete("{name}")]
    public async Task<ActionResult<BackupsDto>> Delete(string name, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var (deleted, problem) = await backups.DeleteAsync(name, ct);
        if (deleted is null) return BadRequest(new { message = problem });
        await audit.LogAsync(me, "DatabaseBackupDeleted", "Database", null, new { deleted.Name, Made = deleted.At, deleted.Kind, MadeBy = deleted.By, deleted.Bytes, WasOnSite = deleted.OnSite, WasInStorage = deleted.OffSite });
        return await Dto(ct);
    }

    [HttpGet("{name}/download")]
    public async Task<IActionResult> Download(string name, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (await backups.OpenAsync(name, ct) is not { } stream) return NotFound();
        await audit.LogAsync(me, "DatabaseBackupDownloaded", "Database", null, new { name });
        return File(stream, "application/gzip", name);
    }

    private async Task<BackupsDto> Dto(CancellationToken ct)
    {
        var o = backups.Options;
        return new BackupsDto(o.Enabled, await backups.StateAsync(ct), await backups.ListAsync(ct), backups.OffSiteConfigured, o.EveryMinutes, o.KeepHourlyHours, o.KeepDailyDays, o.OnSiteDays);
    }
}
