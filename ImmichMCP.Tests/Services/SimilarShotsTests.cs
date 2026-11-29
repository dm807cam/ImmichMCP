using FluentAssertions;
using ImmichMCP.Models.Assets;
using ImmichMCP.Services.Cleanup;
using ImmichMCP.Tests.Fixtures;

namespace ImmichMCP.Tests.Services;

public class SimilarShotsTests
{
    private static readonly DateTime T0 = new(2025, 7, 12, 18, 30, 0, DateTimeKind.Utc);

    internal static Asset Shot(string id, int secondsAfterStart, string thumbhash, long fileSize = 3_000_000,
        bool isFavorite = false, int? rating = null, string exposure = "1/250", int iso = 100, int people = 0,
        double? lat = null, double? lon = null)
    {
        var photo = CleanupFixtures.Photo(id, $"IMG_{id}.JPG", 4032, 3024, fileSize, isFavorite: isFavorite, rating: rating);
        return photo with
        {
            FileCreatedAt = T0.AddSeconds(secondsAfterStart),
            Thumbhash = thumbhash,
            People = Enumerable.Range(0, people).Select(i => new PersonFace { Id = $"p{i}", Name = $"Person {i}" }).ToList(),
            ExifInfo = photo.ExifInfo! with { ExposureTime = exposure, Iso = iso, Latitude = lat, Longitude = lon }
        };
    }

    [Fact]
    public void GroupsShotsOfTheSameSceneTakenSecondsApart()
    {
        var assets = new[]
        {
            Shot("a", 0, ThumbHashSamples.BeachA),
            Shot("b", 4, ThumbHashSamples.BeachB),
            Shot("c", 9, ThumbHashSamples.BeachC),
            Shot("room1", 300, ThumbHashSamples.Room),
        };

        var series = SimilarShots.FindSeries(assets);

        series.Should().ContainSingle();
        series[0].Assets.Select(a => a.Id).Should().Equal("a", "b", "c");
        series[0].SeriesId.Should().Be("a");
        series[0].MinSimilarity.Should().BeGreaterThan(0.8);
    }

    [Fact]
    public void SplitsWhenTheSceneChanges_EvenWithinTheTimeWindow()
    {
        var assets = new[]
        {
            Shot("a", 0, ThumbHashSamples.BeachA),
            Shot("b", 3, ThumbHashSamples.BeachB),
            Shot("r1", 6, ThumbHashSamples.Room),
            Shot("r2", 8, ThumbHashSamples.Room),
        };

        var series = SimilarShots.FindSeries(assets);

        series.Select(s => s.Assets.Select(a => a.Id).ToArray())
            .Should().BeEquivalentTo(new[] { new[] { "a", "b" }, new[] { "r1", "r2" } }, o => o.WithStrictOrdering());
    }

    [Fact]
    public void SplitsOnTimeGapAndMaxSpan()
    {
        var gap = SimilarShots.FindSeries([Shot("a", 0, ThumbHashSamples.BeachA), Shot("b", 45, ThumbHashSamples.BeachB)]);
        gap.Should().BeEmpty();

        var chain = Enumerable.Range(0, 10).Select(i => Shot($"s{i}", i * 25, ThumbHashSamples.BeachA)).ToArray();
        var spans = SimilarShots.FindSeries(chain, new SimilarSeriesOptions { MaxSpan = TimeSpan.FromSeconds(100) });
        spans.Should().OnlyContain(s => s.End - s.Start <= TimeSpan.FromSeconds(100));
        spans.Sum(s => s.Assets.Count).Should().Be(10);
    }

    [Fact]
    public void SplitsWhenGpsIsFarApart()
    {
        var series = SimilarShots.FindSeries(
        [
            Shot("a", 0, ThumbHashSamples.BeachA, lat: 43.0, lon: 5.0),
            Shot("b", 5, ThumbHashSamples.BeachB, lat: 43.01, lon: 5.0), // ~1.1 km away
        ]);

        series.Should().BeEmpty();
    }

    [Fact]
    public void SkipsStackedScreenshotsAndAssetsWithoutThumbhash()
    {
        var stacked = Shot("a", 0, ThumbHashSamples.BeachA) with { Stack = new AssetStack { Id = "st", PrimaryAssetId = "a", AssetCount = 2 } };
        var noHash = Shot("b", 2, ThumbHashSamples.BeachB) with { Thumbhash = null };
        var screenshot = CleanupFixtures.Screen("s1", "Screenshot_1.png", 1080, 2400) with { FileCreatedAt = T0.AddSeconds(3), Thumbhash = ThumbHashSamples.BeachA };
        var screenshot2 = CleanupFixtures.Screen("s2", "Screenshot_2.png", 1080, 2400) with { FileCreatedAt = T0.AddSeconds(4), Thumbhash = ThumbHashSamples.BeachA };

        SimilarShots.FindSeries([stacked, noHash, screenshot, screenshot2]).Should().BeEmpty();
    }

    [Fact]
    public void Recommend_PrefersSharpestShot_ByDetailPerPixel()
    {
        var series = SimilarShots.FindSeries(
        [
            Shot("blurry", 0, ThumbHashSamples.BeachA, fileSize: 2_100_000),
            Shot("sharp", 3, ThumbHashSamples.BeachB, fileSize: 3_400_000),
            Shot("ok", 6, ThumbHashSamples.BeachC, fileSize: 3_000_000),
        ])[0];

        var rec = SimilarShots.Recommend(series);

        rec.Best.Asset.Id.Should().Be("sharp");
        rec.Best.Reasons.Should().Contain(r => r.StartsWith("most fine detail"));
        rec.Others.Single(o => o.Asset.Id == "blurry").Reasons.Should().Contain(r => r.Contains("less detail"));
        rec.Selection.Should().Be("sharp:ok,blurry");
        rec.ReclaimableBytes.Should().Be(5_100_000);
    }

    [Fact]
    public void Recommend_FavoriteWins_WithHighConfidence()
    {
        var series = SimilarShots.FindSeries(
        [
            Shot("fav", 0, ThumbHashSamples.BeachA, fileSize: 2_800_000, isFavorite: true),
            Shot("sharp", 3, ThumbHashSamples.BeachB, fileSize: 3_400_000),
        ])[0];

        var rec = SimilarShots.Recommend(series);

        rec.Best.Asset.Id.Should().Be("fav");
        rec.Confidence.Should().Be("high");
    }

    [Fact]
    public void Recommend_IsLowConfidence_WhenShotsAreTechnicallyEqual()
    {
        var series = SimilarShots.FindSeries(
        [
            Shot("a", 0, ThumbHashSamples.BeachA),
            Shot("b", 3, ThumbHashSamples.BeachB),
        ])[0];

        var rec = SimilarShots.Recommend(series);

        rec.Confidence.Should().Be("low");
        rec.Notes.Should().Contain(n => n.Contains("immich_similar_review"));
    }

    [Fact]
    public void Score_RewardsVisibleFaces_AndPenalisesSlowShutterAndHighIso()
    {
        var scored = SimilarShots.Score(
        [
            Shot("everyone", 0, ThumbHashSamples.BeachA, people: 4),
            Shot("turned", 2, ThumbHashSamples.BeachA, people: 3),
            Shot("slow", 4, ThumbHashSamples.BeachA, people: 4, exposure: "1/8", iso: 800),
        ]).ToDictionary(r => r.Asset.Id);

        scored["everyone"].Score.Should().BeGreaterThan(scored["turned"].Score);
        scored["everyone"].Score.Should().BeGreaterThan(scored["slow"].Score);
        scored["turned"].Reasons.Should().Contain(r => r.Contains("3 of 4"));
        scored["slow"].Reasons.Should().Contain(r => r.Contains("slower shutter"));
        scored["slow"].Reasons.Should().Contain(r => r.Contains("higher ISO"));
    }

    [Theory]
    [InlineData("1/250", 0.004)]
    [InlineData("1/8 s", 0.125)]
    [InlineData("0.5", 0.5)]
    [InlineData("2", 2.0)]
    [InlineData(null, null)]
    [InlineData("n/a", null)]
    public void ParseExposureSeconds(string? input, double? expected)
    {
        var value = SimilarShots.ParseExposureSeconds(input);
        if (expected is null) value.Should().BeNull();
        else value.Should().BeApproximately(expected.Value, 1e-9);
    }
}
