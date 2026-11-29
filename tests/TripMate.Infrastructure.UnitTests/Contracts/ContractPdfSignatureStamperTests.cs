using FluentAssertions;

using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

using SkiaSharp;

using TripMate.Application.Features.Operator.Contracts.Common;
using TripMate.Infrastructure.Contracts;

namespace TripMate.Infrastructure.UnitTests.Contracts;

public sealed class ContractPdfSignatureStamperTests
{
    [Fact]
    public void Stamp_PreservesSourceAndPages_AndAddsTheSignatureToTheActualPdf()
    {
        var bytes = Pdf();
        var original = bytes.ToArray();
        var result = new ContractPdfSignatureStamper().Stamp(bytes, Signature(), [new(1, 612, 792, 72, 600, 180, 14)]);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        bytes.Should().Equal(original);
        result.Value.Bytes.Should().NotEqual(original);
        result.Value.Sha256.Should().HaveLength(64);
        using var reopened = PdfReader.Open(new MemoryStream(result.Value.Bytes), PdfDocumentOpenMode.Import);
        reopened.PageCount.Should().Be(1);
    }

    [Fact]
    public void MissingOrOutOfBoundsPlacement_IsRejectedInsteadOfGuessingItsPosition()
    {
        var stamper = new ContractPdfSignatureStamper();
        stamper.Stamp(Pdf(), Signature(), []).ErrorCode.Should().Be("contract.signature_placement_invalid");
        stamper.Stamp(Pdf(), Signature(), [new(1, 612, 792, 72, 780, 180, 14)]).IsFailure.Should().BeTrue();
        stamper.Stamp(Pdf(), Signature(), [new(2, 612, 792, 72, 600, 180, 14)]).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Stamp_AcroFormSignatureWidgetCannotCoverTheStampedImage()
    {
        var source = AcroFormPdf();
        var original = source.ToArray();
        var result = new ContractPdfSignatureStamper().Stamp(source, Signature(), [new(1, 612, 792, 72, 600, 180, 60)]);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        source.Should().Equal(original);
        using var reader = new iText.Kernel.Pdf.PdfReader(new MemoryStream(result.Value.Bytes));
        using var pdf = new iText.Kernel.Pdf.PdfDocument(reader);
        var form = iText.Forms.PdfAcroForm.GetAcroForm(pdf, false);
        (form?.GetField("signature_block") is null).Should().BeTrue("an interactive blank widget is painted over page content by PDF viewers");
        pdf.GetPage(1).GetAnnotations().Should().BeEmpty();
        pdf.GetNumberOfPages().Should().Be(1);
    }

    private static byte[] AcroFormPdf()
    {
        using var bytes = new MemoryStream();
        using (var writer = new iText.Kernel.Pdf.PdfWriter(bytes))
        using (var pdf = new iText.Kernel.Pdf.PdfDocument(writer))
        {
            var page = pdf.AddNewPage(iText.Kernel.Geom.PageSize.LETTER);
            var form = iText.Forms.PdfAcroForm.GetAcroForm(pdf, true);
            var field = new iText.Forms.Fields.TextFormFieldBuilder(pdf, "signature_block")
                .SetWidgetRectangle(new iText.Kernel.Geom.Rectangle(72, 132, 180, 60)).CreateText();
            var appearance = new iText.Kernel.Pdf.PdfDictionary();
            appearance.Put(iText.Kernel.Pdf.PdfName.BG, new iText.Kernel.Pdf.PdfArray(new float[] { 0.9f, 0.95f, 1f }));
            field.GetWidgets()[0].GetPdfObject().Put(iText.Kernel.Pdf.PdfName.MK, appearance);
            field.SetValue(string.Empty);
            form.AddField(field, page);
        }
        return bytes.ToArray();
    }

    private static byte[] Pdf()
    {
        using var pdf = new PdfDocument();
        var page = pdf.AddPage(); page.Width = PdfSharp.Drawing.XUnit.FromPoint(612); page.Height = PdfSharp.Drawing.XUnit.FromPoint(792);
        using var stream = new MemoryStream(); pdf.Save(stream);
        return stream.ToArray();
    }

    private static InspectedContractSignature Signature()
    {
        using var bitmap = new SKBitmap(600, 200);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { Color = SKColors.Black, StrokeWidth = 5 };
        canvas.DrawLine(20, 150, 400, 60, paint);
        using var image = SKImage.FromBitmap(bitmap);
        using var bytes = image.Encode(SKEncodedImageFormat.Png, 100);
        return new ContractSignatureImageInspector().Inspect(bytes.ToArray()).Value;
    }
}