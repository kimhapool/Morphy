using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Xml;

namespace Morphy;

internal static class MicrosoftOffice
{
    internal const string WorkerCommand = "--office-pdf-worker";
    private const int DisableMacros = 3;
    private const string Unavailable = "설치된 Microsoft Office에서 문서를 열 수 없습니다.";

    internal sealed record Application(string ProgId, string ProcessName, string DisplayName, string PackagePart);

    private static readonly Application Word = new("Word.Application", "WINWORD", "Word", "word/document.xml");
    private static readonly Application Excel = new("Excel.Application", "EXCEL", "Excel", "xl/workbook.xml");
    private static readonly Application PowerPoint = new("PowerPoint.Application", "POWERPNT", "PowerPoint", "ppt/presentation.xml");
    internal static readonly Application[] Applications = [Word, Excel, PowerPoint];

    public static Application? For(string path) => Formats.Extension(path) switch
    {
        "docx" => Word,
        "xlsx" => Excel,
        "pptx" => PowerPoint,
        _ => null
    };

    public static bool IsRegistered(Application app)
    {
        try { return Type.GetTypeFromProgID(app.ProgId) is not null; }
        catch (Exception error) when (error is COMException or System.Security.SecurityException) { return false; }
    }

    public static async Task ExportPdfAsync(string input, string output, CancellationToken token)
    {
        var app = For(input) ?? throw new OfficeRouteException(Unavailable);
        if (IsRunning(app))
            throw new OfficeRouteException($"{app.DisplayName}이 실행 중입니다. 문서를 저장하고 {app.DisplayName}을 종료한 뒤 다시 시도하세요.");
        var staged = Path.Combine(Path.GetDirectoryName(output)!, "office-source" + Path.GetExtension(input));
        if (new FileInfo(input).Length > 256L * 1024 * 1024)
            throw new OfficeRouteException("설치된 Office 변환은 원본 256 MiB까지 지원합니다.");
        token.ThrowIfCancellationRequested();
        File.Copy(input, staged);
        var program = System.Reflection.Assembly.GetEntryAssembly() == typeof(App).Assembly
            ? Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Morphy.exe")
            : Path.Combine(AppContext.BaseDirectory, "Morphy.exe");
        try
        {
            await Engines.RunAsync(program, [WorkerCommand, staged, output], token,
                outputEncoding: System.Text.Encoding.UTF8, maximumDuration: TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
        {
            throw new OfficeRouteException(error.Message, error);
        }
        if (!File.Exists(output)) throw new OfficeRouteException(Unavailable);
    }

    internal static int RunWorker(string[] args)
    {
        try
        {
            if (args is not [WorkerCommand, var input, var output] || !Path.IsPathFullyQualified(input) ||
                !Path.IsPathFullyQualified(output) || Path.GetFileNameWithoutExtension(input) != "office-source" ||
                Path.GetFileName(output) != "office-render.pdf" ||
                !string.Equals(Path.GetDirectoryName(input), Path.GetDirectoryName(output), StringComparison.OrdinalIgnoreCase) ||
                For(input) is not { } app || File.Exists(output)) return 2;
            if (IsRunning(app))
                throw new OfficeRouteException($"{app.DisplayName}이 실행 중입니다. 종료한 뒤 다시 시도하세요.");
            ValidatePackage(input, app, CancellationToken.None);
            Export(app, input, output);
            return 0;
        }
        catch (Exception error)
        {
            using var output = new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(false));
            output.WriteLine(error is OfficeRouteException ? error.Message
                : $"Microsoft Office에서 PDF를 만들지 못했습니다. Office 인증 상태와 문서를 확인하세요. (0x{error.HResult:X8})");
            return 1;
        }
    }

    private static bool IsRunning(Application app)
    {
        using var current = Process.GetCurrentProcess();
        var processes = Process.GetProcessesByName(app.ProcessName);
        try { return processes.Any(process => !process.HasExited && process.SessionId == current.SessionId); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static void ValidatePackage(string path, Application app, CancellationToken token)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > 256L * 1024 * 1024) throw new OfficeRouteException("설치된 Office 변환은 원본 256 MiB까지 지원합니다.");
            using var package = new ZipArchive(file, ZipArchiveMode.Read);
            if (package.GetEntry(app.PackagePart) is null || package.Entries.Count > 8192 ||
                package.Entries.Sum(entry => entry.Length) > 1024L * 1024 * 1024)
                throw new OfficeRouteException("Office 문서의 종류 또는 압축 해제 크기를 확인해 주세요.");
            using var manifest = OpenXml(package.GetEntry("[Content_Types].xml") ??
                throw new OfficeRouteException("Office 문서의 형식 정보를 확인할 수 없습니다."));
            while (manifest.Read())
            {
                var type = manifest.GetAttribute("ContentType");
                if (type is not null && (type.Contains("macro", StringComparison.OrdinalIgnoreCase) ||
                    type.Contains("vbaProject", StringComparison.OrdinalIgnoreCase) ||
                    type.Contains("activeX", StringComparison.OrdinalIgnoreCase)))
                    throw new OfficeRouteException("매크로 또는 ActiveX가 포함된 문서는 Office 자동 변환에서 열지 않습니다.");
            }
            foreach (var entry in package.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.FullName.Equals("xl/connections.xml", StringComparison.OrdinalIgnoreCase))
                    throw new OfficeRouteException("외부 데이터 연결이 포함된 문서는 Office 자동 변환에서 열지 않습니다.");
                if (!entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) continue;
                using var reader = OpenXml(entry);
                while (reader.Read())
                {
                    if (string.Equals(reader.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)
                        && reader.GetAttribute("Type")?.EndsWith("/hyperlink", StringComparison.Ordinal) != true)
                        throw new OfficeRouteException("외부 연결이 포함된 문서는 Office 자동 변환에서 열지 않습니다.");
                }
            }
        }
        catch (Exception error) when (error is InvalidDataException or XmlException or OverflowException)
        {
            throw new OfficeRouteException("암호가 설정되었거나 Office 문서 형식이 올바르지 않습니다.", error);
        }
    }

    private static XmlReader OpenXml(ZipArchiveEntry entry) => XmlReader.Create(entry.Open(), new XmlReaderSettings
    {
        CloseInput = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 4 * 1024 * 1024
    });

    private static void Export(Application app, string input, string output)
    {
        var type = Type.GetTypeFromProgID(app.ProgId) ?? throw new OfficeRouteException(Unavailable);
        dynamic office = Activator.CreateInstance(type) ?? throw new OfficeRouteException(Unavailable);
        dynamic? collection = null;
        dynamic? document = null;
        var ownsSession = false;
        int? security = null;
        int? alerts = null;
        bool? events = null;
        try
        {
            collection = app == Word ? office.Documents : app == Excel ? office.Workbooks : office.Presentations;
            if ((int)collection.Count != 0) throw new OfficeRouteException($"{app.DisplayName}에 열린 문서가 있습니다.");
            ownsSession = true;
            security = (int)office.AutomationSecurity;
            office.AutomationSecurity = DisableMacros;
            alerts = app == Excel ? (office.DisplayAlerts ? 1 : 0) : (int)office.DisplayAlerts;
            if (app == Excel)
            {
                events = (bool)office.EnableEvents;
                office.EnableEvents = false;
                office.DisplayAlerts = false;
                document = collection.Open(input, UpdateLinks: 0, ReadOnly: true, Password: "", IgnoreReadOnlyRecommended: true, AddToMru: false);
                office.AutomationSecurity = security.Value;
                document.ExportAsFixedFormat(0, output, 0, true, false);
            }
            else if (app == Word)
            {
                office.DisplayAlerts = 0;
                document = collection.OpenNoRepairDialog(input, ConfirmConversions: false, ReadOnly: true, AddToRecentFiles: false,
                    PasswordDocument: "", PasswordTemplate: "", Visible: false, NoEncodingDialog: true);
                office.AutomationSecurity = security.Value;
                document.ExportAsFixedFormat(output, 17, false, 0, 0, 1, 1, 0, true, true, 0, true, true, false);
            }
            else
            {
                office.DisplayAlerts = 1; // ppAlertsNone
                document = collection.Open(input, -1, 0, 0);
                office.AutomationSecurity = security.Value;
                document.SaveCopyAs(output, 32);
            }
        }
        finally
        {
            if (document is not null)
            {
                Safe(() => { if (app == PowerPoint) document.Close(); else document.Close(false); });
                Marshal.FinalReleaseComObject(document);
            }
            if (security.HasValue) Safe(() => office.AutomationSecurity = security.Value);
            if (alerts.HasValue)
                Safe(() => { if (app == Excel) office.DisplayAlerts = alerts.Value != 0; else office.DisplayAlerts = alerts.Value; });
            if (events.HasValue) Safe(() => office.EnableEvents = events.Value);
            if (ownsSession && collection is not null)
                Safe(() => { if ((int)collection.Count == 0) { if (app == Word) office.Quit(false); else office.Quit(); } });
            if (collection is not null) Marshal.FinalReleaseComObject(collection);
            Marshal.FinalReleaseComObject(office);
        }
    }

    private static void Safe(Action action)
    {
        try { action(); }
        catch (COMException) { }
    }
}

internal sealed class OfficeRouteException(string message, Exception? inner = null) : IOException(message, inner);
