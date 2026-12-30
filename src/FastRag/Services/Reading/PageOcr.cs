using PDFtoImage;
using RapidOcrNet;
using SkiaSharp;

namespace FastRag.Services.Reading;

/// <summary>Reads text from pictures of pages.</summary>
public interface IPageOcr
{
    /// <summary>Reads the given areas of a page, or the whole page when none are given. Coordinates are in points.</summary>
    IReadOnlyList<TextBox> Read(byte[] pdf, int pageNumber, IReadOnlyList<Area>? areas = null);
}

/// <summary>Part of a page in points, from the top left.</summary>
public readonly record struct Area(double Left, double Top, double Right, double Bottom);

/// <summary>Draws a page with PDFium and reads it with the PP-OCRv5 models that come with RapidOcrNet. Uses the processor only.</summary>
public sealed class PageOcr : IPageOcr, IDisposable
{
    private const int DotsPerInch = 200;
    private const int LongestSide = 3500;
    private const float LeastConfidence = 0.6f;

    private readonly Lock _lock = new();
    private RapidOcr? _ocr;

    public IReadOnlyList<TextBox> Read(byte[] pdf, int pageNumber, IReadOnlyList<Area>? areas = null)
    {
        try
        {
            return ReadPage(pdf, pageNumber, areas);
        }
        catch (Exception error)
        {
            throw new UserException($"Page {pageNumber} is a scan or has a picture, and reading the text in it failed. " +
                "If this happens with every scan, install the Microsoft Visual C++ Redistributable and restart FastRAG.", error);
        }
    }

    private List<TextBox> ReadPage(byte[] pdf, int pageNumber, IReadOnlyList<Area>? areas)
    {
        // One page at a time, because the models already use several processor cores.
        lock (_lock)
        {
            if (_ocr is null)
            {
                // Half the processor, without busy waiting. Otherwise adding PDFs and answering a question slow each other to a crawl.
                using var settings = new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2) };
                settings.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
                var ocr = new RapidOcr();
                var models = Path.Combine(AppContext.BaseDirectory, "models", "v5");
                ocr.InitModels(Path.Combine(models, "ch_PP-OCRv5_mobile_det.onnx"), Path.Combine(models, "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
                    Path.Combine(models, "latin_PP-OCRv5_rec_mobile_infer.onnx"), Path.Combine(models, "ppocrv5_latin_dict.txt"), settings);
                _ocr = ocr;
            }

#pragma warning disable CA1416 // PDFtoImage supports every desktop system that .NET runs on.
            var size = Conversion.GetPageSize(pdf, page: pageNumber - 1);
            var dpi = (int)Math.Min(DotsPerInch, LongestSide * 72 / Math.Max(size.Width, size.Height));
            using var page = Conversion.ToImage(pdf, page: pageNumber - 1, options: new RenderOptions(Dpi: Math.Max(dpi, 36)));
#pragma warning restore CA1416
            var scale = page.Width / (double)size.Width;

            if (areas is null) return Detect(page, scale, 0, 0);

            var found = new List<TextBox>();
            foreach (var area in areas)
            {
                var left = Math.Clamp((int)(area.Left * scale), 0, page.Width);
                var top = Math.Clamp((int)(area.Top * scale), 0, page.Height);
                var right = Math.Clamp((int)(area.Right * scale), left, page.Width);
                var bottom = Math.Clamp((int)(area.Bottom * scale), top, page.Height);
                if (right - left < 16 || bottom - top < 16) continue;

                using var crop = new SKBitmap(right - left, bottom - top, page.ColorType, page.AlphaType);
                using (var canvas = new SKCanvas(crop)) canvas.DrawBitmap(page, -left, -top);
                found.AddRange(Detect(crop, scale, left, top));
            }
            return found;
        }
    }

    private List<TextBox> Detect(SKBitmap image, double scale, int left, int top)
    {
        var found = new List<TextBox>();
        foreach (var block in _ocr!.Detect(image, RapidOcrOptions.Default).TextBlocks)
        {
            var text = string.Concat(block.Chars ?? []).Trim();
            if (text.Length == 0 || block.CharScores?.Average() < LeastConfidence) continue;

            // Boxes follow the slope of the line, so the corners differ slightly in height on a crooked scan.
            var points = block.BoxPoints;
            found.Add(new TextBox(text,
                (left + (points[0].X + points[3].X) / 2.0) / scale, (top + (points[0].Y + points[1].Y) / 2.0) / scale,
                (left + (points[1].X + points[2].X) / 2.0) / scale, (top + (points[2].Y + points[3].Y) / 2.0) / scale));
        }
        return found;
    }

    public void Dispose() => _ocr?.Dispose();
}
