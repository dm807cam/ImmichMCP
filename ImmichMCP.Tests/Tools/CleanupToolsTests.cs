using System.Net;
using System.Text.Json;
using FluentAssertions;
using RichardSzalay.MockHttp;
using ImmichMCP.Tests.Fixtures;
using ImmichMCP.Tools;

namespace ImmichMCP.Tests.Tools;

public class CleanupToolsTests
{
    [Fact]
    public async Task Candidates_CombinesProbesScanAndExcludesCuratedAndCameraPhotos()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();

        var named = CleanupFixtures.Screen("named", "Screenshot_20240601-101010.png", 1080, 2400);
        var favoriteScreenshot = CleanupFixtures.Screen("fav", "Screenshot_20240602-101010.png", 1080, 2400) with { IsFavorite = true };
        var iphone = CleanupFixtures.Screen("iphone", "IMG_4821.PNG", 1179, 2556);
        var camera = CleanupFixtures.Photo("camera", "IMG_0001.HEIC", 4032, 3024, 3_000_000);

        var metadataBodies = new List<string>();
        handler.When(HttpMethod.Post, "*/api/search/metadata")
            .WithPartialContent("\"originalFileName\":\"screenshot\"")
            .Respond("application/json", TestFixtures.ToJson(CleanupFixtures.SearchResponse([named, favoriteScreenshot])));
        var folderProbe = handler.When(HttpMethod.Post, "*/api/search/metadata")
            .WithPartialContent("\"originalPath\":\"/screenshots/\"")
            .Respond("application/json", TestFixtures.ToJson(CleanupFixtures.SearchResponse([])));
        handler.When(HttpMethod.Post, "*/api/search/metadata")
            .WithPartialContent("originalPath")
            .Respond("application/json", TestFixtures.ToJson(CleanupFixtures.SearchResponse([])));
        handler.When(HttpMethod.Post, "*/api/search/metadata")
            .With(req =>
            {
                var body = req.Content!.ReadAsStringAsync().Result;
                metadataBodies.Add(body);
                return !body.Contains("originalFileName") && !body.Contains("originalPath");
            })
            .Respond("application/json", TestFixtures.ToJson(CleanupFixtures.SearchResponse([iphone, camera, named])));
        handler.When(HttpMethod.Post, "*/api/search/metadata")
            .Respond("application/json", TestFixtures.ToJson(CleanupFixtures.SearchResponse([])));
        handler.When(HttpMethod.Post, "*/api/search/smart")
            .Respond(HttpStatusCode.InternalServerError, "application/json", """{"message":"Machine learning is disabled"}""");

        var response = await CleanupTools.Candidates(client, categories: "screenshot");

        using var json = JsonDocument.Parse(response);
        var root = json.RootElement;
        root.GetProperty("ok").GetBoolean().Should().BeTrue();
        var result = root.GetProperty("result");
        var ids = result.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("id").GetString()).ToList();
        ids.Should().Equal("named", "iphone"); // ordered by confidence; camera photo and favorite excluded
        result.GetProperty("suggested_delete_asset_ids").GetArrayLength().Should().Be(2);

        var summary = result.GetProperty("summary");
        summary.GetProperty("scanned_assets").GetInt32().Should().Be(3);
        summary.GetProperty("scan_complete").GetBoolean().Should().BeTrue();
        summary.GetProperty("by_category").GetProperty("screenshot").GetProperty("high").GetInt32().Should().Be(1);

        var warnings = root.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        warnings.Should().Contain(w => w!.StartsWith("Smart search unavailable"));
        warnings.Should().Contain(w => w!.Contains("favorite"));

        metadataBodies.Should().Contain(b => b.Contains("\"type\":\"IMAGE\"") && b.Contains("\"withExif\":true"));
        handler.GetMatchCount(folderProbe).Should().Be(1, "the /screenshots/ folder probe runs exactly once");
    }

    [Fact]
    public async Task Candidates_ReportsNextScanPage_WhenScanBudgetExhausted()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        var screens = Enumerable.Range(0, CleanupTools.ScanPageSize)
            .Select(i => CleanupFixtures.Screen($"s{i}", $"IMG_{i}.PNG", 1179, 2556))
            .ToList();

        handler.When(HttpMethod.Post, "*/api/search/metadata")
            .WithPartialContent("originalFileName")
            .Respond("application/json", TestFixtures.ToJson(CleanupFixtures.SearchResponse([])));
        handler.When(HttpMethod.Post, "*/api/search/metadata")
            .WithPartialContent("originalPath")
            .Respond("application/json", TestFixtures.ToJson(CleanupFixtures.SearchResponse([])));
        handler.When(HttpMethod.Post, "*/api/search/metadata")
            .Respond("application/json", TestFixtures.ToJson(CleanupFixtures.SearchResponse(screens, nextPage: "4")));

        var response = await CleanupTools.Candidates(client, categories: "screenshot", maxScan: 500, startPage: 3,
            useSmartSearch: false, limit: 10);

        using var json = JsonDocument.Parse(response);
        var summary = json.RootElement.GetProperty("result").GetProperty("summary");
        summary.GetProperty("scan_next_page").GetInt32().Should().Be(4);
        summary.GetProperty("scan_complete").GetBoolean().Should().BeFalse();
        summary.GetProperty("candidates_total").GetInt32().Should().Be(500);
        summary.GetProperty("candidates_returned").GetInt32().Should().Be(10);
    }

    [Fact]
    public async Task Candidates_RejectsUnknownCategory()
    {
        var (client, _) = MockHttpClientFactory.CreateMockClient();

        var response = await CleanupTools.Candidates(client, categories: "screenshot,selfies");

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("ok").GetBoolean().Should().BeFalse();
        json.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Contain("selfies");
    }
}
