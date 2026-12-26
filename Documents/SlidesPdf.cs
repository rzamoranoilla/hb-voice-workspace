using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace HB.Documents;

/// <summary>
/// Saves the deck running in a preview as a PDF: one page per slide, each a photograph of the
/// slide at a given pixel size, so shaders and other animations become still images.
/// </summary>
public static class SlidesPdf
{
    /// <summary>Page width in points: the 13.33 in of a widescreen slide, whatever the pixel size.</summary>
    private const double PageWidthPoints = 960;

    /// <summary>The PDF goes beside the deck, named after the folder when the deck is the usual index.html.</summary>
    public static string PathFor(string deck)
    {
        var folder = Path.GetDirectoryName(deck)!;
        var name = Path.GetFileNameWithoutExtension(deck);
        if (name.Equals("index", StringComparison.OrdinalIgnoreCase)) name = new DirectoryInfo(folder).Name;
        return Path.Combine(folder, name + ".pdf");
    }

    /// <summary>
    /// The pixel size of a page: the deck's stage scaled to fill a screen of the given size, so a
    /// 16:9 deck on a 16:10 screen gets the screen's width and no black bands.
    /// </summary>
    public static async Task<(int Width, int Height)> PageSizeAsync(PreviewView view, int screenWidth, int screenHeight)
    {
        var json = await view.RunScriptAsync(
            "(function(){var s=document.getElementById('stage'); return s ? [s.offsetWidth, s.offsetHeight] : [1920, 1080]})()");
        int stageWidth = 1920, stageHeight = 1080;
        try
        {
            using var doc = JsonDocument.Parse(json ?? "null");
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() == 2 &&
                doc.RootElement[0].GetInt32() > 0 && doc.RootElement[1].GetInt32() > 0)
            {
                stageWidth = doc.RootElement[0].GetInt32();
                stageHeight = doc.RootElement[1].GetInt32();
            }
        }
        catch (JsonException) { }
        double scale = Math.Min(screenWidth / (double)stageWidth, screenHeight / (double)stageHeight);
        return ((int)Math.Round(stageWidth * scale), (int)Math.Round(stageHeight * scale));
    }

    /// <summary>
    /// Photographs every slide of the deck in the preview at <paramref name="width"/> × <paramref name="height"/>
    /// pixels (JPEG), then puts the deck back on the slide it showed. The page is made to believe
    /// the window has that size, so the pictures do not depend on the size of the preview.
    /// </summary>
    public static async Task<List<byte[]>> CaptureSlidesAsync(PreviewView view, int width, int height,
        IProgress<string>? progress = null, CancellationToken cancellation = default)
    {
        int count = int.TryParse(await view.RunScriptAsync("window.deck ? deck.count : 0"), out var c) ? c : 0;
        if (count == 0) throw new InvalidOperationException("The preview is not showing a deck.");
        // A transition still playing would leave its canvas over the slides: jump to its end first.
        await view.RunScriptAsync("if (window.lensBusy && lensBusy()) lensSkip()");
        int current = int.TryParse(await view.RunScriptAsync("deck.current()"), out var cur) ? cur : 0;

        var images = new List<byte[]>();
        await view.RunScriptAsync(Overlay("hidden"));
        try
        {
            var metrics = $"{{\"width\":{width},\"height\":{height},\"deviceScaleFactor\":1,\"mobile\":false}}";
            if (await view.DevToolsAsync("Emulation.setDeviceMetricsOverride", metrics) == null)
                throw new InvalidOperationException("The browser did not accept the page size.");
            await view.RunScriptAsync(FreezeStyle);
            for (int n = 0; n < count; n++)
            {
                cancellation.ThrowIfCancellationRequested();
                progress?.Report($"Photographing slide {n + 1} of {count}…");
                await view.RunScriptAsync($"location.hash = '#{n + 1}'; if (window.lensHide) lensHide(); {FinishAnimations}");
                await WaitForSlideAsync(view, n, cancellation);
                await view.RunScriptAsync(FinishAnimations);
                var shot = await view.DevToolsAsync("Page.captureScreenshot",
                    $"{{\"format\":\"jpeg\",\"quality\":92,\"clip\":{{\"x\":0,\"y\":0,\"width\":{width},\"height\":{height},\"scale\":1}},\"captureBeyondViewport\":true}}");
                if (shot == null) throw new InvalidOperationException($"The browser did not return the picture of slide {n + 1}.");
                using var doc = JsonDocument.Parse(shot);
                images.Add(Convert.FromBase64String(doc.RootElement.GetProperty("data").GetString() ?? ""));
            }
        }
        finally
        {
            await view.DevToolsAsync("Emulation.clearDeviceMetricsOverride", "{}");
            await view.RunScriptAsync(Overlay("") + $"; location.hash = '#{current + 1}'; " +
                                      "(function(){var s=document.getElementById('hb-pdf-freeze'); if(s) s.remove();})()");
        }
        return images;
    }

    /// <summary>
    /// While the pictures are taken, every CSS transition and animation lasts 0 s, so the slide
    /// fade-in and any entrance effect are already at their end: nothing is photographed half
    /// transparent. Elements that are meant to stay translucent keep their own opacity.
    /// </summary>
    private const string FreezeStyle =
        "(function(){if(document.getElementById('hb-pdf-freeze'))return;var s=document.createElement('style');s.id='hb-pdf-freeze';" +
        "s.textContent='*,*::before,*::after{transition-duration:0s!important;transition-delay:0s!important;" +
        "animation-duration:0s!important;animation-delay:0s!important}';document.head.appendChild(s);})()";

    /// <summary>Jumps the animations still running (started before the freeze, or endless ones) to their end.</summary>
    private const string FinishAnimations =
        "(function(){if(!document.getAnimations)return;document.getAnimations().forEach(function(a){try{a.finish()}catch(e){try{a.pause()}catch(f){}}})})()";

    /// <summary>Hides (or shows again) the slide counter and the key hint, which are not part of a slide.</summary>
    private static string Overlay(string visibility) =>
        $"['hud','hint'].forEach(function(id){{var e=document.getElementById(id); if(e) e.style.visibility='{visibility}';}})";

    /// <summary>Waits until slide <paramref name="n"/> is the active one, its shaders have a canvas and the fonts are in.</summary>
    private static async Task WaitForSlideAsync(PreviewView view, int n, CancellationToken cancellation)
    {
        var ready = "(function(){var s=document.querySelectorAll('.slide')[" + n + "]; if(!s||!s.classList.contains('active')) return 'no';" +
                    "if(document.fonts&&document.fonts.status!=='loaded') return 'fonts';" +
                    "return s.querySelectorAll('[data-shader] canvas').length>=s.querySelectorAll('[data-shader]').length?'ok':'shaders'})()";
        for (int i = 0; i < 40; i++)
        {
            if (await view.RunScriptAsync(ready) == "\"ok\"") break;
            await Task.Delay(100, cancellation);
        }
        await Task.Delay(350, cancellation); // a few frames, so the shaders have drawn
    }

    /// <summary>Writes the PDF: one page per picture, all of <paramref name="width"/> × <paramref name="height"/> pixels.</summary>
    public static void Write(string path, IReadOnlyList<byte[]> jpegs, int width, int height, string title)
    {
        var pageWidth = PageWidthPoints;
        var pageHeight = Math.Round(PageWidthPoints * height / width, 2);
        var inv = CultureInfo.InvariantCulture;

        using var file = new MemoryStream();
        var offsets = new List<long>();
        var ascii = Encoding.Latin1;
        void Text(string s) => file.Write(ascii.GetBytes(s));
        void Begin(int id) { offsets.Add(file.Position); Text(id.ToString(inv) + " 0 obj\n"); }
        void End() => Text("\nendobj\n");

        // Objects: 1 catalog, 2 page tree, 3 info, then page, content and picture for each slide.
        Text("%PDF-1.4\n%\u00E2\u00E3\u00CF\u00D3\n");
        Begin(1); Text("<< /Type /Catalog /Pages 2 0 R >>"); End();
        Begin(2);
        Text("<< /Type /Pages /Count " + jpegs.Count.ToString(inv) + " /Kids [" +
             string.Join(" ", Enumerable.Range(0, jpegs.Count).Select(k => (4 + 3 * k).ToString(inv) + " 0 R")) + "] >>");
        End();
        Begin(3); Text("<< /Producer (HB Voice Workspace) /Title (" + Escape(title) + ") >>"); End();
        for (int k = 0; k < jpegs.Count; k++)
        {
            int page = 4 + 3 * k, content = page + 1, image = page + 2;
            Begin(page);
            Text("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + pageWidth.ToString(inv) + " " + pageHeight.ToString(inv) + "]" +
                 " /Resources << /XObject << /Im " + image.ToString(inv) + " 0 R >> >> /Contents " + content.ToString(inv) + " 0 R >>");
            End();
            var draw = ascii.GetBytes("q " + pageWidth.ToString(inv) + " 0 0 " + pageHeight.ToString(inv) + " 0 0 cm /Im Do Q");
            Begin(content);
            Text("<< /Length " + draw.Length.ToString(inv) + " >>\nstream\n"); file.Write(draw); Text("\nendstream");
            End();
            Begin(image);
            Text("<< /Type /XObject /Subtype /Image /Width " + width.ToString(inv) + " /Height " + height.ToString(inv) +
                 " /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length " + jpegs[k].Length.ToString(inv) + " >>\nstream\n");
            file.Write(jpegs[k]);
            Text("\nendstream");
            End();
        }
        long xref = file.Position;
        Text("xref\n0 " + (offsets.Count + 1).ToString(inv) + "\n0000000000 65535 f \n");
        foreach (var offset in offsets) Text(offset.ToString("D10", inv) + " 00000 n \n");
        Text("trailer\n<< /Size " + (offsets.Count + 1).ToString(inv) + " /Root 1 0 R /Info 3 0 R >>\nstartxref\n" + xref.ToString(inv) + "\n%%EOF\n");

        File.WriteAllBytes(path, file.ToArray());
    }

    private static string Escape(string text) =>
        new string(text.Where(ch => ch < 128).ToArray()).Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
}
