using System.Net;
using System.Text.Json;
using FluentAssertions;
using RichardSzalay.MockHttp;
using ImmichMCP.Models.Assets;
using ImmichMCP.Tests.Fixtures;
using ImmichMCP.Tools;

namespace ImmichMCP.Tests.Tools;

public class DuplicateToolsTests
{
    private const string ClearGroupId = "11111111-1111-4111-8111-111111111111";
    private const string CloseGroupId = "22222222-2222-4222-8222-222222222222";

    private static readonly Asset Original = CleanupFixtures.Photo("orig", "IMG_1234.HEIC", 4032, 3024, 3_000_000, withGps: true);
    private static readonly Asset WhatsAppCopy = CleanupFixtures.Photo("wa", "IMG-20240601-WA0003.jpg", 1600, 1200, 200_000,
        make: null, model: null, withDate: false);

    // Low-confidence: the favorite (keeper) has a lower resolution than the other copy.
    private static readonly Asset Favorite = CleanupFixtures.Photo("fav", "IMG_1.jpg", 3000, 2000, 2_000_000,
        withGps: true, isFavorite: true, rating: 5);
    private static readonly Asset Bigger = CleanupFixtures.Photo("big", "IMG_2.jpg", 4000, 3000, 2_100_000);

    private static string DuplicatesJson() => TestFixtures.ToJson(new object[]
    {
        new { duplicateId = ClearGroupId, assets = new[] { WhatsAppCopy, Original }, suggestedKeepAssetIds = new[] { "orig" } },
        new { duplicateId = CloseGroupId, assets = new[] { Favorite, Bigger }, suggestedKeepAssetIds = new[] { "big" } },
    });

    [Fact]
    public async Task List_RecommendsKeeperAndSummarisesSavings()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        handler.When(HttpMethod.Get, "*/api/duplicates").Respond("application/json", DuplicatesJson());

        var response = await DuplicateTools.List(client);

        using var json = JsonDocument.Parse(response);
        var root = json.RootElement;
        root.GetProperty("ok").GetBoolean().Should().BeTrue();
        var result = root.GetProperty("result");
        var summary = result.GetProperty("summary");
        summary.GetProperty("total_groups").GetInt32().Should().Be(2);
        summary.GetProperty("total_assets_suggested_for_deletion").GetInt32().Should().Be(2);
        summary.GetProperty("by_confidence").GetProperty("low").GetInt32().Should().Be(1);

        var groups = result.GetProperty("groups").EnumerateArray().ToList();
        // default sort: most reclaimable bytes first -> the close group (2.0 MB) before the WhatsApp group (200 KB)
        groups[0].GetProperty("duplicate_id").GetString().Should().Be(CloseGroupId);
        var clear = groups.Single(g => g.GetProperty("duplicate_id").GetString() == ClearGroupId);
        clear.GetProperty("keep").GetProperty("id").GetString().Should().Be("orig");
        clear.GetProperty("delete")[0].GetProperty("id").GetString().Should().Be("wa");
        clear.GetProperty("confidence").GetString().Should().Be("high");
        clear.GetProperty("keep").GetProperty("thumbnail_url").GetString().Should().EndWith("/api/assets/orig/thumbnail");

        result.GetProperty("page_delete_asset_ids").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo("wa", "big");
    }

    [Fact]
    public async Task List_FiltersByConfidence_AndPaginates()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        handler.When(HttpMethod.Get, "*/api/duplicates").Respond("application/json", DuplicatesJson());

        var response = await DuplicateTools.List(client, size: 1, confidence: "high,medium");

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("meta").GetProperty("total").GetInt32().Should().Be(1);
        json.RootElement.GetProperty("meta").GetProperty("next").ValueKind.Should().Be(JsonValueKind.Null);
        json.RootElement.GetProperty("result").GetProperty("groups")[0].GetProperty("duplicate_id").GetString().Should().Be(ClearGroupId);
    }

    [Fact]
    public async Task Resolve_WithoutConfirm_ReturnsPreview_AndSkipsLowConfidence()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        handler.When(HttpMethod.Get, "*/api/duplicates").Respond("application/json", DuplicatesJson());
        var resolve = handler.When(HttpMethod.Post, "*/api/duplicates/resolve").Respond("application/json", "[]");

        var response = await DuplicateTools.Resolve(client, all: true);

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("ok").GetBoolean().Should().BeFalse();
        var error = json.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("CONFIRMATION_REQUIRED");
        var details = error.GetProperty("details");
        details.GetProperty("group_count").GetInt32().Should().Be(1);
        details.GetProperty("trash_asset_count").GetInt32().Should().Be(1);
        details.GetProperty("skipped")[0].GetProperty("duplicate_id").GetString().Should().Be(CloseGroupId);
        handler.GetMatchCount(resolve).Should().Be(0);
    }

    [Fact]
    public async Task Resolve_WithConfirm_SendsKeepAndTrashIds()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        handler.When(HttpMethod.Get, "*/api/duplicates").Respond("application/json", DuplicatesJson());
        string? body = null;
        handler.When(HttpMethod.Post, "*/api/duplicates/resolve")
            .With(req => { body = req.Content!.ReadAsStringAsync().Result; return true; })
            .Respond("application/json", $$"""[{"id":"{{ClearGroupId}}","success":true}]""");

        var response = await DuplicateTools.Resolve(client, duplicateIds: ClearGroupId, confirm: true);

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue();
        json.RootElement.GetProperty("result").GetProperty("trashed_asset_ids")[0].GetString().Should().Be("wa");

        using var sent = JsonDocument.Parse(body!);
        var group = sent.RootElement.GetProperty("groups")[0];
        group.GetProperty("duplicateId").GetString().Should().Be(ClearGroupId);
        group.GetProperty("keepAssetIds").EnumerateArray().Select(e => e.GetString()).Should().Equal("orig");
        group.GetProperty("trashAssetIds").EnumerateArray().Select(e => e.GetString()).Should().Equal("wa");
    }

    [Fact]
    public async Task Resolve_ManualKeepOverridesRecommendation_ForLowConfidenceGroup()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        handler.When(HttpMethod.Get, "*/api/duplicates").Respond("application/json", DuplicatesJson());
        string? body = null;
        handler.When(HttpMethod.Post, "*/api/duplicates/resolve")
            .With(req => { body = req.Content!.ReadAsStringAsync().Result; return true; })
            .Respond("application/json", $$"""[{"id":"{{CloseGroupId}}","success":true}]""");

        var response = await DuplicateTools.Resolve(client, duplicateIds: CloseGroupId, keepAssetIds: "big", confirm: true);

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue();
        using var sent = JsonDocument.Parse(body!);
        var group = sent.RootElement.GetProperty("groups")[0];
        group.GetProperty("keepAssetIds").EnumerateArray().Select(e => e.GetString()).Should().Equal("big");
        group.GetProperty("trashAssetIds").EnumerateArray().Select(e => e.GetString()).Should().Equal("fav");
    }

    [Fact]
    public async Task Resolve_ReportsFailedGroups()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        handler.When(HttpMethod.Get, "*/api/duplicates").Respond("application/json", DuplicatesJson());
        handler.When(HttpMethod.Post, "*/api/duplicates/resolve")
            .Respond("application/json", $$"""[{"id":"{{ClearGroupId}}","success":false,"error":"no_permission","errorMessage":"No permission to delete assets"}]""");

        var response = await DuplicateTools.Resolve(client, duplicateIds: ClearGroupId, confirm: true);

        using var json = JsonDocument.Parse(response);
        var result = json.RootElement.GetProperty("result");
        result.GetProperty("resolved_groups").GetInt32().Should().Be(0);
        result.GetProperty("trashed_asset_count").GetInt32().Should().Be(0);
        result.GetProperty("failed")[0].GetProperty("error").GetString().Should().Be("no_permission");
        json.RootElement.GetProperty("warnings").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Resolve_UnknownGroup_IsReportedAndNothingSent()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        handler.When(HttpMethod.Get, "*/api/duplicates").Respond("application/json", DuplicatesJson());
        var resolve = handler.When(HttpMethod.Post, "*/api/duplicates/resolve").Respond("application/json", "[]");

        var response = await DuplicateTools.Resolve(client, duplicateIds: "00000000-0000-0000-0000-000000000000", confirm: true);

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("ok").GetBoolean().Should().BeFalse();
        json.RootElement.GetProperty("error").GetProperty("details").GetProperty("not_found")[0].GetString()
            .Should().Be("00000000-0000-0000-0000-000000000000");
        handler.GetMatchCount(resolve).Should().Be(0);
    }

    [Fact]
    public async Task Resolve_RequiresIdsOrAll()
    {
        var (client, _) = MockHttpClientFactory.CreateMockClient();

        var response = await DuplicateTools.Resolve(client);

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("VALIDATION");
    }

    [Fact]
    public async Task Dismiss_DeletesGroupingOnly()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        string? body = null;
        handler.When(HttpMethod.Delete, "*/api/duplicates")
            .With(req => { body = req.Content!.ReadAsStringAsync().Result; return true; })
            .Respond(HttpStatusCode.NoContent);

        var response = await DuplicateTools.Dismiss(client, $"{ClearGroupId},{CloseGroupId}");

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue();
        body.Should().Contain(ClearGroupId).And.Contain(CloseGroupId);
    }
}
