namespace Morphy;

internal enum WorkStatus { Ready, Waiting, Running, Complete, Failed, Canceled }

internal sealed class WorkItem(string path)
{
    public string Path { get; } = path;
    public WorkStatus Status { get; set; }
    public string? Format { get; set; }
    public string? Error { get; set; }
    public string? Warning { get; set; }
    public string? OutputFolder { get; set; }
    public bool AllSheets { get; set; }
    public int Percent { get; set; }
    public string[] Outputs { get; set; } = [];
    public bool CanConvert => Status is WorkStatus.Ready or WorkStatus.Failed or WorkStatus.Canceled;
    public bool IsActive => Status is WorkStatus.Waiting or WorkStatus.Running;
}

internal sealed record BatchResult(string Format, int Completed, int Failed, int Canceled, string? Warning, bool FromOverlay);

internal sealed class WorkQueue(Store store, Engines engines)
{
    private sealed record Batch(WorkItem[] Items, string Target, string? OutputFolder, bool AllSheets, bool FromOverlay);
    private readonly Queue<Batch> pending = new();
    private readonly Conversion conversion = new(engines);
    private CancellationTokenSource? cancellation;
    private readonly Dictionary<WorkItem, CancellationTokenSource> running = [];
    private bool draining;
    public List<WorkItem> Items { get; } = [];
    public event Action? Changed;
    public event Action? ProgressChanged;
    public event Action<BatchResult>? BatchFinished;
    public bool IsBusy => draining;
    public bool IsCanceling => cancellation?.IsCancellationRequested == true;
    public Task Idle { get; private set; } = Task.CompletedTask;
    public string? Message { get; private set; }
    public int Processed { get; private set; }
    public int Scheduled { get; private set; }
    public int Percent => Scheduled == 0 ? 0 : (int)((100L * Processed + running.Keys.Sum(item => item.Percent)) / Scheduled);
    public WorkItem? Current => running.Keys.FirstOrDefault();
    public bool FromOverlay { get; private set; }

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
        Enqueue(new Batch(items, format, outputFolder, store.AllSheets, false));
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
        Enqueue(new Batch(newItems, target, outputFolder, store.AllSheets, true));
    }

    public void Retry(WorkItem item)
    {
        if (IsCanceling || !Items.Contains(item) || item.Status != WorkStatus.Failed || item.Format is null) return;
        Enqueue(new Batch([item], item.Format, item.OutputFolder, item.AllSheets, false));
    }

    private static string[] Normalize(IEnumerable<string> paths) =>
        paths.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private void Enqueue(Batch batch)
    {
        foreach (var item in batch.Items)
        {
            item.Status = WorkStatus.Waiting;
            item.Percent = 0;
            item.Format = batch.Target;
            item.OutputFolder = batch.OutputFolder;
            item.AllSheets = batch.AllSheets;
            item.Error = null;
            item.Warning = null;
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

    public void Cancel(WorkItem item)
    {
        if (item.Status == WorkStatus.Waiting)
        {
            item.Status = WorkStatus.Canceled;
            Processed++;
        }
        else if (running.TryGetValue(item, out var source)) source.Cancel();
        Changed?.Invoke();
    }

    private async Task ConvertItem(WorkItem item, Batch batch, CancellationToken token)
    {
        if (item.Status == WorkStatus.Canceled) return;
        using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        running.Add(item, source);
        try
        {
            source.Token.ThrowIfCancellationRequested();
            item.Status = WorkStatus.Running;
            Changed?.Invoke();
            string? warning = null;
            IProgress<int> progress = new Progress<int>(value =>
            {
                if (!running.TryGetValue(item, out var active) || active != source || value <= item.Percent) return;
                item.Percent = value;
                ProgressChanged?.Invoke();
            });
            var lastReported = 0;
            void Report(int percent)
            {
                lock (progress)
                {
                    if (percent <= lastReported) return;
                    lastReported = percent;
                    progress.Report(percent);
                }
            }
            item.Outputs = await Task.Run(() => conversion.RunWithOptionsAsync(item.Path, batch.Target,
                batch.OutputFolder, batch.AllSheets, source.Token,
                message => warning = warning is null ? message : warning + "\n" + message, Report), source.Token);
            item.Warning = warning;
            item.Percent = 100;
            item.Status = WorkStatus.Complete;
            store.Remember(new HistoryItem(item.Path, batch.Target, item.Outputs, DateTimeOffset.Now));
        }
        catch (OperationCanceledException) { item.Status = WorkStatus.Canceled; }
        catch (Exception error)
        {
            item.Status = WorkStatus.Failed;
            item.Error = DescribeFailure(error);
        }
        finally
        {
            running.Remove(item);
            Processed++;
            Changed?.Invoke();
        }
    }

    private async Task Drain(CancellationTokenSource source)
    {
        var token = source.Token;
        try
        {
            while (pending.TryDequeue(out var batch))
            {
                FromOverlay = batch.FromOverlay;
                // Queue state and history stay on the dispatcher. Only independent document engines overlap.
                var parallel = batch.Items.All(item => Formats.Kind(item.Path) == Family.Hangul)
                    && batch.Target is not ("docx" or "odt" or "rtf");
                var limit = Formats.IsPageImage(batch.Target) ? 2 : 4;
                var workers = parallel ? Math.Clamp(Environment.ProcessorCount / 2, 1, limit) : 1;
                var next = 0;
                async Task RunWorker()
                {
                    while (next < batch.Items.Length)
                        await ConvertItem(batch.Items[next++], batch, token);
                }
                await Task.WhenAll(Enumerable.Range(0, Math.Min(workers, batch.Items.Length)).Select(_ => RunWorker()));
                var completed = batch.Items.Count(item => item.Status == WorkStatus.Complete);
                var failed = batch.Items.Count(item => item.Status == WorkStatus.Failed);
                var canceled = batch.Items.Length - completed - failed;
                Message = failed > 0 || canceled > 0
                    ? $"완료 {completed}개 · 실패 {failed}개 · 취소 {canceled}개"
                    : Items.All(item => item.Status == WorkStatus.Complete) ? null : $"{completed}개 파일 변환 완료";
                var batchWarning = batch.Items.FirstOrDefault(item => item.Status == WorkStatus.Complete && item.Warning is not null)?.Warning;
                BatchFinished?.Invoke(new BatchResult(batch.Target, completed, failed, canceled, batchWarning, batch.FromOverlay));
            }
        }
        finally
        {
            draining = false;
            FromOverlay = false;
            cancellation = null;
            source.Dispose();
            Processed = 0;
            Scheduled = 0;
            Changed?.Invoke();
        }
    }

    private static string DescribeFailure(Exception error) => error switch
    {
        FileNotFoundException => "원본 파일을 찾을 수 없습니다. 파일을 옮겼다면 새 위치에서 다시 추가하세요.",
        UnauthorizedAccessException => "파일에 접근할 수 없습니다. 원본과 저장 폴더의 권한을 확인하세요.",
        InvalidDataException or System.Xml.XmlException or System.Text.Json.JsonException =>
            "파일의 내용이 형식에 맞지 않습니다. 원본을 열 수 있는지 확인하세요.\n" + error.Message,
        IOException when (error.HResult & 0xffff) is 39 or 112 =>
            "저장 공간이 부족합니다. 공간을 확보한 뒤 다시 시도하세요.",
        IOException when (error.HResult & 0xffff) is 32 or 33 =>
            "다른 프로그램이 파일을 사용 중입니다. 파일을 닫은 뒤 다시 시도하세요.",
        _ => error.Message
    };
}
