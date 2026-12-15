using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RestaurantFeedback.Api.Auth;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Dtos;
using RestaurantFeedback.Api.Models;
using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Controllers;

/// <summary>
/// System Administrators only: the Marketing section. For now, collecting the address of every Culver's restaurant
/// from culvers.com (the same collecting the console tool in tools/CulversAddresses does), optionally checking each
/// address with the site's address service, showing the result and giving it as an Excel workbook.
/// </summary>
[ApiController]
[Route("api/system/marketing/culvers")]
[Authorize(Roles = "SuperAdmin")]
public class SystemMarketingController(AppDbContext db, LocationScrapes scrapes, IAddressVerifier verifier, AuditService audit, CurrentUserProvider users) : ControllerBase
{
    /// <summary>The run going on (if any), the latest finished run with its rows, and the runs before it.</summary>
    [HttpGet]
    public async Task<CulversScrapesDto> Get(CancellationToken ct)
    {
        // Whether a run is going on is asked first: asked after the runs were read, a run that finished in between
        // would be reported as "nothing running" beside the results of the run before it.
        var now = scrapes.Now;
        var runs = await db.LocationScrapes.AsNoTracking().OrderByDescending(r => r.Id).Take(20).ToListAsync(ct);
        var latest = runs.FirstOrDefault(r => r.Status == LocationScrapes.Done);
        return new CulversScrapesDto(now, latest is null ? null : Summary(latest), latest is null ? [] : LocationScrapes.Rows(latest),
            runs.Where(r => r.Id != latest?.Id && (now is null || r.Id != now.RunId)).Select(Summary).ToList(), verifier.Configured, verifier.Configured ? verifier.Description : null);
    }

    /// <summary>Where the run going on has got to: asked every second or two while one is running.</summary>
    [HttpGet("progress")]
    public IActionResult Progress() => Ok(new { running = scrapes.Now });

    /// <summary>
    /// Starts collecting. Checking the addresses uses the site's address service once for every restaurant (about a
    /// thousand), which that service may charge for, so it has to be asked for and confirmed.
    /// </summary>
    [HttpPost("run")]
    public async Task<IActionResult> Run(CulversScrapeRequest req, CancellationToken ct)
    {
        var me = await users.GetAsync();
        if (req.Verify && !verifier.Configured)
            return BadRequest(new { message = "Addresses cannot be checked: no address service is set up on Connected Systems. Untick the box, or set one up first." });
        if (req.Verify && !req.ConfirmVerify)
            return BadRequest(new { message = "Checking every address was not confirmed. Nothing was started." });
        var run = await scrapes.StartAsync(me.Id, me.DisplayName, req.Verify, ct);
        if (run is null) return Conflict(new { message = "A run is already going on. Wait for it to finish, or stop it." });
        await audit.LogAsync(me, "CulversAddressesStarted", "LocationScrape", run.Id, new { CheckAddresses = run.Verify, CheckedWith = run.VerifiedWith });
        return Ok(new { running = scrapes.Now, runId = run.Id });
    }

    [HttpPost("stop")]
    public async Task<IActionResult> Stop()
    {
        var me = await users.GetAsync();
        if (!scrapes.Stop()) return BadRequest(new { message = "No run is going on." });
        await audit.LogAsync(me, "CulversAddressesStopRequested");
        return Ok(new { running = scrapes.Now });
    }

    /// <summary>A finished run as an Excel workbook.</summary>
    [HttpGet("{id:int}/excel")]
    public async Task<IActionResult> Excel(int id, CancellationToken ct)
    {
        var me = await users.GetAsync();
        var run = await db.LocationScrapes.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.Status == LocationScrapes.Done, ct);
        if (run is null) return NotFound(new { message = "That run is no longer kept." });
        await audit.LogAsync(me, "CulversAddressesDownloaded", "LocationScrape", run.Id, new { run.Count });
        return File(LocationScrapes.Excel(run), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"culvers-restaurants-{run.StartedAt:yyyy-MM-dd}.xlsx");
    }

    private static CulversScrapeSummary Summary(LocationScrape r) => new(r.Id, Utc(r.StartedAt), r.FinishedAt is { } f ? Utc(f) : null, r.StartedBy, r.Status, r.Count, r.Searches,
        r.Verify, r.Verified, r.VerifiedWith, r.Note, r.Error);

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
}
