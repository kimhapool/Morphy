using System.Net.Http;
using System.Security.Cryptography;

namespace Morphy;

internal static class OfficeEngine
{
    public const string Version = "26.8.3";
    public const string SourcePage = "https://www.libreoffice.org/download/download-libreoffice/";
    private const string Package = "LibreOffice_26.8.3_Win_x86-64.msi";
    private const string PackageUrl = "https://download.documentfoundation.org/libreoffice/stable/26.8.3/win/x86_64/" + Package;
    private const string ArchiveUrl = "https://downloadarchive.documentfoundation.org/libreoffice/old/26.8.3.1/win/x86_64/LibreOffice_26.8.3.1_Win_x86-64.msi";
    private const string Sha256 = "0E6918C273EABBDBBD800EE0DACBBF130A14C13C2E4CEC861B06DD59E015BF94";
    private const long PackageBytes = 376311808;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static string RuntimeDirectory(string root) => Path.Combine(root, "office-" + Version);
    public static string Executable(string root) => Path.Combine(RuntimeDirectory(root), "program", "soffice.exe");
    public static string Root => Path.Combine(Store.Folder, "engines");

    public static async Task PrepareAsync(string root, string? downloadedPackage, IProgress<string>? progress, CancellationToken token)
    {
        if (File.Exists(Executable(root))) return;
        Directory.CreateDirectory(root);
        var working = Path.Combine(root, ".lo-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(working);
        try
        {
            var packagePath = downloadedPackage ?? Path.Combine(working, Package);
            if (downloadedPackage is null) await DownloadAsync(packagePath, progress, token).ConfigureAwait(false);
            progress?.Report("Office 엔진 검증 중…");
            using (var package = File.OpenRead(packagePath))
            {
                if (package.Length != PackageBytes ||
                    !Convert.ToHexString(await SHA256.HashDataAsync(package, token).ConfigureAwait(false)).Equals(Sha256, StringComparison.Ordinal))
                    throw new IOException("Office 엔진의 SHA-256이 공식 배포 파일과 일치하지 않습니다.");
            }

            var extracted = Path.Combine(working, "r");
            Directory.CreateDirectory(extracted);
            progress?.Report("Office 엔진 파일 준비 중…");
            await Engines.RunAsync(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                ["/a", packagePath, "TARGETDIR=" + extracted, "/qn", "/norestart"], token).ConfigureAwait(false);
            var program = Path.Combine(extracted, "program");
            if (!File.Exists(Path.Combine(program, "soffice.exe")) || !File.Exists(Path.Combine(program, "soffice.com")))
                throw new IOException("공식 패키지에서 Office 변환 엔진을 찾지 못했습니다.");
            var runtimes = Path.Combine(extracted, "System64");
            if (Directory.Exists(runtimes))
                foreach (var dll in Directory.EnumerateFiles(runtimes, "*.dll"))
                    File.Copy(dll, Path.Combine(program, Path.GetFileName(dll)), overwrite: false);
            foreach (var adminPackage in Directory.EnumerateFiles(extracted, "*.msi"))
                File.Delete(adminPackage);

            token.ThrowIfCancellationRequested();
            try { Directory.Move(extracted, RuntimeDirectory(root)); }
            catch (IOException) when (File.Exists(Executable(root))) { }
        }
        finally
        {
            try { Directory.Delete(working, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task DownloadAsync(string path, IProgress<string>? progress, CancellationToken token)
    {
        using var response = await GetPackageAsync(token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var destination = File.Create(path);
        var buffer = new byte[256 * 1024];
        var lastPercent = -1;
        long received = 0;
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            received += count;
            if (received > PackageBytes) throw new IOException("Office 엔진 패키지 크기가 예상과 다릅니다.");
            await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            var percent = (int)(100 * received / PackageBytes);
            if (percent == lastPercent) continue;
            lastPercent = percent;
            progress?.Report($"Office 엔진 다운로드 {percent}%");
        }
    }

    private static async Task<HttpResponseMessage> GetPackageAsync(CancellationToken token)
    {
        var response = await Http.GetAsync(PackageUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode is not (System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)) return response;
        response.Dispose();
        return await Http.GetAsync(ArchiveUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
    }
}
