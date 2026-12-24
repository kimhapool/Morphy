using System.Diagnostics;
using System.Text;

namespace Morphy;

internal sealed class EngineProcessException(string message) : IOException(message);

internal sealed class Engines
{
    public string? Ffmpeg { get; private set; }
    public string? LibreOffice { get; private set; }
    private MicrosoftOffice.Application[] microsoftOffice = [];
    public IReadOnlyList<MicrosoftOffice.Application> InstalledOffice => microsoftOffice;
    public bool PreferMicrosoftOffice { get; set; } = true;

    public void Refresh()
    {
        var winGet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WinGet", "Links");
        Ffmpeg = Find("ffmpeg.exe", Path.Combine(AppContext.BaseDirectory, "engines", "ffmpeg.exe"),
            Path.Combine(winGet, "ffmpeg.exe"));
        LibreOffice = Find("soffice.exe", Path.Combine(AppContext.BaseDirectory, "engines", "LibreOffice", "program", "soffice.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreOffice", "program", "soffice.exe"));
        var localOffice = OfficeEngine.Executable(OfficeEngine.Root);
        if (LibreOffice is null && File.Exists(localOffice)) LibreOffice = localOffice;
        microsoftOffice = MicrosoftOffice.Applications.Where(MicrosoftOffice.IsRegistered).ToArray();
    }

    public static string DisplayName(Engine engine) => engine switch
    {
        Engine.Ffmpeg => "FFmpeg",
        Engine.LibreOffice or Engine.RhwpWithLibreOffice => "Office 엔진",
        _ => "내장 엔진"
    };

    public bool IsReady(Engine engine) => engine switch
    {
        Engine.Ffmpeg => Ffmpeg is not null,
        Engine.LibreOffice or Engine.RhwpWithLibreOffice => LibreOffice is not null,
        _ => true
    };

    public bool IsReady(Format format, string input) => IsReady(format.Engine) ||
        ((format.Engine is Engine.LibreOffice or Engine.RhwpWithLibreOffice) &&
         (format.Key is "pdf" or "hwp" or "hwpx" || Formats.IsPageImage(format.Key)) &&
         OfficePdf.Supports(input));

    public bool HasMicrosoftOffice(string input) => MicrosoftOffice.For(input) is { } app && microsoftOffice.Contains(app);

    private static string? Find(string name, params string[] direct)
    {
        var match = direct.FirstOrDefault(File.Exists);
        if (match is not null) return match;
        var variables = new[]
        {
            Environment.GetEnvironmentVariable("Path"),
            Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine)
        };
        foreach (var directory in variables.SelectMany(value => (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)))
        {
            var path = Environment.ExpandEnvironmentVariables(directory.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(path)) continue;
            match = Path.Combine(path, name);
            if (File.Exists(match)) return match;
        }
        return null;
    }

    public static string? WinGet()
    {
        var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");
        return Find("winget.exe", Path.Combine(apps, "winget.exe"));
    }

    public static async Task RunAsync(string program, IEnumerable<string> arguments, CancellationToken token,
        string? workingDirectory = null, Encoding? outputEncoding = null, TimeSpan? maximumDuration = null,
        Action<string>? onLine = null)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = outputEncoding,
            StandardErrorEncoding = outputEncoding,
            WorkingDirectory = workingDirectory ?? ""
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException("변환 엔진을 시작할 수 없습니다.");
        var errors = ReadTailAsync(process.StandardError, onLine);
        var output = ReadTailAsync(process.StandardOutput, onLine);
        using var deadline = maximumDuration.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
        if (maximumDuration.HasValue) deadline!.CancelAfter(maximumDuration.Value);
        var waitToken = deadline?.Token ?? token;
        try
        {
            await process.WaitForExitAsync(waitToken).ConfigureAwait(false);
            await Task.WhenAll(errors, output).WaitAsync(waitToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            if (!token.IsCancellationRequested)
                throw new IOException("문서 변환 엔진의 응답 시간이 초과되었습니다.");
            throw;
        }
        var error = await errors.ConfigureAwait(false);
        var text = await output.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new EngineProcessException(string.IsNullOrWhiteSpace(error)
                ? string.IsNullOrWhiteSpace(text) ? $"변환 엔진 오류 ({process.ExitCode})." : text
                : error);
    }

    private static async Task<string> ReadTailAsync(StreamReader reader, Action<string>? onLine)
    {
        var buffer = new char[2048];
        var tail = new System.Text.StringBuilder();
        var line = onLine is null ? null : new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            tail.Append(buffer, 0, count);
            if (tail.Length > 2800) tail.Remove(0, tail.Length - 2800);
            if (onLine is null || line is null) continue;
            for (var i = 0; i < count; i++)
            {
                if (buffer[i] == '\n')
                {
                    onLine(line.ToString().TrimEnd('\r'));
                    line.Clear();
                }
                else if (line.Length < 4096) line.Append(buffer[i]);
            }
        }
        return tail.ToString().Trim();
    }
}
