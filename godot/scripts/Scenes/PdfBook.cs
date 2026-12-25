using System.Globalization;
using System.Text;

namespace Pixapillars.Scenes;

/// <summary>Writes a PDF file whose pages are JPEG images.</summary>
public static class PdfBook
{
    /// <param name="target">Where to write it.</param>
    /// <param name="pages">The JPEG file of each page with its size in pixels.</param>
    /// <param name="width">The width of the pages in points, of which an inch has 72.</param>
    /// <param name="height">Their height.</param>
    public static void Write(Stream target, IReadOnlyList<(byte[] Jpeg, int Width, int Height)> pages, double width, double height)
    {
        var starts = new List<long>();
        var at = 0L;
        Put("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");

        // Each page is three objects: itself, what is drawn on it, and the image.
        Begin($"<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Begin($"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(' ', pages.Select((_, index) => $"{Number(index)} 0 R"))}] >>\nendobj\n");
        for (var index = 0; index < pages.Count; index++)
        {
            var (jpeg, across, down) = pages[index];
            var first = Number(index);
            var drawing = $"q {Text(width)} 0 0 {Text(height)} 0 0 cm /Page Do Q";
            Begin($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Text(width)} {Text(height)}] /Resources << /XObject << /Page {first + 2} 0 R >> >> /Contents {first + 1} 0 R >>\nendobj\n");
            Begin($"<< /Length {drawing.Length} >>\nstream\n{drawing}\nendstream\nendobj\n");
            Begin($"<< /Type /XObject /Subtype /Image /Width {across} /Height {down} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
            target.Write(jpeg);
            at += jpeg.Length;
            Put("\nendstream\nendobj\n");
        }

        var table = at;
        Put($"xref\n0 {starts.Count + 1}\n0000000000 65535 f \n");
        foreach (var start in starts)
        {
            Put($"{start:0000000000} 00000 n \n");
        }

        Put($"trailer\n<< /Size {starts.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");

        static int Number(int page) => 3 + (page * 3);

        static string Text(double number) => number.ToString("0.###", CultureInfo.InvariantCulture);

        void Begin(string text)
        {
            starts.Add(at);
            Put($"{starts.Count} 0 obj\n{text}");
        }

        void Put(string text)
        {
            var bytes = Encoding.Latin1.GetBytes(text);
            target.Write(bytes);
            at += bytes.Length;
        }
    }
}
