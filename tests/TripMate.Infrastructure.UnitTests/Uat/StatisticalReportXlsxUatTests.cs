using ClosedXML.Excel;

using FluentAssertions;

using TripMate.Application.Features.Admin.StatisticalReports.Common;
using TripMate.Infrastructure.Reporting;

using Xunit;

namespace TripMate.Infrastructure.UnitTests.Uat;

/// <summary>
/// Automated Infrastructure UAT test for UC-63 F4-TC8:
/// verifies ClosedXML (.xlsx) statistical report export structure, dd/MM/yyyy period formatting, and VND/count units.
/// </summary>
public sealed class StatisticalReportXlsxUatTests
{
    [Fact]
    public void Uc63_RenderXlsx_WritesSummaryAndBreakdownSheetsWithDdMmYyyyPeriodAndUnits()
    {
        var renderer = new StatisticalReportExportRenderer();
        var dto = new StatisticalReportDto(
            ReportType: "PLATFORM_REVENUE",
            Period: new StatisticalPeriodDto(
                PeriodKey: "2026-09",
                StartDate: new DateOnly(2026, 9, 1),
                EndDate: new DateOnly(2026, 9, 30),
                ClosedAtUtc: new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero)),
            GeneratedAtUtc: new DateTimeOffset(2026, 10, 2, 3, 0, 0, TimeSpan.Zero),
            Metrics:
            [
                new StatisticalMetricDto("netPlatformRevenue", "Net Platform Revenue", 230_000m, true),
                new StatisticalMetricDto("eligibleBookings", "Eligible Bookings", 4m, false),
            ],
            Formula: new StatisticalFormulaDto(200_000m, 80_000m, 50_000m, 230_000m),
            Breakdown:
            [
                new StatisticalBreakdownDto("tour", "Tour package commissions", 200_000m, 2_000_000m, 2m, true),
                new StatisticalBreakdownDto("service", "Commercial service commissions", 80_000m, 800_000m, 1m, true),
            ]);

        var file = renderer.Render(dto, "xlsx");

        file.FileName.Should().Be("tripmate-platform_revenue-2026-09.xlsx");
        file.ContentType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        file.Content.Should().NotBeEmpty();

        using var workbook = new XLWorkbook(new MemoryStream(file.Content));
        workbook.Worksheets.Select(w => w.Name).Should().Equal("Summary", "Breakdown");

        var summary = workbook.Worksheet("Summary");
        summary.Cell(2, 2).GetString().Should().Be("PLATFORM_REVENUE");
        summary.Cell(3, 2).GetString().Should().Be("01/09/2026 - 30/09/2026");
        summary.Cell(6, 1).GetString().Should().Be("Net Platform Revenue");
        summary.Cell(6, 2).GetValue<decimal>().Should().Be(230_000m);
        summary.Cell(6, 3).GetString().Should().Be("VND");
        summary.Cell(7, 1).GetString().Should().Be("Eligible Bookings");
        summary.Cell(7, 2).GetValue<decimal>().Should().Be(4m);
        summary.Cell(7, 3).GetString().Should().Be("count");

        var breakdown = workbook.Worksheet("Breakdown");
        breakdown.Cell(1, 1).GetString().Should().Be("Segment");
        breakdown.Cell(2, 1).GetString().Should().Be("Tour package commissions");
        breakdown.Cell(2, 2).GetValue<decimal>().Should().Be(200_000m);
        breakdown.Cell(3, 1).GetString().Should().Be("Commercial service commissions");
        breakdown.Cell(3, 2).GetValue<decimal>().Should().Be(80_000m);
    }
}