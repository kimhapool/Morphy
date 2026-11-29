using System.IO.Pipes;
using System.Diagnostics;
using System.Text;

namespace Morphy;

internal sealed class ShellRequests(Action<string> received) : IDisposable
{
    private static readonly string PipeName = $"Kixha.Morphy.Convert.{SessionId()}";
    private readonly CancellationTokenSource stop = new();
    private readonly Action<string> received = received;

    public async Task Listen()
    {
        var cancellation = stop.Token;
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancellation).ConfigureAwait(false);
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var path = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                if (path is not null && Valid(path)) received(path);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { await Task.Delay(100).ConfigureAwait(false); }
        }
    }

    public static bool Send(string path)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1800);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false));
            writer.WriteLine(path);
            return true;
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    public static string? Parse(string[] args) =>
        args is [ "--convert", var path ] && Valid(path) ? path : null;

    private static bool Valid(string path) => Path.IsPathFullyQualified(path) && File.Exists(path);

    private static int SessionId()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}
