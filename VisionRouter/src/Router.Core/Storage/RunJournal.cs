using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Router.Core;

/// <summary>Local journal for one simulator. The controller owns the event sequence.</summary>
public sealed partial class RunJournal
{
    // The controller and history view can use different instances in the same process.
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    private readonly string _directory;
    private readonly string _log;
    private long _verifiedLength;

    public RunJournal(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        _log = Path.Combine(_directory, "events.jsonl");
        lock (Gate)
        {
            Directory.CreateDirectory(_directory);
            using var file = OpenLog(FileAccess.Read, FileMode.OpenOrCreate);
        }
    }

    public void Append(RunEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        Validate(e);
        byte[] record = JsonSerializer.SerializeToUtf8Bytes(e, Json);
        lock (Gate)
        {
            using var file = OpenLog(FileAccess.ReadWrite);
            // Validate a pre-existing file once and recheck after another writer or a failed write.
            if (file.Length != _verifiedLength)
            {
                long committed = Scan(file, static _ => { });
                if (committed < file.Length)
                {
                    file.Position = committed;
                    string fragment = Path.Combine(_directory, $"uncommitted-{Guid.NewGuid():N}.bin");
                    WriteAtomic(fragment, output => file.CopyTo(output), overwrite: false);
                    file.SetLength(committed);
                }
            }
            file.Position = file.Length;
            file.Write(record);
            file.WriteByte((byte)'\n');
            file.Flush(flushToDisk: true);
            _verifiedLength = file.Length;
        }
    }

    public RunEvent[] ReadRecent(int count)
    {
        if (count <= 0) return [];
        // Keep only the requested rows. The append order breaks ties between equal instants.
        var recent = new PriorityQueue<RunEvent, (DateTimeOffset Time, long Sequence)>();
        long sequence = 0;
        lock (Gate)
        {
            using var file = OpenLog(FileAccess.Read);
            Scan(file, e =>
            {
                var key = (e.Time, sequence++);
                if (recent.Count < count) recent.Enqueue(e, key);
                else recent.EnqueueDequeue(e, key);
            });
        }
        var rows = new RunEvent[recent.Count];
        for (int i = 0; i < rows.Length; i++) rows[i] = recent.Dequeue();
        return rows;
    }

    public string? UnfinishedRunId()
    {
        // Replay in commit order. Wall clock corrections must not undo a terminal event.
        var open = new Dictionary<string, long>(StringComparer.Ordinal);
        long order = 0;
        lock (Gate)
        {
            using var file = OpenLog(FileAccess.Read);
            Scan(file, e =>
            {
                switch (e.Code)
                {
                    case "RUN_START":
                        open[e.RunId] = ++order;
                        break;
                    case "RUN_COMPLETE" or "RUN_STOP" or "RUN_FAULT" or "RUN_UNKNOWN":
                        open.Remove(e.RunId);
                        break;
                }
            });
        }
        return open.Count == 0 ? null : open.MaxBy(entry => entry.Value).Key;
    }

    private FileStream OpenLog(FileAccess access, FileMode mode = FileMode.Open)
    {
        RejectLink(_directory);
        RejectLink(_log);
        // A history/export reader runs in the UI process. It must never block the engine writer.
        FileShare share = access == FileAccess.Read ? FileShare.ReadWrite : FileShare.Read;
        return new FileStream(_log, mode, access, share);
    }

    // Only LF commits a record. A crash can leave even a partial UTF-8 character after it.
    // Leave that suffix untouched during reads and preserve its bytes before the next append.
    private long Scan(FileStream file, Action<RunEvent> accept)
    {
        byte[] buffer = new byte[16 * 1024];
        using var line = new MemoryStream();
        long committed = 0, number = 0, remaining = file.Length;
        if (remaining < _verifiedLength)
            throw new InvalidDataException("运行日志已被截短，请保留原件并核对。");
        while (remaining > 0)
        {
            int size = file.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (size == 0) throw new EndOfStreamException("读取期间运行日志已被截短。");
            remaining -= size;
            int start = 0;
            while (start < size)
            {
                int end = Array.IndexOf(buffer, (byte)'\n', start, size - start);
                if (end < 0)
                {
                    line.Write(buffer, start, size - start);
                    break;
                }
                line.Write(buffer, start, end - start);
                number++;
                ReadOnlySpan<byte> bytes = line.GetBuffer().AsSpan(0, (int)line.Length);
                if (number == 1 && bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
                RunEvent record;
                try
                {
                    record = Validate(JsonSerializer.Deserialize<RunEvent>(bytes, Json));
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    throw new InvalidDataException($"运行日志第 {number} 行损坏，请保留原件并核对。", ex);
                }
                accept(record);
                committed += line.Length + 1;
                line.SetLength(0);
                start = end + 1;
            }
        }
        _verifiedLength = committed;
        return committed;
    }

    private static RunEvent Validate(RunEvent? e)
    {
        if (e is null || e.Time == default || string.IsNullOrWhiteSpace(e.RunId)
            || string.IsNullOrWhiteSpace(e.Code) || e.Message is null || e.BlockIndex < -1)
            throw new InvalidDataException("运行事件缺少必填字段或块序号无效。");
        return e;
    }
}
