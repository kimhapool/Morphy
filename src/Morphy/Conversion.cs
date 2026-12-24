using System.Text;
using System.Text.Json;
using ImageMagick;
using Microsoft.VisualBasic.FileIO;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Morphy;

internal sealed partial class Conversion(Engines engines)
{
    private static readonly Lazy<bool> ImageLimits = new(() =>
    {
        const ulong MiB = 1024 * 1024;
        ResourceLimits.Width = 32_768;
        ResourceLimits.Height = 32_768;
        ResourceLimits.ListLength = 501;
        ResourceLimits.Memory = 256 * MiB;
        ResourceLimits.Disk = 1_024 * MiB;
        ResourceLimits.Thread = (ulong)Math.Clamp(Environment.ProcessorCount, 1, 4);
        return true;
    });

    public Task<string[]> RunAsync(string input, string target, string? outputFolder, CancellationToken token) =>
        RunWithOptionsAsync(input, target, outputFolder, false, token);

    public async Task<string[]> RunWithOptionsAsync(string input, string target, string? outputFolder, bool allSheets,
        CancellationToken token, Action<string>? reportWarning = null, Action<int>? progress = null)
    {
        var format = Formats.For(input).FirstOrDefault(choice => choice.Key == target)
            ?? throw new InvalidOperationException("이 파일에 사용할 수 없는 변환 형식입니다.");
        if (!engines.IsReady(format, input)) throw new IOException($"{format.Label} 변환에는 {Engines.DisplayName(format.Engine)}이 필요합니다. Morphy 설정에서 준비할 수 있습니다.");
        var folder = outputFolder ?? Path.GetDirectoryName(input) ?? throw new IOException("저장 위치를 찾을 수 없습니다.");
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("저장 폴더를 찾을 수 없습니다.");
        token.ThrowIfCancellationRequested();
        var staging = Directory.CreateTempSubdirectory("Morphy-").FullName;
        var committed = new List<string>();
        try
        {
            progress?.Invoke(5);
            token.ThrowIfCancellationRequested();
            var tempOutput = Path.Combine(staging, "output." + target);
            var kind = Formats.Kind(input);
            string[] results = [tempOutput];
            if (format.Engine == Engine.OfficeText)
            {
                try { results = ConvertOfficeText(input, tempOutput, target, allSheets, token); }
                catch (OfficeTextLimitException) when (engines.LibreOffice is not null && target is "csv" or "txt" &&
                    !(allSheets && target == "csv"))
                {
                    results = [await ConvertOffice(input, staging, kind, target, token).ConfigureAwait(false)];
                }
            }
            else if (format.Engine == Engine.Ffmpeg)
                await ConvertMedia(input, tempOutput, target, token, progress).ConfigureAwait(false);
            else if (format.Engine is Engine.Rhwp or Engine.RhwpWithLibreOffice)
                results = await ConvertHangul(input, staging, tempOutput, kind, target, token, reportWarning, progress).ConfigureAwait(false);
            else if (format.Engine == Engine.LibreOffice)
            {
                if (Formats.IsPageImage(target))
                {
                    var pdf = await ConvertOffice(input, staging, kind, "pdf", token, reportWarning).ConfigureAwait(false);
                    progress?.Invoke(45);
                    results = await RenderPdf(pdf, staging, target, token, progress, 45).ConfigureAwait(false);
                }
                else results = [await ConvertOffice(input, staging, kind, target, token, reportWarning).ConfigureAwait(false)];
            }
            else if (kind == Family.Pdf)
                results = await RenderPdf(input, staging, target, token, progress, 5).ConfigureAwait(false);
            else if (kind == Family.Image)
                ConvertImage(input, tempOutput, target, token, progress);
            else if (kind == Family.Data && target == "xlsx")
            {
                var csv = Path.Combine(staging, "table.csv");
                ConvertTable(input, csv, "csv", token);
                TableWorkbook.Write(tempOutput, [csv], token);
            }
            else
                ConvertTable(input, tempOutput, target, token);

            progress?.Invoke(90);
            var stem = Path.GetFileNameWithoutExtension(input);
            if (results.Length == 0) throw new IOException("변환 엔진에서 결과 파일을 생성하지 못했습니다.");
            foreach (var result in results)
            {
                token.ThrowIfCancellationRequested();
                ValidateOutput(result, target);
            }
            progress?.Invoke(95);
            for (var index = 0; index < results.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var name = results.Length == 1 ? stem : $"{stem} - {index + 1:000}";
                committed.Add(await PublishAsync(results[index], folder, name, target, token).ConfigureAwait(false));
                progress?.Invoke(95 + 5 * (index + 1) / results.Length);
            }
            return committed.ToArray();
        }
        catch
        {
            foreach (var created in committed)
            {
                try { File.Delete(created); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<string> PublishAsync(string source, string folder, string stem, string extension, CancellationToken token)
    {
        // A rename is atomic only on one volume. Finish a cross-drive copy before publishing its final name.
        if (string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase))
            return MoveUnique(source, folder, stem, extension);

        var temp = Path.Combine(folder, Path.GetRandomFileName() + ".tmp");
        await using var input = File.OpenRead(source);
        var copy = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        try
        {
            await using (copy)
            {
                await input.CopyToAsync(copy, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            return MoveUnique(temp, folder, stem, extension);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static string MoveUnique(string source, string folder, string stem, string extension)
    {
        for (var suffix = 0; suffix < 10000; suffix++)
        {
            var name = suffix == 0 ? stem : $"{stem} ({suffix + 1})";
            var output = Path.Combine(folder, $"{name}.{extension}");
            try
            {
                File.Move(source, output);
                return output;
            }
            catch (IOException) when (File.Exists(output) || Directory.Exists(output)) { }
        }
        throw new IOException("사용 가능한 저장 파일 이름을 만들 수 없습니다.");
    }

    private static MagickFormat ImageFormat(string key) => key switch
    {
        "png" => MagickFormat.Png, "jpg" => MagickFormat.Jpeg, "webp" => MagickFormat.WebP,
        "avif" => MagickFormat.Avif, "gif" => MagickFormat.Gif, "bmp" => MagickFormat.Bmp,
        "tiff" => MagickFormat.Tiff, "ico" => MagickFormat.Ico, "heic" or "heif" => MagickFormat.Heic,
        "psd" => MagickFormat.Psd, "tga" => MagickFormat.Tga, "dds" => MagickFormat.Dds,
        "ppm" => MagickFormat.Ppm, "jp2" => MagickFormat.Jp2,
        _ => throw new InvalidOperationException("지원하지 않는 이미지 형식입니다.")
    };

    private static void ConvertImage(string input, string output, string target, CancellationToken token,
        Action<int>? progress = null)
    {
        _ = ImageLimits.Value;
        var extension = Formats.Canonical(Formats.Extension(input));
        var animated = (extension is "gif" or "webp") && (target is "gif" or "webp");
        var multiPageTiff = extension == "tiff" && target == "pdf";
        var settings = new MagickReadSettings { Format = ImageFormat(extension), FrameIndex = 0, FrameCount = animated || multiPageTiff ? 501u : 1u };
        using var images = new MagickImageCollection();
        // Stream input and an explicit decoder keep file names out of Magick's format/path syntax.
        using (var source = File.OpenRead(input)) images.Read(source, settings);
        token.ThrowIfCancellationRequested();
        if (images.Count == 0 || images.Count > 500) throw new IOException("최대 500페이지 또는 프레임을 변환할 수 있습니다.");
        progress?.Invoke(35);
        if (target == "pdf")
        {
            PicturePdf.Write(output, images.ToArray(), token);
            return;
        }
        var prepared = 0;
        foreach (var image in images)
        {
            token.ThrowIfCancellationRequested();
            PrepareImage(image, target);
            progress?.Invoke(35 + 25 * ++prepared / images.Count);
        }
        using var result = File.Create(output);
        if (animated && images.Count > 1) images.Write(result, ImageFormat(target));
        else images[0].Write(result, ImageFormat(target));
    }

    private static void PrepareImage(IMagickImage<byte> image, string target)
    {
        image.AutoOrient();
        image.ColorSpace = ColorSpace.sRGB;
        if (target is "jpg" or "bmp")
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
        }
        if (target == "ico")
        {
            var sizes = new MagickGeometry(256, 256) { Greater = true };
            image.Resize(sizes);
        }
        image.Quality = target switch { "jpg" => 93, "webp" => 89, "avif" => 63, _ => image.Quality };
    }

    private static async Task<string[]> RenderPdf(string input, string staging, string target, CancellationToken token,
        Action<int>? progress, int start)
    {
        var file = await StorageFile.GetFileFromPathAsync(input).AsTask(token).ConfigureAwait(false);
        var document = await PdfDocument.LoadFromFileAsync(file).AsTask(token).ConfigureAwait(false);
        if (document.PageCount > 500) throw new IOException("최대 500페이지까지 변환할 수 있습니다.");
        var outputs = new List<string>();
        for (uint index = 0; index < document.PageCount; index++)
        {
            token.ThrowIfCancellationRequested();
            using var page = document.GetPage(index);
            using var memory = new InMemoryRandomAccessStream();
            var longestSide = Math.Max(page.Size.Width, page.Size.Height);
            if (longestSide <= 0) throw new IOException("PDF 페이지 크기가 올바르지 않습니다.");
            var scale = Math.Min(2.25, 2500 / longestSide);
            var options = new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * scale)),
                DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * scale)),
                BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId
            };
            await page.RenderToStreamAsync(memory, options).AsTask(token).ConfigureAwait(false);
            using var data = memory.AsStreamForRead();
            data.Position = 0;
            var path = Path.Combine(staging, $"{index + 1:000}.{target}");
            if (target == "png")
            {
                await using var output = File.Create(path);
                await data.CopyToAsync(output, token).ConfigureAwait(false);
            }
            else
            {
                _ = ImageLimits.Value;
                using var image = new MagickImage(data, MagickFormat.Png);
                PrepareImage(image, target);
                image.Write(path, ImageFormat(target));
            }
            outputs.Add(path);
            progress?.Invoke(start + (89 - start) * outputs.Count / (int)document.PageCount);
        }
        return outputs.ToArray();
    }

    private Task ConvertMedia(string input, string output, string target, CancellationToken token, Action<int>? progress)
    {
        List<string> args = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-protocol_whitelist", "file,pipe", "-i", input];
        if (target == "gif")
        {
            args.AddRange(["-t", "30", "-filter_complex_threads", "1", "-filter_complex",
                "[0:v:0]fps=12,scale='min(720,iw)':-1:flags=lanczos,split[a][b];[a]palettegen[p];[b][p]paletteuse",
                "-an", "-loop", "0"]);
        }
        else if (target is "mp4" or "mov" or "mkv" or "webm")
        {
            args.AddRange(["-map", "0:V:0", "-map", "0:a:0?", "-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2"]);
            if (target == "webm")
                args.AddRange(["-c:v", "libvpx-vp9", "-crf", "31", "-b:v", "0", "-deadline", "good", "-cpu-used", "3", "-c:a", "libopus", "-b:a", "128k"]);
            else
                args.AddRange(["-c:v", "libx264", "-preset", "fast", "-crf", "21", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k"]);
            if (target is "mp4" or "mov") args.AddRange(["-movflags", "+faststart"]);
        }
        else
        {
            args.AddRange(["-map", "0:a:0", "-vn"]);
            args.AddRange(target switch
            {
                "mp3" => ["-c:a", "libmp3lame", "-q:a", "2"],
                "wav" => ["-c:a", "pcm_s16le"],
                "m4a" => ["-c:a", "aac", "-b:a", "192k"],
                "flac" => ["-c:a", "flac"],
                "ogg" => ["-c:a", "libvorbis", "-q:a", "5"],
                "opus" => ["-c:a", "libopus", "-b:a", "128k"],
                _ => throw new InvalidOperationException("지원하지 않는 오디오 형식입니다.")
            });
        }
        if (progress is not null)
            args.AddRange(["-progress", "pipe:1", "-nostats", "-loglevel", "info"]);
        args.Add(output);
        long durationUs = 0;
        return Engines.RunAsync(engines.Ffmpeg!, args, token, onLine: progress is null ? null : ReadMediaProgress);

        void ReadMediaProgress(string line)
        {
            const string marker = "Duration: ";
            var text = line.TrimStart();
            if (text.StartsWith(marker, StringComparison.Ordinal) &&
                TimeSpan.TryParse(text[marker.Length..].Split(',')[0], System.Globalization.CultureInfo.InvariantCulture, out var duration))
            {
                long length = duration.Ticks / 10;
                Interlocked.Exchange(ref durationUs, target == "gif" ? Math.Min(length, 30_000_000) : length);
            }
            var total = Interlocked.Read(ref durationUs);
            if (total > 0 && text.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                long.TryParse(text.AsSpan("out_time_us=".Length), out var elapsed))
                progress?.Invoke(5 + (int)(84 * Math.Clamp((double)elapsed / total, 0, 1)));
        }
    }

    private async Task<string> ConvertOffice(string input, string staging, Family kind, string target, CancellationToken token,
        Action<string>? reportWarning = null)
    {
        if (target == "pdf" && OfficePdf.Supports(input))
        {
            var pdf = Path.Combine(staging, "office-render.pdf");
            string? officeFailure = null;
            var hasOffice = engines.HasMicrosoftOffice(input);
            var tryOfficeFirst = hasOffice && engines.PreferMicrosoftOffice;
            if (tryOfficeFirst && await TryOffice().ConfigureAwait(false)) return pdf;
            try
            {
                OfficePdf.Write(input, pdf, token);
                reportWarning?.Invoke("Morphy 내장 PDF 엔진으로 저장했습니다. 원본과 서식이나 페이지 나눔이 다를 수 있습니다.");
                return pdf;
            }
            catch (OfficeLayoutException error)
            {
                if (hasOffice && !tryOfficeFirst && await TryOffice().ConfigureAwait(false)) return pdf;
                if (engines.LibreOffice is null)
                    throw new OfficeLayoutException(string.Join("\n", new[] { officeFailure, error.Message,
                        "원본 조판이 필요하면 Microsoft Office에서 직접 내보내거나 Morphy 설정에서 LibreOffice를 준비하세요." }
                        .Where(message => message is not null)));
                if (officeFailure is not null) reportWarning?.Invoke("Microsoft Office에서 저장할 수 없어 LibreOffice로 처리했습니다.");
            }

            async Task<bool> TryOffice()
            {
                try
                {
                    await MicrosoftOffice.ExportPdfAsync(input, pdf, token).ConfigureAwait(false);
                    ValidateOutput(pdf, "pdf");
                    return true;
                }
                catch (IOException error)
                {
                    officeFailure = error.Message;
                    File.Delete(pdf);
                    return false;
                }
            }
        }
        var filter = target switch
        {
            "pdf" when kind is Family.Sheet or Family.Data => "pdf:calc_pdf_Export",
            "pdf" when kind == Family.Slides => "pdf:impress_pdf_Export",
            "pdf" => "pdf:writer_pdf_Export",
            "docx" => "docx:Office Open XML Text",
            "xlsx" => "xlsx:Calc MS Excel 2007 XML",
            "pptx" => "pptx:Impress MS PowerPoint 2007 XML",
            "csv" => "csv:Text - txt - csv (StarCalc):44,34,76,1",
            "txt" => "txt:Text (encoded):UTF8",
            "rtf" => "rtf:Rich Text Format",
            _ => target
        };
        // Prevent the conversion from reusing the user's active LibreOffice profile.
        var profile = new Uri(Path.Combine(staging, "office-profile") + Path.DirectorySeparatorChar).AbsoluteUri;
        var installed = engines.LibreOffice!;
        var console = Path.ChangeExtension(installed, ".com");
        var source = input;
        if (Formats.Extension(input) is "tsv" or "json")
        {
            source = Path.Combine(staging, "switch-input.csv");
            ConvertTable(input, source, "csv", token);
        }
        List<string> arguments = [$"-env:UserInstallation={profile}", "--headless", "--nologo", "--nodefault", "--norestore"];
        if (Formats.Extension(source) == "csv") arguments.Add("--infilter=Text - txt - csv (StarCalc):44,34,76,1");
        if (Formats.Extension(source) == "html") arguments.Add("--infilter=HTML (StarWriter)");
        arguments.AddRange(["--convert-to", filter, "--outdir", staging, source]);
        await Engines.RunAsync(File.Exists(console) ? console : installed, arguments, token,
            maximumDuration: TimeSpan.FromMinutes(8)).ConfigureAwait(false);
        return Path.Combine(staging, Path.GetFileNameWithoutExtension(source) + "." + target);
    }

    private static void ConvertTable(string input, string output, string target, CancellationToken token)
    {
        const long maxTableBytes = 64 * 1024 * 1024;
        if (new FileInfo(input).Length > maxTableBytes) throw new IOException("표 파일은 64MB까지 변환할 수 있습니다.");
        if (Formats.Extension(input) == "json")
        {
            using var source = File.OpenRead(input);
            using var json = JsonDocument.Parse(source);
            var root = json.RootElement;
            var rows = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root];
            if (rows.Length == 0 || rows.Any(row => row.ValueKind != JsonValueKind.Object))
                throw new FormatException("JSON 개체 또는 개체 배열을 선택하세요.");
            var columns = rows.SelectMany(row => row.EnumerateObject().Select(column => column.Name)).Distinct().ToArray();
            if (columns.Length == 0) throw new FormatException("JSON 개체에 표로 변환할 열이 없습니다.");
            using var writer = new StreamWriter(output, false, new UTF8Encoding(true));
            var separator = target == "tsv" ? '\t' : ',';
            WriteRow(writer, columns, separator);
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                WriteRow(writer, columns.Select(column => row.TryGetProperty(column, out var value) ? Display(value) : ""), separator);
            }
            return;
        }

        using var parser = new TextFieldParser(input, Encoding.UTF8, detectEncoding: true)
        {
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false
        };
        parser.SetDelimiters(Formats.Extension(input) == "tsv" ? "\t" : ",");
        if (target == "json")
        {
            var headers = parser.ReadFields() ?? throw new FormatException("표 파일이 비어 있습니다.");
            if (headers.Any(string.IsNullOrWhiteSpace) || headers.Distinct().Count() != headers.Length)
                throw new FormatException("첫 줄에 비어 있거나 중복된 열 이름이 있습니다.");
            using var destination = File.Create(output);
            using var writer = new Utf8JsonWriter(destination, new JsonWriterOptions
            {
                Indented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            writer.WriteStartArray();
            while (!parser.EndOfData)
            {
                token.ThrowIfCancellationRequested();
                var cells = parser.ReadFields()!;
                if (cells.Length != headers.Length) throw new FormatException("표의 모든 줄에 같은 수의 열이 있어야 합니다.");
                writer.WriteStartObject();
                for (var index = 0; index < headers.Length; index++) writer.WriteString(headers[index], cells[index]);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            return;
        }
        using var converted = new StreamWriter(output, false, new UTF8Encoding(true));
        while (!parser.EndOfData)
        {
            token.ThrowIfCancellationRequested();
            WriteRow(converted, parser.ReadFields()!, target == "tsv" ? '\t' : ',');
        }
    }

    private static string Display(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Null => "",
        _ => value.GetRawText()
    };

    private static void WriteRow(TextWriter writer, IEnumerable<string> cells, char separator)
    {
        writer.WriteLine(string.Join(separator, cells.Select(cell =>
            cell.Contains(separator) || cell.Contains('"') || cell.Contains('\r') || cell.Contains('\n')
                ? "\"" + cell.Replace("\"", "\"\"") + "\""
                : cell)));
    }
}
