using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Wayfarer.Services.TripMetadataReceipts;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Published lifecycle request and effect-page framing fixtures.</summary>
public sealed class TripLifecycleWireTests
{
    private const string Trip = "12345678-1234-4234-8234-123456789abc";
    private const string Instance = "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee";
    private const string Version = """{"receiptContract":"trip-lifecycle-receipt-1","sourceA":"12345678-1234-4234-8234-123456789abc"}""";
    private const string Create = "receiptContract=trip-lifecycle-receipt-1&Name=%CE%91%CE%B8%CE%AE%CE%BD%CE%B1&IsPublic=true&IsPublic=false";
    private static readonly string[] CreateFields =
        ["receiptContract", "Id", "Name", "Notes", "IsPublic", "ShareProgressEnabled", "CenterLat", "CenterLon", "Zoom", "CoverImageUrl", "submitAction"];

    /// <summary>Preserves the exact JSON body and adapter in the contract's published digest.</summary>
    [Theory]
    [InlineData("version", "web", Trip, Version, "e7f7b2c60f9b58e6ff0e3e481413afe9caeb3e547b07f0427ab893d5fd916b08")]
    [InlineData("version", "web", Trip, """{"receiptContract":"trip-lifecycle-receipt-1","sourceA":"12345678-1234-4234-8234-123456789abc","keepOwnBasePlanning":false}""",
        "8952b3883e45755d0ba21ede1d7c4fbbae570042dde4d89d97b40dbd5adc430b")]
    [InlineData("version", "web", Trip, Version + " ", "e829366d654dcccbd4f4fe7e05ad3794fa2b4ee25426bd85b6c80c0980db3c97")]
    [InlineData("version", "bearer", Trip, Version, "dcd1c132de9f20cc7c71fe8c3fbd20f56cd68dcccd36c333072ca4de32b3a15b")]
    [InlineData("compose-finish", "web", Trip, """{"receiptContract":"trip-lifecycle-receipt-1","compositionId":"12345678-1234-4234-8234-123456789abc"}""",
        "ffaa12cb53c290ebc8d4ce5d09249caa983c1a3c30a5b4c7190e7d176af64c68")]
    [InlineData("private-create", "bearer", null, """{"receiptContract":"trip-lifecycle-receipt-1","name":"Athens","notes":null}""",
        "278e774dfa8b5f6783fb0f8093a6c2d4ba77aa8dec1186082b0ac0b5b221430b")]
    public void JSON_UsesPublishedFraming(string kind, string adapter, string? scope, string body, string expected) =>
        Assert.Equal("sha256:" + expected, TripLifecycleWire.Digest(kind, adapter, "owner-a", "json",
            scope == null ? [] : [Guid.Parse(scope)], Encoding.UTF8.GetBytes(body)));

    /// <summary>Preserves decoded text, checkbox order, submitter and explicit empty fields.</summary>
    [Theory]
    [InlineData(Create + "&submitAction=save", "d25967ead2d7e8822f307dec9d71e2a67663310da6fb20adcf6b7ead8f460987")]
    [InlineData(Create + "&submitAction=save-edit", "f41da429a51a37a712553f09d15be7671dcf87f101e4711c761d03348ba1dff8")]
    [InlineData(Create + "&submitAction=save-edit&Notes=", "a9e8dea55e2836d1af4df3bb1208a66da764c7bae4e12b5457ed5d9fcb4ff06f")]
    [InlineData("receiptContract=trip-lifecycle-receipt-1&IsPublic=true&submitAction=save-edit&Name=Αθήνα",
        "93ca5fde42192b33ea67a49bcb59321aa5fbae9be8015af376bc129c42c7a31f")]
    public async Task CreateForm_UsesPublishedFraming(string body, string expected)
    {
        var form = await ReadFormAsync(body, CreateFields);
        Assert.True(form.Checkbox("IsPublic"));
        Assert.Equal("sha256:" + expected, TripLifecycleWire.Digest("trip-create", "web", "owner-a", "form", [], form.Frames(CreateFields)));
    }

    /// <summary>Binds list versus ordinary Delete continuation to the frozen confirmed root lifetime.</summary>
    [Theory]
    [InlineData("list", "f179827cebf88374f4dd552188071a81e0c7bd713ad77b1f2fe3aac5834bf371")]
    [InlineData("index", "4c3fe82bfb1078df8c811a1b83be393477539dd0762a1665de460dd9c1de41b5")]
    public async Task DeleteForm_UsesPublishedFraming(string continuation, string expected)
    {
        string[] fields = ["receiptContract", "id", "tripInstanceId", "returnMode"];
        var form = await ReadFormAsync($"receiptContract={TripLifecycleWire.Contract}&id={Trip}&tripInstanceId={Instance}&returnMode={continuation}", fields);
        Assert.Equal("sha256:" + expected, TripLifecycleWire.Digest("trip-delete", "web", "owner-a", "form",
            [Guid.Parse(Trip), Guid.Parse(Instance)], form.Frames(fields)));
    }

    /// <summary>Hashes the exact arrays in page order as published.</summary>
    [Fact]
    public void Manifest_UsesPublishedFraming()
    {
        var zero = """[{"kind":"region","id":"12345678-1234-4234-8234-123456789abc"}]"""u8.ToArray();
        var one = """[{"kind":"place","id":"aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee"}]"""u8.ToArray();
        Assert.Equal("sha256:3374478f69dcd4772c5635854789aa527e390727d48a457f86828b140ca7dc4a", TripLifecyclePages.Digest([zero, one]));
    }

    /// <summary>Frames exact multipart bytes, mode presence and transmitted choice order without the MIME boundary.</summary>
    [Theory]
    [InlineData("web", null, false, false, "d33370ecac9a9faadbb6e0a0b9ba2583fedd617cc2777c9c03fe606ea0dd06a7")]
    [InlineData("web", "Auto", false, false, "1435d83619501528123c75bcc265459d19e2b71b3133de00ade46bb1cd63b2a7")]
    [InlineData("web", "Auto", true, false, "e4731b2adc86f98556a009449e14a217b5adb1cfdf7be33f9bef47b7c2a0db3d")]
    [InlineData("web", "Upsert", false, false, "c075e0ba42c0bfec1752005dad202cca99e613e430e924cba3df7420407b5ddd")]
    [InlineData("web", "Upsert", false, true, "0644de8ffc921ad0166ae17081ad224b434f50eb6e735d657490ffece105b4e0")]
    [InlineData("bearer", "Upsert", false, false, "bb70a403d9e626fa9ea07bc96a4399200976a2c6338aa196d70151f40bb29602")]
    public async Task Multipart_UsesPublishedFraming(string adapter, string? mode, bool newline, bool reverse, string digest)
    {
        const string file = """<kml xmlns="http://www.opengis.net/kml/2.2"><Document><name>Αθήνα</name></Document></kml>""";
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(TripLifecycleWire.Contract), "receiptContract");
        if (mode != null) form.Add(new StringContent(mode), "mode");
        if (mode == "Upsert")
        {
            form.Add(new StringContent(Trip), "targetTripId");
            form.Add(new StringContent("review-A"), "reviewToken");
            form.Add(new StringContent(reverse ? "choice-C" : "choice-B"), "choices");
            form.Add(new StringContent(reverse ? "choice-B" : "choice-C"), "choices");
        }
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(file + (newline ? "\n" : ""))), "file", "unbound.kml");
        var context = new DefaultHttpContext();
        context.Request.ContentType = form.Headers.ContentType!.ToString();
        context.Request.Body = await form.ReadAsStreamAsync();
        var frozen = await TripLifecycleMultipart.ReadAsync(context.Request, new FormOptions(), default);
        Assert.Equal("sha256:" + digest,
            TripLifecycleWire.Digest("kml-import", adapter, "owner-a", "multipart", [frozen.Target], frozen.Frames));
    }

    /// <summary>Feeds an exact form body to the production wire parser.</summary>
    private static async Task<TripLifecycleForm> ReadFormAsync(string body, string[] fields)
    {
        var context = new DefaultHttpContext();
        context.Request.ContentType = "application/x-www-form-urlencoded";
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Request.Body = stream;
        return await TripLifecycleForm.ReadAsync(context.Request, new FormOptions(), fields, default);
    }
}
