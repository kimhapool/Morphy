using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Morphy;

internal static class Rhwp
{
    private const string ExecutableHash = "9DDF57BA8A6888D4B9EE36A29188189334B8F0D7901496A60473BF401643A24B";
    private static readonly SemaphoreSlim InstallLock = new(1);
    private static string? executable;

    public static async Task RunAsync(string staging, string[] arguments, CancellationToken token,
        Action<int, int>? pageProgress = null)
    {
        var path = await InstallAsync(token).ConfigureAwait(false);
        int total = 0, done = 0;
        await Engines.RunAsync(path, arguments, token, staging, Encoding.UTF8, TimeSpan.FromMinutes(8),
            pageProgress is null ? null : ReadPage).ConfigureAwait(false);

        void ReadPage(string line)
        {
            if (line.StartsWith("문서 로드 완료:", StringComparison.Ordinal) && line.EndsWith("페이지)", StringComparison.Ordinal))
            {
                var start = line.LastIndexOf('(') + 1;
                if (start > 0 && start < line.Length - 4 && int.TryParse(line.AsSpan(start..^4), out var pages) && pages > 0)
                {
                    total = pages;
                    pageProgress?.Invoke(0, total);
                }
            }
            else if (total > 0 && done < total && line.TrimStart().StartsWith('→'))
                pageProgress?.Invoke(++done, total);
        }
    }

    private static async Task<string> InstallAsync(CancellationToken token)
    {
        await InstallLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (executable is not null && File.Exists(executable)) return executable;
            var parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Kixha", "Morphy", "engines");
            var folder = Path.Combine(parent, "rhwp-0.9.1");
            var target = Path.Combine(folder, "rhwp.exe");
            if (!Matches(target))
            {
                Directory.CreateDirectory(parent);
                var staging = Path.Combine(parent, "rhwp-" + Guid.NewGuid().ToString("N"));
                try
                {
                    using var resource = typeof(Rhwp).Assembly.GetManifestResourceStream("Morphy.Rhwp.zip")
                        ?? throw new IOException("실행 파일에 한글 변환 엔진이 포함되어 있지 않습니다.");
                    ZipFile.ExtractToDirectory(resource, staging);
                    token.ThrowIfCancellationRequested();
                    var package = Path.Combine(staging, "rhwp");
                    if (!Matches(Path.Combine(package, "rhwp.exe")))
                        throw new IOException("한글 변환 엔진의 무결성을 확인할 수 없습니다.");
                    try
                    {
                        if (Directory.Exists(folder) && !Matches(target))
                            Directory.Move(folder, Path.Combine(parent, "rhwp-replaced-" + Guid.NewGuid().ToString("N")));
                        Directory.Move(package, folder);
                    }
                    catch (IOException) when (Matches(target)) { }
                }
                finally
                {
                    try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            return executable = target;
        }
        finally { InstallLock.Release(); }
    }

    private static bool Matches(string path)
    {
        if (!File.Exists(path)) return false;
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)) == ExecutableHash;
    }
}
