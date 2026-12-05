using System.Text.RegularExpressions;
using SelectPdf;

namespace CleanHub.Helpers
{
    /// <summary>
    /// Забрзување на HTML → PDF (SelectPdf) без промена на изгледот на фактурата:
    ///  - <script> таговите се отстрануваат пред конверзија (во PDF не прават ништо,
    ///    а секоја фактура порано симнуваше ~7 JS датотеки и ги извршуваше);
    ///  - нема дополнително чекање од 1 секунда по фактура (MinPageLoadTime = 0).
    /// CSS (изгледот) останува ист.
    /// </summary>
    public static partial class PdfSpeed
    {
        [GeneratedRegex(@"<script\b[^>]*>[\s\S]*?</script\s*>", RegexOptions.IgnoreCase)]
        private static partial Regex ScriptTags();

        /// <summary>
        /// A4 поставки за _DocumentDetailPartialPrint (истите како во „Креирај фактура“):
        /// страната е широка 794px = A4, па висината од 277mm во CSS е точно до дното на листот
        /// и делот од испрекинатата линија оди најдолу.
        /// </summary>
        public static void UseA4(HtmlToPdf converter)
        {
            converter.Options.PdfPageSize = PdfPageSize.A4;
            converter.Options.PdfPageOrientation = PdfPageOrientation.Portrait;
            converter.Options.MarginTop = 5;
            converter.Options.MarginBottom = 5;
            converter.Options.MarginLeft = 5;
            converter.Options.MarginRight = 5;
            converter.Options.WebPageWidth = 794;
            converter.Options.WebPageHeight = 0;
            converter.Options.WebPageFixedSize = false;
            converter.Options.AutoFitWidth = HtmlToPdfPageFitMode.ShrinkOnly;
            converter.Options.AutoFitHeight = HtmlToPdfPageFitMode.NoAdjustment;
        }

        [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
        private static partial Regex LinkTags();

        [GeneratedRegex(@"<style\b[^>]*>[\s\S]*?</style\s*>", RegexOptions.IgnoreCase)]
        private static partial Regex StyleTags();

        /// <summary>
        /// БРЗО: повеќе фактури (_DocumentDetailPartialPrint) во ЕДНА конверзија наместо по една.
        ///  - CSS датотеките и стиловите се вчитуваат еднаш по група (порано: 4 HTTP барања по фактура);
        ///  - секоја фактура почнува на нова страна (page-break), изгледот е ист;
        ///  - по најмногу <paramref name="chunkSize"/> фактури во една конверзија (меморија на хостингот).
        /// </summary>
        public static PdfDocument ConvertMany(IReadOnlyList<string> htmlParts, string? baseUrl, int chunkSize = 20)
        {
            var result = new PdfDocument();
            if (htmlParts == null || htmlParts.Count == 0)
                return result;

            for (int start = 0; start < htmlParts.Count; start += chunkSize)
            {
                var chunk = htmlParts.Skip(start).Take(chunkSize).ToList();
                var html = Combine(chunk);

                var converter = new HtmlToPdf();
                UseA4(converter);
                html = Prepare(converter, html);

                PdfDocument part = string.IsNullOrWhiteSpace(baseUrl)
                    ? converter.ConvertHtmlString(html)
                    : converter.ConvertHtmlString(html, baseUrl);

                result.Append(part);
            }

            return result;
        }

        /// <summary>
        /// Една HTML страна од повеќе фактури: &lt;link&gt;/&lt;style&gt; од првата (исти се кај сите),
        /// а телото на секоја фактура во свој блок со нова страна после.
        /// </summary>
        private static string Combine(IReadOnlyList<string> parts)
        {
            if (parts.Count == 1)
                return parts[0];

            var first = parts[0];
            var head = new System.Text.StringBuilder();
            foreach (Match m in LinkTags().Matches(first)) head.AppendLine(m.Value);
            foreach (Match m in StyleTags().Matches(first)) head.AppendLine(m.Value);

            var sb = new System.Text.StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\" />");
            sb.Append(head);
            sb.Append("<style>.pdf-sheet{page-break-after:always;break-after:page;}.pdf-sheet:last-child{page-break-after:auto;break-after:auto;}</style>");
            sb.Append("</head><body>");

            foreach (var part in parts)
            {
                var body = ScriptTags().Replace(part, string.Empty);
                body = LinkTags().Replace(body, string.Empty);
                body = StyleTags().Replace(body, string.Empty);

                sb.Append("<div class=\"pdf-sheet\">");
                sb.Append(body);
                sb.Append("</div>");
            }

            sb.Append("</body></html>");
            return sb.ToString();
        }

        public static string Prepare(HtmlToPdf converter, string html)
        {
            converter.Options.MinPageLoadTime = 0;
            converter.Options.JavaScriptEnabled = false;
            return string.IsNullOrEmpty(html) ? html : ScriptTags().Replace(html, string.Empty);
        }
    }
}
