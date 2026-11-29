using FluentAssertions;
using ImmichMCP.Models.Duplicates;
using ImmichMCP.Services.Cleanup;
using ImmichMCP.Tests.Fixtures;

namespace ImmichMCP.Tests.Services;

public class DuplicateRankerTests
{
    [Fact]
    public void KeepsFullResolutionOriginal_OverMessengerCopy()
    {
        var original = CleanupFixtures.Photo("orig", "IMG_1234.HEIC", 4032, 3024, 3_000_000, withGps: true);
        var whatsapp = CleanupFixtures.Photo("wa", "IMG-20240601-WA0003.jpg", 1600, 1200, 210_000,
            make: null, model: null, withDate: false);

        var rec = DuplicateRanker.Recommend(new DuplicateGroup { DuplicateId = "g1", Assets = [whatsapp, original] });

        rec.Keep.Asset.Id.Should().Be("orig");
        rec.Trash.Select(t => t.Asset.Id).Should().Equal("wa");
        rec.Confidence.Should().Be(DuplicateRanker.ConfidenceHigh);
        rec.ReclaimableBytes.Should().Be(210_000);
        rec.Keep.Reasons.Should().Contain(r => r.StartsWith("highest resolution"));
        rec.Trash[0].Reasons.Should().Contain("messenger copy (re-compressed)");
        rec.Trash[0].Reasons.Should().Contain(r => r.StartsWith("no camera metadata"));
    }

    [Fact]
    public void LowConfidence_WhenTrashedCopyHasHigherResolution()
    {
        var curated = CleanupFixtures.Photo("fav", "IMG_1.jpg", 3000, 2000, 2_000_000,
            withGps: true, isFavorite: true, rating: 5);
        var bigger = CleanupFixtures.Photo("big", "IMG_2.jpg", 4000, 3000, 2_100_000);

        var rec = DuplicateRanker.Recommend(new DuplicateGroup { DuplicateId = "g", Assets = [curated, bigger] });

        rec.Keep.Asset.Id.Should().Be("fav");
        rec.Confidence.Should().Be(DuplicateRanker.ConfidenceLow);
        rec.Warnings.Should().Contain(w => w.Contains("higher resolution"));
    }

    [Fact]
    public void PenalisesCopyFileNames()
    {
        var a = CleanupFixtures.Photo("a", "IMG_1234 (1).jpg", 4032, 3024, 3_000_000);
        var b = CleanupFixtures.Photo("b", "IMG_1234.jpg", 4032, 3024, 3_000_000);

        var rec = DuplicateRanker.Recommend(new DuplicateGroup { DuplicateId = "g", Assets = [a, b] });

        rec.Keep.Asset.Id.Should().Be("b");
        rec.Trash[0].Reasons.Should().Contain("file name looks like a copy");
    }

    [Theory]
    [InlineData("DSC_12.jpg", false)]
    [InlineData("PXL_20240601_101010123.jpg", false)]
    [InlineData("IMG_1234-1.jpg", true)]
    [InlineData("Foto - Kopie.jpg", true)]
    [InlineData("photo copy.jpg", true)]
    [InlineData("IMG_0001 (2).jpg", true)]
    public void CopyMarkerDetection(string fileName, bool isCopy)
    {
        var asset = CleanupFixtures.Photo("x", fileName, 100, 100, 100);
        var other = CleanupFixtures.Photo("y", "other.jpg", 100, 100, 100);

        var scored = DuplicateRanker.Score(new DuplicateGroup { DuplicateId = "g", Assets = [asset, other] });

        scored.Single(s => s.Asset.Id == "x").Reasons.Contains("file name looks like a copy").Should().Be(isCopy);
    }

    [Fact]
    public void NearlyIdenticalCopies_AreMediumConfidence_AndUseImmichSuggestionAsTieBreaker()
    {
        var a = CleanupFixtures.Photo("a", "a.jpg", 4032, 3024, 3_000_000);
        var b = CleanupFixtures.Photo("b", "b.jpg", 4032, 3024, 3_000_000);

        var rec = DuplicateRanker.Recommend(new DuplicateGroup
        {
            DuplicateId = "g",
            Assets = [a, b],
            SuggestedKeepAssetIds = ["b"]
        });

        rec.Keep.Asset.Id.Should().Be("b");
        rec.Confidence.Should().Be(DuplicateRanker.ConfidenceMedium);
        rec.Warnings.Should().Contain(w => w.Contains("nearly identical"));
    }

    [Fact]
    public void WarnsWhenMotionPartWouldBeLost()
    {
        var still = CleanupFixtures.Photo("still", "IMG_1.jpg", 4032, 3024, 5_000_000);
        var live = CleanupFixtures.Photo("live", "IMG_1.HEIC", 3024, 2268, 1_500_000, livePhotoVideoId: "motion-1");

        var rec = DuplicateRanker.Recommend(new DuplicateGroup { DuplicateId = "g", Assets = [still, live] });

        rec.Keep.Asset.Id.Should().Be("still");
        rec.Confidence.Should().Be(DuplicateRanker.ConfidenceLow);
        rec.Warnings.Should().Contain(w => w.Contains("motion part"));
    }

    [Fact]
    public void PrefersRawOverJpeg_AtSameResolution()
    {
        var jpeg = CleanupFixtures.Photo("jpg", "DSC_0001.JPG", 6000, 4000, 12_000_000);
        var raw = CleanupFixtures.Photo("raw", "DSC_0001.NEF", 6000, 4000, 12_000_000);

        var rec = DuplicateRanker.Recommend(new DuplicateGroup { DuplicateId = "g", Assets = [jpeg, raw] });

        rec.Keep.Asset.Id.Should().Be("raw");
        rec.Keep.Reasons.Should().Contain("RAW original");
    }
}
