using System.Globalization;
using System.Text;
using ImageMagick;

namespace Morphy;

internal static class PicturePdf
{
    public static void Write(string destination, IReadOnlyList<IMagickImage<byte>> images, CancellationToken token)
    {
        using var stream = File.Create(destination);
        var offsets = new List<long>();
        void WriteText(string value) => stream.Write(Encoding.ASCII.GetBytes(value));
        void BeginObject()
        {
            offsets.Add(stream.Position);
            WriteText($"{offsets.Count} 0 obj\n");
        }
        void EndObject() => WriteText("endobj\n");

        stream.Write("%PDF-1.4\n"u8);
        stream.Write([37, 226, 227, 207, 211, 10]);
        BeginObject();
        WriteText("<< /Type /Catalog /Pages 2 0 R >>\n");
        EndObject();
        BeginObject();
        var kids = string.Join(" ", Enumerable.Range(0, images.Count).Select(i => $"{3 + 3 * i} 0 R"));
        WriteText($"<< /Type /Pages /Count {images.Count} /Kids [{kids}] >>\n");
        EndObject();

        foreach (var original in images)
        {
            token.ThrowIfCancellationRequested();
            using var image = original.Clone();
            image.AutoOrient();
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
            image.ColorSpace = ColorSpace.sRGB;
            image.ColorType = ColorType.TrueColor;
            image.Quality = 95;
            var bytes = image.ToByteArray(MagickFormat.Jpeg);
            var scale = Math.Min(0.75, 1008.0 / Math.Max(image.Width, image.Height));
            var width = Math.Max(1, image.Width * scale).ToString("0.###", CultureInfo.InvariantCulture);
            var height = Math.Max(1, image.Height * scale).ToString("0.###", CultureInfo.InvariantCulture);
            var resourceId = offsets.Count + 3;
            BeginObject();
            WriteText($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Resources << /XObject << /Im {resourceId} 0 R >> >> /Contents {resourceId - 1} 0 R >>\n");
            EndObject();
            var commands = $"q\n{width} 0 0 {height} 0 0 cm\n/Im Do\nQ\n";
            BeginObject();
            WriteText($"<< /Length {commands.Length} >>\nstream\n{commands}endstream\n");
            EndObject();
            BeginObject();
            WriteText($"<< /Type /XObject /Subtype /Image /Width {image.Width} /Height {image.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {bytes.Length} >>\nstream\n");
            stream.Write(bytes);
            WriteText("\nendstream\n");
            EndObject();
        }

        var xref = stream.Position;
        WriteText($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) WriteText($"{offset:0000000000} 00000 n \n");
        WriteText($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
}
