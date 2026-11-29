using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RestaurantFeedback.Api.Data;
using RestaurantFeedback.Api.Dtos;
using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Tests;

/// <summary>The System Administrator's Marketing page: collecting Culver's restaurant addresses, checking them, and the Excel workbook.</summary>
[Collection(ApiCollection.Name)]
public class MarketingTests(ApiFactory factory)
{
    private static async Task<CulversScrapesDto> Finished(HttpClient site)
    {
        for (var i = 0; i < 200; i++)
        {
            var now = (await site.GetFromJsonAsync<CulversScrapesDto>("/api/system/marketing/culvers"))!;
            if (now.Running is null) return now;
            await Task.Delay(50);
        }
        throw new TimeoutException("The run did not finish.");
    }

    [Fact]
    public async Task The_system_administrator_collects_the_addresses_checks_them_and_downloads_a_workbook()
    {
        var site = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword);
        var owner = await factory.LoginAsync(ApiFactory.OwnerUser, ApiFactory.OwnerPassword);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/system/marketing/culvers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync("/api/system/marketing/culvers/run", new CulversScrapeRequest(false))).StatusCode);

        // Checking every address uses the address service about a thousand times, so it has to be confirmed.
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsJsonAsync("/api/system/marketing/culvers/run", new CulversScrapeRequest(true))).StatusCode);
        var checksBefore = factory.Addresses.Calls;
        Assert.True((await site.PostAsJsonAsync("/api/system/marketing/culvers/run", new CulversScrapeRequest(true, true))).IsSuccessStatusCode);
        var done = await Finished(site);

        var run = done.Latest!;
        Assert.Equal(("done", 2, true, 2), (run.Status, run.Count, run.Verify, run.Verified));
        Assert.True(run.Searches >= 1 && factory.Culvers.Searches >= run.Searches);
        Assert.Equal(checksBefore + 2, factory.Addresses.Calls);
        // In order of state, city and street, each with what the address check said.
        Assert.Equal(["Culver's of Test Town", "Culver's of Nowhere"], done.Rows.Select(r => r.Name));
        Assert.Equal(("Corrected", "1 MAPLE AVE, JOLIET, IL 60431-1234"), (done.Rows[0].Check, done.Rows[0].CheckedAddress));
        Assert.Equal(("NotFound", true), (done.Rows[1].Check, done.Rows[1].TemporarilyClosed));
        // Checked against the site's own list of restaurant pages (Culver's own test restaurant, cfs-lab, is not counted as missing).
        Assert.Contains("all 2 are here", run.Note);

        // The same rows as an Excel workbook, with the check's answer in words.
        var file = await site.GetAsync($"/api/system/marketing/culvers/{run.Id}/excel");
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.Content.Headers.ContentType!.MediaType);
        Assert.EndsWith(".xlsx", file.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        using (var zip = new ZipArchive(await file.Content.ReadAsStreamAsync()))
        {
            Assert.NotNull(zip.GetEntry("xl/workbook.xml"));
            using var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            var sheet = await reader.ReadToEndAsync();
            System.Xml.Linq.XDocument.Parse(sheet); // well-formed
            Assert.Contains("Restaurant number", sheet);
            Assert.Contains("of Test Town", sheet);
            Assert.Contains("Not found", sheet);
            Assert.Contains("<v>41.5</v>", sheet);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync($"/api/system/marketing/culvers/{run.Id}/excel")).StatusCode);

        // Without the box ticked nothing is checked, and the earlier run is still listed.
        Assert.True((await site.PostAsJsonAsync("/api/system/marketing/culvers/run", new CulversScrapeRequest(false))).IsSuccessStatusCode);
        var plain = await Finished(site);
        Assert.Equal((false, 2), (plain.Latest!.Verify, plain.Latest.Count));
        Assert.All(plain.Rows, r => Assert.Null(r.Check));
        Assert.Contains(plain.Earlier, r => r.Id == run.Id);
        Assert.Equal(checksBefore + 2, factory.Addresses.Calls);

        // When culvers.com cannot be read the run says so, keeps nothing, and the last good run stays.
        factory.Culvers.Down = true;
        try
        {
            Assert.True((await site.PostAsJsonAsync("/api/system/marketing/culvers/run", new CulversScrapeRequest(false))).IsSuccessStatusCode);
            var failed = await Finished(site);
            Assert.Equal(plain.Latest.Id, failed.Latest!.Id);
            Assert.Contains(failed.Earlier, r => r.Status == "failed" && r.Error!.Contains("culvers.com could not be read"));
        }
        finally { factory.Culvers.Down = false; }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var action in new[] { "CulversAddressesStarted", "CulversAddressesCollected", "CulversAddressesDownloaded", "CulversAddressesFailed" })
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == action), action);
    }

    [Fact]
    public void A_workbook_holds_text_and_numbers_and_escapes_what_xml_would_choke_on()
    {
        var bytes = SimpleXlsx.Write("A/B: test?", ["Name", "Count"], [["Tom & <Jerry>", 3], [null, 2.5]]);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        string Part(string name) { using var r = new StreamReader(zip.GetEntry(name)!.Open()); return r.ReadToEnd(); }
        Assert.Contains("name=\"AB test\"", Part("xl/workbook.xml"));
        var sheet = Part("xl/worksheets/sheet1.xml");
        System.Xml.Linq.XDocument.Parse(sheet);
        Assert.Contains("Tom &amp; &lt;Jerry&gt;", sheet);
        Assert.Contains("<c r=\"B2\"><v>3</v></c>", sheet);
        Assert.Contains("<c r=\"B3\"><v>2.5</v></c>", sheet);
        Assert.Contains("autoFilter ref=\"A1:B3\"", sheet);
    }
}
