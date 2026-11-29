namespace Morphy;

internal enum WorkStatus { Ready, Waiting, Running, Complete, Failed, Canceled }

internal sealed class WorkItem(string path)
{
    public string Path { get; } = path;
    public WorkStatus Status { get; set; }
    public string? Format { get; set; }
    public string? Error { get; set; }
    public string? OutputFolder { get; set; }
    public string[] Outputs { get; set; } = [];
    public bool CanConvert => Status is WorkStatus.Ready or WorkStatus.Failed or WorkStatus.Canceled;
    public bool IsActive => Status is WorkStatus.Waiting or WorkStatus.Running;
}

internal sealed record BatchResult(string Format, int Completed, int Failed, int Canceled, bool FromOverlay);

internal sealed class WorkQueue(Store store, Engines engines)
{
    private sealed record Batch(WorkItem[] Items, string Target, string? OutputFolder, bool FromOverlay);
    private readonly Queue<Batch> pending = new();
    private readonly Conversion conversion = new(engines);
    private CancellationTokenSource? cancellation;
    private bool draining;
    public List<WorkItem> Items { get; } = [];
    public event Action? Changed;
    public event Action<BatchResult>? BatchFinished;
    public bool IsBusy => draining;
    public bool IsCanceling => cancellation?.IsCancellationRequested == true;
    public Task Idle { get; private set; } = Task.CompletedTask;
    public string? Message { get; private set; }
    public int Processed { get; private set; }
    public int Scheduled { get; private set; }

    public void Add(IEnumerable<string> paths)
    {
        var files = Normalize(paths);
        var supported = files.Where(path => Formats.Kind(path) != Family.Unknown && File.Exists(path)).ToArray();
        var existing = Items.Where(item => item.Status != WorkStatus.Complete)
            .Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in supported)
        {
            if (!existing.Add(file)) continue;
            Items.RemoveAll(item => item.Status == WorkStatus.Complete &&
                string.Equals(item.Path, file, StringComparison.OrdinalIgnoreCase));
            Items.Add(new WorkItem(file));
        }
        var omitted = files.Length - supported.Length;
        Message = omitted == 0 ? null : $"지원하지 않는 파일 또는 폴더 {omitted}개를 추가하지 못했습니다.";
        Changed?.Invoke();
    }

    public void Remove(WorkItem item)
    {
        if (item.IsActive) return;
        Items.Remove(item);
        Changed?.Invoke();
    }

    public void Clear()
    {
        Items.RemoveAll(item => !item.IsActive);
        Message = null;
        Changed?.Invoke();
    }

    public void StartMain(string format, string? outputFolder)
    {
        var items = Items.Where(item => item.CanConvert).ToArray();
        if (items.Length == 0) return;
        Enqueue(new Batch(items, format, outputFolder, false));
    }

    public void StartOverlay(string[] paths, string target, string? outputFolder)
    {
        if (IsCanceling) { Add(paths); return; }
        var newItems = Normalize(paths).Where(File.Exists).Select(path => new WorkItem(path)).ToArray();
        if (newItems.Length == 0) return;
        foreach (var item in newItems)
        {
            Items.RemoveAll(other => !other.IsActive && string.Equals(item.Path, other.Path, StringComparison.OrdinalIgnoreCase));
            Items.Add(item);
        }
        Enqueue(new Batch(newItems, target, outputFolder, true));
    }

    public void Retry(WorkItem item)
    {
        if (IsCanceling || !Items.Contains(item) || item.Status != WorkStatus.Failed || item.Format is null) return;
        Enqueue(new Batch([item], item.Format, item.OutputFolder, false));
    }

    private static string[] Normalize(IEnumerable<string> paths) =>
        paths.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private void Enqueue(Batch batch)
    {
        foreach (var item in batch.Items)
        {
            item.Status = WorkStatus.Waiting;
            item.Format = batch.Target;
            item.OutputFolder = batch.OutputFolder;
            item.Error = null;
            item.Outputs = [];
        }
        Message = null;
        Scheduled += batch.Items.Length;
        pending.Enqueue(batch);
        if (draining)
        {
            Changed?.Invoke();
            return;
        }
        draining = true;
        cancellation = new CancellationTokenSource();
        Idle = Drain(cancellation);
    }

    public void Cancel()
    {
        cancellation?.Cancel();
        Changed?.Invoke();
    }

    private async Task Drain(CancellationTokenSource source)
    {
        var token = source.Token;
        try
        {
            while (pending.TryDequeue(out var batch))
            {
                foreach (var item in batch.Items)
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        item.Status = WorkStatus.Running;
                        Changed?.Invoke();
                        item.Outputs = await Task.Run(() =>
                            conversion.RunAsync(item.Path, batch.Target, batch.OutputFolder, token), token);
                        item.Status = WorkStatus.Complete;
                        store.Remember(new HistoryItem(item.Path, batch.Target, item.Outputs, DateTimeOffset.Now));
                    }
                    catch (OperationCanceledException) { item.Status = WorkStatus.Canceled; }
                    catch (Exception error)
                    {
                        item.Status = WorkStatus.Failed;
                        item.Error = error.Message;
                    }
                    Processed++;
                    Changed?.Invoke();
                }
                var completed = batch.Items.Count(item => item.Status == WorkStatus.Complete);
                var failed = batch.Items.Count(item => item.Status == WorkStatus.Failed);
                var canceled = batch.Items.Length - completed - failed;
                Message = failed > 0 || canceled > 0
                    ? $"완료 {completed}개 · 실패 {failed}개 · 취소 {canceled}개"
                    : $"{completed}개 파일 변환 완료";
                BatchFinished?.Invoke(new BatchResult(batch.Target, completed, failed, canceled, batch.FromOverlay));
            }
        }
        finally
        {
            draining = false;
            cancellation = null;
            source.Dispose();
            Processed = 0;
            Scheduled = 0;
            Changed?.Invoke();
        }
    }
}
