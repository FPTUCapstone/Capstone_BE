using System.Security.Cryptography;

using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;

using SkiaSharp;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Contracts.Common;

namespace TripMate.Infrastructure.Contracts;

public sealed class ContractPdfSignatureStamper : IContractPdfSignatureStamper
{
    public Result<SignedContractPdf> Stamp(byte[] unsignedPdf, InspectedContractSignature signature, IReadOnlyList<ContractSignaturePlacement> placements)
    {
        if (unsignedPdf.Length is 0 or > 50 * 1024 * 1024 || placements.Count is 0 or > 10)
            return Invalid();
        try
        {
            // AcroForm annotations are painted above page content. Flatten the reserved blank
            // widget on this output copy before stamping, otherwise it hides the signature image.
            var prepared = FlattenSignatureWidget(unsignedPdf);
            using var document = PdfReader.Open(new MemoryStream(prepared), PdfDocumentOpenMode.Modify);
            if (document.PageCount is 0 or > 100) return Invalid();
            var opaquePng = FlattenOntoWhite(signature.PngBytes);
            using var image = XImage.FromStream(new MemoryStream(opaquePng));
            foreach (var placement in placements)
            {
                if (placement.PageNumber < 1 || placement.PageNumber > document.PageCount) return Invalid();
                var page = document.Pages[placement.PageNumber - 1];
                var width = page.Width.Point;
                var height = page.Height.Point;
                var imageWidth = Math.Min(180, placement.Width);
                var imageHeight = imageWidth * signature.Height / signature.Width;
                if (imageHeight > 60) { imageWidth *= 60 / imageHeight; imageHeight = 60; }
                if (!double.IsFinite(placement.X + placement.Y + placement.Width + placement.Height + placement.PageWidth + placement.PageHeight)
                    || page.Rotate != 0 || Math.Abs(width - placement.PageWidth) > 1 || Math.Abs(height - placement.PageHeight) > 1
                    || placement.X < 0 || placement.Y < 0 || placement.Width <= 0 || placement.Height <= 0
                    || placement.X + placement.Width > width || placement.Y + Math.Max(imageHeight, placement.Height) > height)
                    return Invalid();
                using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
                // Erase only the reserved marker; the surrounding accepted document is retained.
                graphics.DrawRectangle(XBrushes.White, placement.X, placement.Y, placement.Width, placement.Height);
                graphics.DrawImage(image, placement.X, placement.Y, imageWidth, imageHeight);
            }
            using var output = new MemoryStream();
            document.Save(output);
            var bytes = output.ToArray();
            if (bytes.Length > 50 * 1024 * 1024) return Invalid();
            return Result.Success(new SignedContractPdf(bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()));
        }
        catch (Exception exception) when (exception is PdfReaderException or ArgumentException or InvalidOperationException or IOException
            || exception.GetType().Namespace?.StartsWith("iText", StringComparison.Ordinal) == true)
        { return Invalid(); }
    }

    private static byte[] FlattenSignatureWidget(byte[] source)
    {
        using var output = new MemoryStream();
        using (var reader = new iText.Kernel.Pdf.PdfReader(new MemoryStream(source)))
        using (var writer = new iText.Kernel.Pdf.PdfWriter(output))
        using (var pdf = new iText.Kernel.Pdf.PdfDocument(reader, writer))
        {
            var form = iText.Forms.PdfAcroForm.GetAcroForm(pdf, false);
            if (form?.GetField("signature_block") is null) return source;
            form.PartialFormFlattening("signature_block");
            form.FlattenFields();
        }
        return output.ToArray();
    }

    private static byte[] FlattenOntoWhite(byte[] pngBytes)
    {
        using var decoded = SKBitmap.Decode(pngBytes);
        if (decoded is null) return pngBytes;
        var info = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var flattened = new SKBitmap(info);
        using (var canvas = new SKCanvas(flattened))
        using (var sourceImage = SKImage.FromBitmap(decoded))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawImage(sourceImage, 0, 0, SKSamplingOptions.Default);
        }
        using var image = SKImage.FromBitmap(flattened);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static Result<SignedContractPdf> Invalid() => Result.Failure<SignedContractPdf>(
        "contract.signature_placement_invalid", "The signature cannot be placed on this contract. Reload the contract and try again.");
}