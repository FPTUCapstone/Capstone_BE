using FluentAssertions;

using TripMate.Application.Features.Tours.SemanticSearch;

namespace TripMate.Application.UnitTests.Tours;

public sealed class TourSemanticDocumentTests
{
    [Fact]
    public void Build_GeneratesCleanNaturalLanguageWithoutByteFraming()
    {
        var input = new TourSemanticDocumentInput(
            TourId: 101,
            Title: "  Hội An – Đà Nẵng 2N1Đ  ",
            CategoryName: "Văn hóa & Di sản",
            Destinations: ["Đà Nẵng", "Hội An", "Đà Nẵng"],
            DestinationSummary: "Đà Nẵng, Hội An",
            PoiNames: ["Bà Nà Hills", "Chùa Cầu", "Phố cổ Hội An", "Chùa Cầu"],
            Highlights: "Ngắm đèn lồng\nvà đi cáp treo Bà Nà",
            Description: "Hai ngày khám phá phố cổ Hội An về đêm và thưởng thức ẩm thực địa phương.",
            OperatorName: "Hội An Heritage Tours");

        var doc = TourSemanticDocument.Build(input);

        doc.TourId.Should().Be(101);
        doc.EmbeddingText.Should().Contain("Tour: Hội An – Đà Nẵng 2N1Đ");
        doc.EmbeddingText.Should().Contain("Loại hình: Văn hóa & Di sản");
        doc.EmbeddingText.Should().Contain("Điểm đến: Đà Nẵng, Hội An");
        doc.EmbeddingText.Should().Contain("Điểm tham quan: Bà Nà Hills, Chùa Cầu, Phố cổ Hội An");
        doc.EmbeddingText.Should().Contain("Điểm nổi bật: Ngắm đèn lồng và đi cáp treo Bà Nà");
        doc.EmbeddingText.Should().Contain("Mô tả: Hai ngày khám phá phố cổ Hội An về đêm");
        doc.EmbeddingText.Should().Contain("Nhà điều hành: Hội An Heritage Tours");
        doc.EmbeddingText.Should().NotContain("10:Hội An");
        doc.EmbeddingText.Should().NotContain("12:Đà Nẵng");
    }

    [Fact]
    public void Build_FallsBackToDestinationSummary_WhenNormalizedDestinationsAreEmpty()
    {
        var input = new TourSemanticDocumentInput(
            TourId: 202,
            Title: "Huế một ngày",
            CategoryName: null,
            Destinations: [],
            DestinationSummary: "Cố đô Huế",
            PoiNames: [],
            Highlights: null,
            Description: null,
            OperatorName: "Dev Travel");

        var doc = TourSemanticDocument.Build(input);

        doc.EmbeddingText.Should().Contain("Điểm đến: Cố đô Huế");
        doc.EmbeddingText.Should().NotContain("Loại hình:");
        doc.EmbeddingText.Should().NotContain("Điểm tham quan:");
        doc.EmbeddingText.Should().NotContain("Mô tả:");
    }

    [Fact]
    public void Fingerprint_IsOrderInvariantForSetsAndInvalidatesOnAnyFieldEdit()
    {
        var baseInput = new TourSemanticDocumentInput(
            1,
            "Tour A",
            "Biển đảo",
            ["Huế", "Đà Nẵng"],
            "Huế, Đà Nẵng",
            ["Bà Nà Hills", "Chùa Cầu"],
            "Cáp treo",
            "Mô tả ngắn",
            "Biển Xanh");

        var reordered = baseInput with
        {
            Destinations = ["Đà Nẵng", "Huế"],
            PoiNames = ["Chùa Cầu", "Bà Nà Hills"],
        };
        var editedDescription = baseInput with { Description = "Mô tả mới" };
        var editedPoi = baseInput with { PoiNames = ["Bà Nà Hills", "Cầu Rồng"] };
        var editedCategory = baseInput with { CategoryName = "Ẩm thực" };
        var editedOperator = baseInput with { OperatorName = "Miền Trung Travel" };

        var fpBase = TourSemanticDocument.Build(baseInput).Fingerprint;
        TourSemanticDocument.Build(reordered).Fingerprint.Should().Be(fpBase);
        TourSemanticDocument.Build(editedDescription).Fingerprint.Should().NotBe(fpBase);
        TourSemanticDocument.Build(editedPoi).Fingerprint.Should().NotBe(fpBase);
        TourSemanticDocument.Build(editedCategory).Fingerprint.Should().NotBe(fpBase);
        TourSemanticDocument.Build(editedOperator).Fingerprint.Should().NotBe(fpBase);
    }

    [Fact]
    public void Build_BoundsLongTextWhilePreservingLeadingHighSignalFields()
    {
        var longHighlights = new string('a', 600);
        var longDescription = new string('b', 2500);
        var doc = TourSemanticDocument.Build(new TourSemanticDocumentInput(
            5,
            "Khám phá Phú Quốc",
            "Nghỉ dưỡng",
            ["Phú Quốc"],
            null,
            ["Bãi Sao"],
            longHighlights,
            longDescription,
            "Biển Xanh"));

        doc.EmbeddingText.Length.Should().BeLessThanOrEqualTo(TourSemanticModel.MaxEmbeddingTextLength);
        doc.EmbeddingText.Should().StartWith("Tour: Khám phá Phú Quốc");
        doc.EmbeddingText.Should().Contain("Điểm đến: Phú Quốc");
        doc.EmbeddingText.Should().Contain("Điểm tham quan: Bãi Sao");
    }

    [Fact]
    public void Fingerprint_MatchesPythonProtocolV2GoldenVector()
    {
        var doc = TourSemanticDocument.Build(new TourSemanticDocumentInput(
            TourId: 77,
            Title: "  Hội An – Đà Nẵng\ta\u0301  ",
            CategoryName: "Văn hóa & Di sản",
            Destinations: ["Huế", "Đà Nẵng", "Huế"],
            DestinationSummary: "ignored",
            PoiNames: ["Chùa Cầu", "Bà Nà Hills", "Chùa Cầu"],
            Highlights: "Ngắm đèn lồng\nvà cáp treo",
            Description: "Hai ngày khám phá phố cổ.",
            OperatorName: "Biển Xanh Travel"));

        doc.Fingerprint.Should().Be("fd76d00a0ee753c8bf248bc6a2e354b3d2d625f8846b39ecc37d338123e267fa");
    }
}