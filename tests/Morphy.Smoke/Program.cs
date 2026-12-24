using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ExcelDataReader;
using ImageMagick;
using Morphy;

var directory = Directory.CreateTempSubdirectory("morphy-smoke-");
using var cleanup = new TemporaryDirectory(directory.FullName);
var folder = directory.FullName;
var output = Directory.CreateDirectory(Path.Combine(folder, "output")).FullName;
var engines = new Engines();
var conversion = new Conversion(engines);
var first = Path.Combine(folder, "첫 시트.csv");
var second = Path.Combine(folder, "두 번째.csv");
var empty = Path.Combine(folder, "빈 시트.csv");
var workbook = Path.Combine(folder, "업무 문서.xlsx");
File.WriteAllText(first, "한글,00037,\"줄1\n줄2\"\n");
File.WriteAllText(second, "둘째,=1+2,42\n");
File.WriteAllText(empty, "");
TableWorkbook.Write(workbook, [first, second, empty], CancellationToken.None);
var originalHash = Hash(workbook);

var single = (await Convert(workbook, "csv")).Single();
Check(File.ReadAllText(single).ReplaceLineEndings("\n") == "한글,00037,\"줄1\n줄2\"\n", "First sheet output");
var all = await conversion.RunWithOptionsAsync(workbook, "tsv", output, true, CancellationToken.None);
Check(all.Length == 3 && File.ReadAllText(all[0]).ReplaceLineEndings("\n") == "한글\t00037\t\"줄1\n줄2\"\n", "TSV first sheet");
Check(File.ReadAllText(all[1]).ReplaceLineEndings("\n") == "둘째\t=1+2\t42\n", "TSV workbook order");
Check(File.ReadAllBytes(all[2]).SequenceEqual(Encoding.UTF8.GetPreamble()), "Empty sheet position");
Check(all.Select(Path.GetFileName).SequenceEqual(new[] { "업무 문서 - 001.tsv", "업무 문서 - 002.tsv", "업무 문서 - 003.tsv" }), "Stable file names");
Check(Hash(workbook) == originalHash, "Original workbook preserved");
Console.WriteLine("PASS first sheet, all sheets, Korean, leading zero, empty sheet");

foreach (var (extension, value) in new[]
{
    ("csv", "col1,col2\n001,=1+2\n"),
    ("tsv", "col1\tcol2\n001\t=1+2\n"),
    ("json", """[{"col1":"001","col2":"=1+2"}]""")
})
{
    var input = Path.Combine(folder, "표." + extension);
    File.WriteAllText(input, value);
    Check(Formats.Common([input], engines).Any(format => format.Key == "xlsx"), "Built-in format visibility");
    using var stream = File.OpenRead((await Convert(input, "xlsx")).Single());
    using var reader = ExcelReaderFactory.CreateReader(stream);
    Check(reader.Read() && reader.Read() && reader.GetString(0) == "001" && reader.GetString(1) == "=1+2", extension);
}
Console.WriteLine("PASS CSV, TSV and JSON to XLSX without Office, formula-like text preserved");

var damaged = Path.Combine(folder, "손상.xlsx");
File.WriteAllText(damaged, "not a workbook");
var survivors = Directory.GetFiles(output).ToDictionary(path => path, Hash);
await Fails<InvalidDataException>(() => Convert(damaged, "csv"));
await Fails<OperationCanceledException>(() => conversion.RunAsync(workbook, "csv", output, new CancellationToken(true)));
Check(survivors.Count == Directory.GetFiles(output).Length && survivors.All(pair => Hash(pair.Key) == pair.Value), "Failure/cancellation left outputs unchanged");
Check(!Directory.EnumerateDirectories(output, ".morphy-*").Any(), "Temporary output removed");
var parallel = await Task.WhenAll(Task.Run(() => Convert(workbook, "csv")), Task.Run(() => Convert(workbook, "csv")));
Check(parallel.Select(paths => paths.Single()).Distinct().Count() == 2 && Hash(single) == survivors[single], "Concurrent exports never overwrite");
Console.WriteLine("PASS damaged input, canceled job, concurrent collisions, cleanup");

var png = Path.Combine(folder, "이미지.png");
using (var image = new MagickImage(MagickColors.SteelBlue, 160, 120)) image.Write(png);
var jpg = (await Convert(png, "jpg")).Single();
using (var image = new MagickImage(jpg)) Check(image.Width == 160 && image.Height == 120, "PNG to JPG");
var pdf = (await Convert(png, "pdf")).Single();
var hwpx = (await Convert(pdf, "hwpx")).Single();
using (var zip = ZipFile.OpenRead(hwpx)) Check(zip.GetEntry("Contents/content.hpf") is not null, "HWPX structure");
var hwp = (await Convert(hwpx, "hwp")).Single();
var progress = new List<int>();
var page = (await conversion.RunWithOptionsAsync(hwp, "png", output, false, CancellationToken.None, progress: value =>
{
    Check(!Directory.EnumerateDirectories(output).Any(), "No staging folders while converting");
    progress.Add(value);
})).Single();
Check(progress.SequenceEqual(progress.Order()) && progress.Any(value => value is > 5 and < 90) && progress.Last() == 100,
    "HWP page progress and completion");
using (var image = new MagickImage(page)) Check(image.Width > 100 && image.Height > 100, "HWP page renders");
Check(new FileInfo((await Convert(hwp, "pdf")).Single()).Length > 500, "HWP PDF");
Console.WriteLine("PASS image, PDF, HWPX and HWP rendering, progress, no output staging directory");

var binding = new ShelfBinding(6, 0x4d);
Check(binding.IsValid && binding.Label == "Ctrl+Shift+M", "Custom hotkey");
Check(!new ShelfBinding(4, 0x57).IsValid && !new ShelfBinding(2, 0x7b).IsValid, "Reserved/invalid hotkey");
Console.WriteLine("PASS shortcut validation");

await OfficePdfSmoke.RunAsync(folder, output, conversion);

if (args.Length is 2 or 3)
{
    var samples = Path.GetFullPath(args[0]);
    var exports = Directory.CreateDirectory(args[1]).FullName;
    var useInstalledOffice = args.Length == 3 && args[2] == "--installed-office";
    var external = new Engines();
    if (useInstalledOffice) external.Refresh();
    var sampleConversion = new Conversion(external);
    foreach (var path in Directory.EnumerateFiles(samples).Where(OfficePdf.Supports))
    {
        try
        {
            if (useInstalledOffice && !external.HasMicrosoftOffice(path))
                throw new IOException($"Local Microsoft Office not registered for {Path.GetFileName(path)}");
            var results = await Task.Run(() => sampleConversion.RunAsync(path, "pdf", exports, CancellationToken.None));
            using var samplePdf = PdfSharp.Pdf.IO.PdfReader.Open(results.Single(), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
            if (useInstalledOffice && !samplePdf.Info.Creator.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Local Microsoft Office was bypassed: {Path.GetFileName(path)} ({samplePdf.Info.Creator})");
            Console.WriteLine($"PASS {Path.GetFileName(path)}: {results.Single()}");
        }
        catch (OfficeLayoutException error) when (!useInstalledOffice && Path.GetFileName(path) is "머리말.docx" or "숨긴 데이터.xlsx")
        {
            Console.WriteLine($"PASS expected refusal {Path.GetFileName(path)}: {error.Message.Split('\n')[0]}");
        }
    }
}

Task<string[]> Convert(string input, string target) =>
    conversion.RunAsync(input, target, output, CancellationToken.None);

static string Hash(string path) => System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
}

static async Task Fails<T>(Func<Task<string[]>> run) where T : Exception
{
    try { await run(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

file sealed class TemporaryDirectory(string path) : IDisposable
{
    public void Dispose() => Directory.Delete(path, recursive: true);
}
