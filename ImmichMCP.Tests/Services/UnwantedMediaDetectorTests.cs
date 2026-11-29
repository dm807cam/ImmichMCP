using FluentAssertions;
using ImmichMCP.Services.Cleanup;
using ImmichMCP.Tests.Fixtures;

namespace ImmichMCP.Tests.Services;

public class UnwantedMediaDetectorTests
{
    [Theory]
    [InlineData("Screenshot_20240601-101010_Chrome.jpg")]
    [InlineData("Screen Shot 2024-06-01 at 10.10.10.png")]
    [InlineData("Bildschirmfoto 2024-06-01 um 10.10.10.png")]
    [InlineData("Capture d’écran 2024-06-01 101010.png")]
    public void FlagsScreenshotFileNames_WithHighConfidence(string fileName)
    {
        var asset = CleanupFixtures.Screen("s", fileName, 1080, 2400);

        var result = UnwantedMediaDetector.Evaluate(asset);

        result.Should().NotBeNull();
        result!.Category.Should().Be(UnwantedMediaDetector.Screenshot);
        result.ConfidenceLevel.Should().Be("high");
        result.Reasons.Should().Contain("file name says it is a screenshot");
    }

    [Fact]
    public void FlagsIphoneScreenshot_ByPngAndExactScreenResolution()
    {
        var asset = CleanupFixtures.Screen("s", "IMG_4821.PNG", 1179, 2556);

        var result = UnwantedMediaDetector.Evaluate(asset);

        result!.Category.Should().Be(UnwantedMediaDetector.Screenshot);
        result.ConfidenceLevel.Should().Be("medium");
        result.Reasons.Should().Contain(r => r.StartsWith("exact device screen resolution"));
    }

    [Fact]
    public void FlagsScreenshotsFolder()
    {
        var asset = CleanupFixtures.Screen("s", "IMG_1.jpg", 1000, 1000, path: "/storage/DCIM/Screenshots/IMG_1.jpg");

        UnwantedMediaDetector.Evaluate(asset)!.ConfidenceLevel.Should().Be("high");
    }

    [Fact]
    public void IgnoresRealCameraPhoto_EvenWithScreenLikeShapeAndClipHit()
    {
        var photo = CleanupFixtures.Photo("p", "IMG_0001.PNG", 1080, 2400, 2_000_000, mimeType: "image/png");

        var result = UnwantedMediaDetector.Evaluate(photo, semanticHits:
            [new SemanticHit(UnwantedMediaDetector.Screenshot, "a screenshot of a phone screen")]);

        result.Should().BeNull();
    }

    [Fact]
    public void NormalCameraPhoto_IsNotACandidate()
    {
        var photo = CleanupFixtures.Photo("p", "IMG_0001.HEIC", 4032, 3024, 3_000_000, withGps: true);

        UnwantedMediaDetector.Evaluate(photo).Should().BeNull();
    }

    [Theory]
    [InlineData("RPReplay_Final1717236000.MP4")]
    [InlineData("ScreenRecording_06-01-2024 10-10-10_1.MP4")]
    [InlineData("Bildschirmaufnahme 2024-06-01 um 10.10.10.mov")]
    public void FlagsScreenRecordings(string fileName)
    {
        var video = CleanupFixtures.Photo("v", fileName, 886, 1920, 20_000_000, make: null, model: null, type: "VIDEO");

        var result = UnwantedMediaDetector.Evaluate(video);

        result!.Category.Should().Be(UnwantedMediaDetector.ScreenRecording);
        result.ConfidenceLevel.Should().Be("high");
    }

    [Fact]
    public void MessengerImages_AreReviewSuggestions_NeverHighConfidence()
    {
        var wa = CleanupFixtures.Photo("w", "IMG-20240601-WA0007.jpg", 1600, 1200, 180_000,
            make: null, model: null, withDate: false, path: "/storage/WhatsApp/Media/WhatsApp Images/IMG-20240601-WA0007.jpg");

        var result = UnwantedMediaDetector.Evaluate(wa);

        result!.Category.Should().Be(UnwantedMediaDetector.Messaging);
        result.ConfidenceLevel.Should().Be("medium");
        result.Confidence.Should().BeLessThanOrEqualTo(0.8);
    }

    [Fact]
    public void FlagsTinyGifsAsLowQuality()
    {
        var gif = CleanupFixtures.Photo("g", "funny.gif", 240, 240, 400_000, make: null, model: null, withDate: false, mimeType: "image/gif");

        var result = UnwantedMediaDetector.Evaluate(gif);

        result!.Category.Should().Be(UnwantedMediaDetector.LowQuality);
        result.ConfidenceLevel.Should().Be("medium");
    }

    [Fact]
    public void MemeNeedsClipEvidence_AndIsBoostedByMessengerOrigin()
    {
        var image = CleanupFixtures.Photo("m", "IMG-20240601-WA0001.jpg", 1080, 1080, 120_000, make: null, model: null, withDate: false);

        var withoutClip = UnwantedMediaDetector.Evaluate(image, [UnwantedMediaDetector.Meme]);
        var withClip = UnwantedMediaDetector.Evaluate(image, [UnwantedMediaDetector.Meme],
            [new SemanticHit(UnwantedMediaDetector.Meme, "an internet meme with a text caption")]);

        withoutClip.Should().BeNull();
        withClip!.Category.Should().Be(UnwantedMediaDetector.Meme);
        withClip.Confidence.Should().BeGreaterThanOrEqualTo(UnwantedMediaDetector.MediumThreshold);
    }

    [Fact]
    public void DocumentFileName_IsLowConfidenceEvenWithCameraExif()
    {
        var doc = CleanupFixtures.Photo("d", "Rechnung_2024.jpg", 4032, 3024, 2_000_000);

        var result = UnwantedMediaDetector.Evaluate(doc);

        result!.Category.Should().Be(UnwantedMediaDetector.Document);
        result.ConfidenceLevel.Should().Be("low");
    }

    [Fact]
    public void RespectsEnabledCategories()
    {
        var asset = CleanupFixtures.Screen("s", "Screenshot_1.png", 1080, 2400);

        UnwantedMediaDetector.Evaluate(asset, [UnwantedMediaDetector.Messaging]).Should().BeNull();
    }

    [Fact]
    public void AddsCurationNotes()
    {
        var asset = CleanupFixtures.Screen("s", "Screenshot_1.png", 1080, 2400) with { IsFavorite = true };

        UnwantedMediaDetector.Evaluate(asset)!.Reasons.Should().Contain("note: marked as favorite");
    }
}
