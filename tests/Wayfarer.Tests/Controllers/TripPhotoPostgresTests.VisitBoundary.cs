using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>Exercise the strict bearer and JSON boundary independently of Web query binding.</summary>
    [PostgresFact]
    public async Task VisitHistoryRejectsInvalidRequests()
    {
        await using var s = await StartAsync();
        using var owner = await s.BearerAsync();
        await VisitRead(owner, new { }, "history", 403, "forbidden");
        await s.GrantUserAsync();
        await VisitRead(s.OwnerClient, new { }, "history", 401, "unauthorized");
        s.Visitor.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        await VisitRead(s.Visitor, new { }, "open", 401, "unauthorized");
        using var insecure = await owner.PostAsJsonAsync(VisitApi.Replace("https:", "http:") + "history", new { });
        Assert.Equal(401, (int)insecure.StatusCode);
        using var wrong = await owner.PostAsync(VisitApi + "history", new StringContent("{}"));
        Assert.Equal(415, (int)wrong.StatusCode);
        await VisitRead(owner, new { }, "history?page=2", 400, "invalid_request");
        await VisitRead(owner, "{}".PadRight(262145), "history", 413, "request_too_large");
        await VisitRead(owner, "{}".PadRight(262144));
        foreach (var body in new[] { "[]", "{", """{"page":1,"page":2}""", """{"page":null}""",
            """{"subjectId":"other"}""", """{"page":"1"}""", """{"pageSize":51}""", """{"page":1.5}""", """{"page":0}""",
            """{"page":2147483647}""", """{"fromDate":"2024-02-30"}""", """{"toDate":"2024-1-2"}""",
            """{"fromDate":"2024-01-02","toDate":"2024-01-01"}""", """{"status":"all"}""", """{"regionName":" "}""" })
            await VisitRead(owner, body, "history", 400, "invalid_request");
        await VisitRead(owner, new { }, "open", 400, "invalid_request");
        await VisitRead(owner, new { visitId = Guid.Empty }, "open", 400, "invalid_request");
        await VisitRead(owner, new { visitId = Guid.NewGuid(), photoInstanceId = Guid.Empty }, "open", 400, "invalid_request");
    }

    /// <summary>Commit on a separate connection just before the first post-preparation lookup.</summary>
    [PostgresTheory]
    [InlineData("role", 403, "open")]
    [InlineData("token", 401, "history")]
    [InlineData("account", 401, "open")]
    [InlineData("role", 403, "progress")]
    [InlineData("token", 401, "progress")]
    [InlineData("account", 401, "progress")]
    public async Task VisitHistoryFinalAuthority(string change, int status, string action)
    {
        var barrier = new VisitRelease();
        await using var s = await StartAsync(interceptors: [barrier]);
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await s.AddPlanningAsync();
        var stay = await JournalVisitAsync(db, s, place.Id, PhotoTime);
        var id = s.Trip.UserId;
        barrier.Withdraw = () => change switch
        {
            "role" => db.UserRoles.Where(r => r.UserId == id).ExecuteDeleteAsync(),
            "token" => db.ApiTokens.Where(t => t.UserId == id).ExecuteDeleteAsync(),
            _ => db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(set => set.SetProperty(u => u.IsActive, false))
        };
        object body = action switch
        {
            "progress" => new { tripId = s.Trip.Id, s.Trip.TripInstanceId },
            "open" => new { visitId = stay.Id },
            _ => new { }
        };
        await VisitRead(owner, body, action, status, status == 403 ? "forbidden" : "unauthorized");
        Assert.Null(barrier.Withdraw);
    }

    /// <summary>The next command after reading the Visit must observe the newly committed withdrawal.</summary>
    private sealed class VisitRelease : DbCommandInterceptor
    {
        internal Func<Task<int>>? Withdraw { get; set; }
        private bool _selected;

        /// <inheritdoc/>
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (_selected && Withdraw != null)
            {
                Assert.Null(command.Transaction);
                Assert.Equal(1, await Withdraw());
                Withdraw = null;
            }
            if (command.CommandText.Contains("JournalLifetime") || command.CommandText.Contains("PlaceInstanceId")) _selected = true;
            return result;
        }
    }

    /// <summary>Match beyond supplementary scalars and omit whole oversized or over-escaped authored fields.</summary>
    [PostgresFact]
    public async Task VisitHistoryContentBudgets()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await s.AddPlanningAsync();
        var stay = await JournalVisitAsync(db, s, place.Id, PhotoTime);
        var prefix = string.Concat(Enumerable.Repeat("🌍", 1024));
        stay.PlaceNameSnapshot = prefix + "Final";
        stay.NotesHtml = new string('α', 131073);
        await db.SaveChangesAsync();
        var page = await VisitRead(owner, new { placeName = "FINAL" });
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(prefix, item.GetProperty("placeNameSnapshot").GetString());
        Assert.Equal("placeNameSnapshot", Assert.Single(item.GetProperty("shortenedFields").EnumerateArray()).GetString());
        var key = new { visitId = stay.Id, photoInstanceId = item.GetProperty("photoInstanceId").GetGuid() };
        var detail = await VisitRead(owner, key, "open");
        Assert.Equal(stay.PlaceNameSnapshot, detail.GetProperty("placeNameSnapshot").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("notesHtml").ValueKind);
        Assert.Equal("notesHtml", Assert.Single(detail.GetProperty("unavailableFields").EnumerateArray()).GetString());

        // Ampersands expand on HTML serialization. A byte-limit label remains intact unless escaping forces omission.
        stay.NotesHtml = new string('&', 60000);
        stay.RegionNameSnapshot = new string('x', 262145);
        await db.SaveChangesAsync();
        var normalized = await VisitRead(owner, key, "open");
        Assert.Equal(new[] { "notesHtml", "regionNameSnapshot" }, normalized.GetProperty("unavailableFields")
            .EnumerateArray().Select(v => v.GetString()).Order());
        stay.PlaceNameSnapshot = stay.RegionNameSnapshot = stay.TripNameSnapshot = new string('<', 262144);
        stay.NotesHtml = "<p>kept</p>";
        await db.SaveChangesAsync();
        var escaped = await VisitRead(owner, key, "open");
        Assert.Equal("placeNameSnapshot", Assert.Single(escaped.GetProperty("unavailableFields").EnumerateArray()).GetString());
        Assert.Equal(JsonValueKind.Null, escaped.GetProperty("placeNameSnapshot").ValueKind);
        Assert.Equal(stay.RegionNameSnapshot, escaped.GetProperty("regionNameSnapshot").GetString());
        Assert.Equal(stay.TripNameSnapshot, escaped.GetProperty("tripNameSnapshot").GetString());
        Assert.Equal(stay.NotesHtml, escaped.GetProperty("notesHtml").GetString());
        Assert.Equal(stay.Id, escaped.GetProperty("visitId").GetGuid());
        Assert.Equal(key.photoInstanceId, escaped.GetProperty("photoInstanceId").GetGuid());
        Assert.Equal(35.30, escaped.GetProperty("latitude").GetDouble(), 6);
        Assert.Empty(s.Provider.Credentials);
    }
}
