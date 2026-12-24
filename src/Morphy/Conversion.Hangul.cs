using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Morphy;

internal sealed partial class Conversion
{
    private static readonly Regex TrailingNumber = new(@"(\d+)$", RegexOptions.CultureInvariant);

    private async Task<string[]> ConvertHangul(string input, string staging, string output, Family kind,
        string target, CancellationToken token, Action<string>? reportWarning, Action<int>? progress)
    {
        if (target is "hwp" or "hwpx")
        {
            if (kind == Family.Hangul)
                await Rhwp.RunAsync(staging, [target == "hwp" ? "convert" : "export-hwpx", input, output], token).ConfigureAwait(false);
            else
            {
                var pdf = input;
                if (kind == Family.Image)
                {
                    pdf = Path.Combine(staging, "image.pdf");
                    ConvertImage(input, pdf, "pdf", token);
                }
                else if (kind != Family.Pdf)
                    pdf = await ConvertOffice(input, staging, kind, "pdf", token, reportWarning).ConfigureAwait(false);
                progress?.Invoke(45);
                var editable = kind is Family.Sheet or Family.Data;
                try
                {
                    await ImportPdf(pdf, output, staging, token, editable).ConfigureAwait(false);
                }
                catch (EngineProcessException) when (editable)
                {
                    // A spreadsheet page can contain graphics or rows the editable importer cannot reconstruct.
                    // Its PDF still provides a faithful layout, so recover with the non-editable route.
                    File.Delete(output);
                    await ImportPdf(pdf, output, staging, token, editable: false).ConfigureAwait(false);
                    reportWarning?.Invoke("페이지 모양을 유지해 저장했습니다. 표의 셀을 개별 편집하기 어려울 수 있습니다.");
                }
            }
            return [output];
        }

        // PDF text, document and table exports all operate on the same editable intermediate.
        var source = input;
        if (kind == Family.Pdf)
        {
            source = Path.Combine(staging, "editable.hwpx");
            await ImportPdf(input, source, staging, token, editable: true).ConfigureAwait(false);
            progress?.Invoke(40);
        }

        if (target == "pdf")
        {
            await Rhwp.RunAsync(staging, ["export-pdf", source, "-o", output], token,
                (done, _) => progress?.Invoke(done == 0 ? 30 : 88)).ConfigureAwait(false);
            return [output];
        }
        if (target == "svg" || Formats.IsPageImage(target))
        {
            var vector = target == "svg";
            var pages = Path.Combine(staging, "pages");
            var args = vector ? new[] { "export-svg", source, "-o", pages }
                : ["export-png", source, "-o", pages, "--profile", "print", "--dpi", "216"];
            var finalRender = target is "svg" or "png" ? 89 : 60;
            await Rhwp.RunAsync(staging, args, token, (done, total) =>
                progress?.Invoke(15 + (int)((long)(finalRender - 15) * done / total))).ConfigureAwait(false);
            var files = ListOutputs(pages, vector ? "svg" : "png");
            if (files.Length > 500) throw new IOException("최대 500페이지까지 이미지로 저장할 수 있습니다.");
            if (target is "svg" or "png") return files;
            var results = new string[files.Length];
            var completed = 0;
            var options = new ParallelOptions
            {
                CancellationToken = token,
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 3)
            };
            // Encode independent pages concurrently, preserving page order and the original print resolution.
            await Parallel.ForEachAsync(Enumerable.Range(0, files.Length), options, (index, ct) =>
            {
                var page = Path.Combine(staging, $"{index + 1:000}.{target}");
                ConvertImage(files[index], page, target, ct);
                results[index] = page;
                progress?.Invoke(60 + 29 * Interlocked.Increment(ref completed) / files.Length);
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
            return results;
        }

        if (target is "txt" or "md")
        {
            var textPages = Path.Combine(staging, "text");
            await Rhwp.RunAsync(staging, [target == "txt" ? "export-text" : "export-markdown", source, "-o", textPages], token,
                (done, total) => progress?.Invoke(45 + (int)(35L * done / total)))
                .ConfigureAwait(false);
            var files = ListOutputs(textPages, target);
            if (files.Length == 0) throw new IOException("문서에서 텍스트 페이지를 읽을 수 없습니다.");
            await using var writer = new StreamWriter(output, append: false, new UTF8Encoding(true));
            foreach (var path in files)
            {
                token.ThrowIfCancellationRequested();
                if (path != files[0]) await writer.WriteLineAsync().ConfigureAwait(false);
                await writer.WriteLineAsync(await File.ReadAllTextAsync(path, token).ConfigureAwait(false)).ConfigureAwait(false);
            }
            return [output];
        }
        if (target is "xlsx" or "csv" or "tsv")
        {
            var tables = Path.Combine(staging, "tables");
            await Rhwp.RunAsync(staging, ["table-to-csv", source, "-o", tables, "--bom"], token).ConfigureAwait(false);
            progress?.Invoke(65);
            var files = ListOutputs(tables, "csv");
            if (files.Length == 0) throw new IOException("문서에서 내보낼 수 있는 표가 없습니다. PDF는 인식된 표가 있어야 합니다.");
            if (target == "csv") return files;
            if (target == "xlsx")
            {
                TableWorkbook.Write(output, files, token);
                return [output];
            }
            return files.Select((path, index) =>
            {
                var table = Path.Combine(staging, $"table-{index + 1:000}.tsv");
                ConvertTable(path, table, "tsv", token);
                return table;
            }).ToArray();
        }

        if (Formats.Extension(source) == "hwp")
        {
            var normalized = Path.Combine(staging, "document.hwpx");
            await Rhwp.RunAsync(staging, ["export-hwpx", source, normalized], token).ConfigureAwait(false);
            source = normalized;
        }
        var html = target == "html" ? output : Path.Combine(staging, "editable.html");
        HwpxHtml.Write(source, html, embedImages: target == "html", token);
        progress?.Invoke(60);
        if (target == "html") return [output];
        return [await ConvertOffice(html, staging, Family.Document, target, token).ConfigureAwait(false)];
    }

    private static Task ImportPdf(string pdf, string output, string staging, CancellationToken token, bool editable) =>
        Rhwp.RunAsync(staging, ["import-pdf", pdf, output, "--layout", editable ? "editable" : "fidelity"], token);

    private static string[] ListOutputs(string directory, string extension)
    {
        if (!Directory.Exists(directory)) return [];
        return Directory.EnumerateFiles(directory, "*." + extension)
            .OrderBy(file =>
            {
                var match = TrailingNumber.Match(Path.GetFileNameWithoutExtension(file));
                return int.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
            })
            .ThenBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
