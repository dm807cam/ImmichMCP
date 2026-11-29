using System.Net;
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using RichardSzalay.MockHttp;
using ImmichMCP.Models.Assets;
using ImmichMCP.Tests.Fixtures;
using ImmichMCP.Tests.Services;
using ImmichMCP.Tools;

namespace ImmichMCP.Tests.Tools;

public class SimilarToolsTests
{
    private const string Sharp = "a1a1a1a1-0000-4000-8000-000000000001";
    private const string Blurry = "a1a1a1a1-0000-4000-8000-000000000002";
    private const string Ok = "a1a1a1a1-0000-4000-8000-000000000003";

    private static Asset[] BeachSeries() =>
    [
        SimilarShotsTests.Shot(Blurry, 0, ThumbHashSamples.BeachA, fileSize: 2_000_000),
        SimilarShotsTests.Shot(Sharp, 3, ThumbHashSamples.BeachB, fileSize: 3_500_000),
        SimilarShotsTests.Shot(Ok, 6, ThumbHashSamples.BeachC, fileSize: 3_000_000),
    ];

    private static void MockAssets(MockHttpMessageHandler handler, IEnumerable<Asset> assets)
    {
        foreach (var asset in assets)
        {
            handler.When(HttpMethod.Get, $"*/api/assets/{asset.Id}").Respond("application/json", TestFixtures.ToJson(asset));
        }
    }

    [Fact]
    public async Task List_FindsSeries_AndReturnsSelection()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        string? body = null;
        handler.When(HttpMethod.Post, "*/api/search/metadata")
            .With(r => { body = r.Content!.ReadAsStringAsync().Result; return true; })
            .Respond("application/json", TestFixtures.ToJson(CleanupFixtures.SearchResponse(
                BeachSeries().Append(SimilarShotsTests.Shot("lonely", 600, ThumbHashSamples.Room)))));

        var response = await SimilarTools.List(client, takenAfter: "2025-07-01");

        using var json = JsonDocument.Parse(response);
        var result = json.RootElement.GetProperty("result");
        var series = result.GetProperty("series");
        series.GetArrayLength().Should().Be(1);
        series[0].GetProperty("best").GetProperty("id").GetString().Should().Be(Sharp);
        series[0].GetProperty("selection").GetString().Should().Be($"{Sharp}:{Ok},{Blurry}");
        series[0].GetProperty("review_asset_ids").GetString().Should().Be($"{Blurry},{Sharp},{Ok}");
        result.GetProperty("selections").GetString().Should().Be($"{Sharp}:{Ok},{Blurry}");
        result.GetProperty("summary").GetProperty("complete").GetBoolean().Should().BeTrue();
        result.GetProperty("summary").GetProperty("suggested_for_deletion").GetInt32().Should().Be(2);

        body.Should().Contain("\"order\":\"asc\"").And.Contain("\"withPeople\":true").And.Contain("\"type\":\"IMAGE\"");
    }

    [Fact]
    public async Task List_DropsSeriesThatMayContinue_AndReturnsCursor()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        handler.When(HttpMethod.Post, "*/api/search/metadata")
            .Respond("application/json", TestFixtures.ToJson(CleanupFixtures.SearchResponse(BeachSeries(), nextPage: "2")));

        var response = await SimilarTools.List(client, maxScan: 3);

        using var json = JsonDocument.Parse(response);
        var summary = json.RootElement.GetProperty("result").GetProperty("summary");
        summary.GetProperty("series_count").GetInt32().Should().Be(0);
        summary.GetProperty("complete").GetBoolean().Should().BeFalse();
        DateTime.Parse(summary.GetProperty("continue_taken_after").GetString()!).ToUniversalTime()
            .Should().BeCloseTo(new DateTime(2025, 7, 12, 18, 30, 0, DateTimeKind.Utc), TimeSpan.FromMilliseconds(5));
    }

    [Fact]
    public async Task Review_ReturnsLabelledInlineImages()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        var series = BeachSeries();
        MockAssets(handler, series);
        handler.When(HttpMethod.Get, "*/api/assets/*/thumbnail")
            .WithQueryString("size", "thumbnail")
            .Respond(HttpStatusCode.OK, "image/webp", new MemoryStream([1, 2, 3]));

        var result = await SimilarTools.Review(client, string.Join(",", series.Select(a => a.Id)));

        result.IsError.Should().NotBe(true);
        result.Content.OfType<ImageContentBlock>().Should().HaveCount(3);
        result.Content.OfType<ImageContentBlock>().Should().OnlyContain(i => i.MimeType == "image/webp");
        var labels = result.Content.OfType<TextContentBlock>().Skip(1).Select(t => t.Text).ToList();
        labels.Should().HaveCount(3);
        labels[0].Should().StartWith("Photo 1:").And.Contain(Blurry);

        using var header = JsonDocument.Parse(result.Content.OfType<TextContentBlock>().First().Text);
        header.RootElement.GetProperty("result").GetProperty("photos")[1].GetProperty("technical_score").GetDouble().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Review_RejectsTooManyAssets()
    {
        var (client, _) = MockHttpClientFactory.CreateMockClient();

        var result = await SimilarTools.Review(client, string.Join(",", Enumerable.Range(0, 13).Select(i => $"id{i}")));

        result.IsError.Should().BeTrue();
    }

    [Fact]
    public async Task Resolve_WithoutConfirm_PreviewsAndChangesNothing()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        MockAssets(handler, BeachSeries());
        var bulk = handler.When(HttpMethod.Put, "*/api/assets").Respond(HttpStatusCode.NoContent);

        var response = await SimilarTools.Resolve(client, $"{Sharp}:{Ok},{Blurry}");

        using var json = JsonDocument.Parse(response);
        var error = json.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("CONFIRMATION_REQUIRED");
        error.GetProperty("details").GetProperty("affected_photo_count").GetInt32().Should().Be(2);
        error.GetProperty("details").GetProperty("reclaimable_bytes").GetInt64().Should().Be(5_000_000);
        handler.GetMatchCount(bulk).Should().Be(0);
    }

    [Fact]
    public async Task Resolve_Trash_GroupsSeriesThenResolvesWithMerge()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        MockAssets(handler, BeachSeries());
        string? bulkBody = null;
        string? resolveBody = null;
        handler.When(HttpMethod.Put, "*/api/assets")
            .With(r => { bulkBody = r.Content!.ReadAsStringAsync().Result; return true; })
            .Respond(HttpStatusCode.NoContent);
        handler.When(HttpMethod.Post, "*/api/duplicates/resolve")
            .With(r => { resolveBody = r.Content!.ReadAsStringAsync().Result; return true; })
            .Respond(_ =>
            {
                using var doc = JsonDocument.Parse(resolveBody!);
                var id = doc.RootElement.GetProperty("groups")[0].GetProperty("duplicateId").GetString();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""[{"id":"{{id}}","success":true}]""", System.Text.Encoding.UTF8, "application/json")
                };
            });

        var response = await SimilarTools.Resolve(client, $"{Sharp}:{Ok},{Blurry}", confirm: true);

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue();
        json.RootElement.GetProperty("result").GetProperty("applied_series").GetInt32().Should().Be(1);

        using var bulk = JsonDocument.Parse(bulkBody!);
        var duplicateId = bulk.RootElement.GetProperty("duplicateId").GetString();
        Guid.TryParse(duplicateId, out _).Should().BeTrue();
        bulk.RootElement.GetProperty("ids").GetArrayLength().Should().Be(3);

        using var resolve = JsonDocument.Parse(resolveBody!);
        var group = resolve.RootElement.GetProperty("groups")[0];
        group.GetProperty("duplicateId").GetString().Should().Be(duplicateId);
        group.GetProperty("keepAssetIds").EnumerateArray().Select(e => e.GetString()).Should().Equal(Sharp);
        group.GetProperty("trashAssetIds").EnumerateArray().Select(e => e.GetString()).Should().Equal(Ok, Blurry);
    }

    [Fact]
    public async Task Resolve_Trash_DismissesAdHocGroup_WhenResolveFails()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        MockAssets(handler, BeachSeries());
        handler.When(HttpMethod.Put, "*/api/assets").Respond(HttpStatusCode.NoContent);
        handler.When(HttpMethod.Post, "*/api/duplicates/resolve").Respond("application/json", "[]");
        var dismiss = handler.When(HttpMethod.Delete, "*/api/duplicates").Respond(HttpStatusCode.NoContent);

        var response = await SimilarTools.Resolve(client, $"{Sharp}:{Ok},{Blurry}", confirm: true);

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("result").GetProperty("failed").GetArrayLength().Should().Be(1);
        handler.GetMatchCount(dismiss).Should().Be(1);
    }

    [Fact]
    public async Task Resolve_Stack_PutsKeeperFirst_AndDeletesNothing()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        MockAssets(handler, BeachSeries());
        string? stackBody = null;
        handler.When(HttpMethod.Post, "*/api/stacks")
            .With(r => { stackBody = r.Content!.ReadAsStringAsync().Result; return true; })
            .Respond("application/json", $$"""{"id":"stack-1","primaryAssetId":"{{Sharp}}"}""");
        var delete = handler.When(HttpMethod.Delete, "*/api/assets").Respond(HttpStatusCode.NoContent);
        var resolve = handler.When(HttpMethod.Post, "*/api/duplicates/resolve").Respond("application/json", "[]");

        var response = await SimilarTools.Resolve(client, $"{Sharp}:{Ok},{Blurry}", action: "stack", confirm: true);

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("result").GetProperty("applied")[0].GetProperty("stack_id").GetString().Should().Be("stack-1");
        using var sent = JsonDocument.Parse(stackBody!);
        sent.RootElement.GetProperty("assetIds").EnumerateArray().Select(e => e.GetString()).Should().Equal(Sharp, Ok, Blurry);
        handler.GetMatchCount(delete).Should().Be(0);
        handler.GetMatchCount(resolve).Should().Be(0);
    }

    [Fact]
    public async Task Resolve_RefusesWhenAnAssetIsMissing()
    {
        var (client, handler) = MockHttpClientFactory.CreateMockClient();
        MockAssets(handler, BeachSeries().Take(2));
        handler.When(HttpMethod.Get, $"*/api/assets/{Ok}").Respond(HttpStatusCode.NotFound);

        var response = await SimilarTools.Resolve(client, $"{Sharp}:{Ok},{Blurry}", confirm: true);

        using var json = JsonDocument.Parse(response);
        json.RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("NOT_FOUND");
    }

    [Theory]
    [InlineData("", "required")]
    [InlineData("abc", "expected")]
    [InlineData("a:", "no other photos")]
    [InlineData("a:b;b:c", "more than once")]
    [InlineData("a:b,a", "more than once")]
    public void TryParseSelections_RejectsInvalidInput(string input, string message)
    {
        SimilarTools.TryParseSelections(input, out _, out var error).Should().BeFalse();
        error.Should().Contain(message);
    }

    [Fact]
    public void TryParseSelections_ParsesMultipleSeries()
    {
        SimilarTools.TryParseSelections(" a : b, c ; d:e ", out var selections, out _).Should().BeTrue();
        selections.Should().HaveCount(2);
        selections[0].Keep.Should().Be("a");
        selections[0].Others.Should().Equal("b", "c");
        selections[1].Others.Should().Equal("e");
    }
}
