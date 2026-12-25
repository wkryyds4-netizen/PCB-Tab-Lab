using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Router.Core;

if (args is ["--reader", var source])
{
    // Separate UI process. The writer holds its journal handle throughout this read.
    var view = new RunJournal(source);
    Check(view.ReadRecent(10).Length == 1);
    view.ExportCsv(Path.Combine(source, "concurrent.csv"));
    return 0;
}

var cases = new (string Name, Action<string> Run)[]
{
    ("Empty journal", Empty),
    ("Time order, offsets, ties, multi-buffer UTF-8", Ordering),
    ("Terminal codes, interruption and restart", Recovery),
    ("Multiple runs, stale messages and wall clock rollback", RunIsolation),
    ("Torn UTF-8 and uncommitted terminal record", TornTail),
    ("Corrupt committed records block writes and export", Corruption),
    ("Write error propagation and truncation", WriteErrors),
    ("Immutable plan archive", PlanArchive),
    ("Path and device name checks", UnsafePaths),
    ("CSV quoting, Unicode and formula protection", Csv),
    ("Concurrent appenders in one process", ConcurrentWriters),
    ("Cross-process readers during append", ConcurrentReader)
};

int failed = 0;
var root = Directory.CreateTempSubdirectory("Journal.Tests-");
try
{
    for (int i = 0; i < cases.Length; i++)
    {
        var test = cases[i];
        try
        {
            test.Run(Path.Combine(root.FullName, i.ToString()));
            Console.WriteLine($"PASS  {test.Name}");
        }
        catch (Exception ex)
        {
            failed++;
            Console.Error.WriteLine($"FAIL  {test.Name}\n{ex}");
        }
    }
}
finally
{
    root.Delete(recursive: true);
}
Console.WriteLine($"{cases.Length - failed}/{cases.Length} passed");
return failed == 0 ? 0 : 1;

static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression("condition")] string? expr = null)
{
    if (!condition) throw new Exception(expr);
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static string LogPath(string dir) => Path.Combine(dir, "events.jsonl");
static RunEvent Event(string code, string run = "R1", int seconds = 0) =>
    new(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.FromHours(8)).AddSeconds(seconds),
        run, code, "模拟记录");

static void Empty(string dir)
{
    var journal = new RunJournal(dir);
    Check(journal.UnfinishedRunId() is null && journal.ReadRecent(1).Length == 0);
    string csv = Path.Combine(dir, "empty.csv");
    journal.ExportCsv(csv);
    Check(File.ReadAllLines(csv).SequenceEqual(["Time,RunId,Code,Message,BlockIndex"]));
    Throws<InvalidDataException>(() => journal.Append(Event("RUN_START", "")));
    Throws<InvalidDataException>(() => journal.Append(Event(" ")));
    Check(new FileInfo(LogPath(dir)).Length == 0);
}

static void Ordering(string dir)
{
    var journal = new RunJournal(dir);
    var first = Event("RUN_START");
    var second = Event("BLOCK_INTENT", seconds: 1) with { Message = new string('轨', 19000) + "\n🚧", BlockIndex = 0 };
    var third = Event("BLOCK_DONE", seconds: 1) with { Time = second.Time.ToUniversalTime(), BlockIndex = 0 };
    var last = Event("RUN_COMPLETE", seconds: 2);
    foreach (var e in new[] { first, last, second, third }) journal.Append(e);
    var view = new RunJournal(dir);
    Check(view.ReadRecent(0).Length == 0 && view.ReadRecent(-3).Length == 0);
    Check(view.ReadRecent(2).SequenceEqual([third, last]));
    Check(view.ReadRecent(100).SequenceEqual([first, second, third, last]));
    Check(view.ReadRecent(4)[1].Time.Offset == TimeSpan.FromHours(8));
    Check(File.ReadAllLines(LogPath(dir)).Length == 4);
}

static void Recovery(string dir)
{
    foreach (string code in new[] { "RUN_COMPLETE", "RUN_STOP", "RUN_FAULT", "RUN_UNKNOWN" })
    {
        var log = new RunJournal(dir);
        log.Append(Event("RUN_START", code));
        log.Append(Event("BLOCK_INTENT", code) with { BlockIndex = 0 });
        log.Append(Event("BLOCK_DONE", code) with { BlockIndex = 0 });
        log.Append(Event("M401", code) with { Message = "RUN_COMPLETE" });
        var restart = new RunJournal(dir);
        Check(restart.UnfinishedRunId() == code);
        restart.Append(Event(code, code));
        restart.Append(Event("RESET", code));
        Check(new RunJournal(dir).UnfinishedRunId() is null);
    }
    Check(new RunJournal(dir).ReadRecent(100).Length == 24);
}

static void RunIsolation(string dir)
{
    var log = new RunJournal(dir);
    log.Append(Event("RUN_START", "A"));
    log.Append(Event("RUN_START", "B"));
    log.Append(Event("RUN_COMPLETE", "b"));
    Check(log.UnfinishedRunId() == "B");
    log.Append(Event("RUN_FAULT", "B", -20));
    log.Append(Event("BLOCK_DONE", "B"));
    Check(log.UnfinishedRunId() == "A");
    log.Append(Event("RUN_UNKNOWN", "A"));
    Check(new RunJournal(dir).UnfinishedRunId() is null);
}

static void TornTail(string dir)
{
    byte[][] fragments =
    [
        [.. "{\"Time\":\""u8, 0xE8, 0xBD],
        JsonSerializer.SerializeToUtf8Bytes(Event("RUN_COMPLETE"))
    ];
    foreach (byte[] fragment in fragments)
    {
        string sub = Path.Combine(dir, fragment.Length.ToString());
        var log = new RunJournal(sub);
        log.Append(Event("RUN_START"));
        using (var f = File.Open(LogPath(sub), FileMode.Append)) f.Write(fragment);
        var restart = new RunJournal(sub);
        Check(restart.UnfinishedRunId() == "R1");
        Check(restart.ReadRecent(10).Length == 1);
        Check(File.ReadAllBytes(LogPath(sub)).AsSpan().EndsWith(fragment));
        restart.Append(Event("RUN_UNKNOWN"));
        Check(new RunJournal(sub).UnfinishedRunId() is null);
        Check(File.ReadAllLines(LogPath(sub)).Length == 2);
        Check(File.ReadAllBytes(Directory.GetFiles(sub, "uncommitted-*.bin").Single()).SequenceEqual(fragment));
    }
}

static void Corruption(string dir)
{
    var log = new RunJournal(dir);
    log.Append(Event("RUN_START"));
    string csv = Path.Combine(dir, "history.csv");
    File.WriteAllText(csv, "preserve");
    foreach (string bad in new[] { "{bad json}", "{}", "null", """{"RunId":"R1","Code":"RUN_COMPLETE"}""" })
    {
        string text = JsonSerializer.Serialize(Event("RUN_START")) + "\n" + bad + "\n";
        File.WriteAllText(LogPath(dir), text);
        var restart = new RunJournal(dir);
        Throws<InvalidDataException>(() => restart.UnfinishedRunId());
        Throws<InvalidDataException>(() => restart.Append(Event("RUN_UNKNOWN")));
        Throws<InvalidDataException>(() => restart.ExportCsv(csv));
        Check(File.ReadAllText(LogPath(dir)) == text && File.ReadAllText(csv) == "preserve");
    }
}

static void WriteErrors(string dir)
{
    var log = new RunJournal(dir);
    log.Append(Event("RUN_START"));
    using (File.Open(LogPath(dir), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        Throws<IOException>(() => log.Append(Event("BLOCK_INTENT")));
    Check(log.ReadRecent(2).Single().Code == "RUN_START");
    File.WriteAllText(LogPath(dir), "");
    Throws<InvalidDataException>(() => log.UnfinishedRunId());
    Throws<InvalidDataException>(() => log.Append(Event("RUN_COMPLETE")));
    File.Delete(LogPath(dir));
    Throws<FileNotFoundException>(() => log.Append(Event("RUN_START")));
}

static RunPlan SamplePlan()
{
    XY[] board = [new(10, 5), new(20, 5)];
    XY[] axis = [new(50, 25), new(60, 25)];
    var recipe = new Recipe("拼板", 1, 200, 120, [new(10, 10), new(190, 10), new(18, 110)],
        [new Feature("T01", board[0], board[1])], 1.6, 30, -1.8, 8, []);
    return new RunPlan(recipe, new Alignment(0, new XY(40, 20), 0, [new(50, 30), new(230, 30), new(58, 130)]),
        [new CutBlock("T01", board, axis, 10)], "trace-hash");
}

static void PlanArchive(string dir)
{
    var log = new RunJournal(dir);
    var plan = SamplePlan();
    const string id = "20261218-120000.001_A";
    log.SavePlan(id, plan);
    new RunJournal(dir).SavePlan(id, plan);
    string path = Path.Combine(dir, "plans", id + ".json");
    string original = File.ReadAllText(path);
    Check(JsonSerializer.Serialize(JsonSerializer.Deserialize<RunPlan>(original)) == JsonSerializer.Serialize(plan));
    plan.Blocks[0].AxisPath[0] = new XY(12, 34);
    Throws<InvalidDataException>(() => log.SavePlan(id, plan));
    Check(File.ReadAllText(path) == original);
    Check(Directory.GetFiles(Path.GetDirectoryName(path)!).Length == 1);
}

static void UnsafePaths(string dir)
{
    var log = new RunJournal(dir);
    foreach (var id in new[] { "", ".", "..", "../escape", @"a\b", "C:a", "x:stream", "a.", "aux", "con.1", "Lpt9", "COM¹" })
        Throws<ArgumentException>(() => log.SavePlan(id, SamplePlan()));
    foreach (var path in new[] { "events.jsonl", "file.json", "NUL.csv", "a/../out.csv", "run:other.csv" })
        Throws<ArgumentException>(() => log.ExportCsv(Path.Combine(dir, path)));
    Check(Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length == 1);
}

static void Csv(string dir)
{
    var log = new RunJournal(dir);
    var sample = Event("@CODE", "=4+2") with { Message = "   +危险,\"引号\"\r\n下一行", BlockIndex = 7 };
    log.Append(Event("NOTE", seconds: 2) with { Message = "\t@formula" });
    log.Append(sample);
    string csv = Path.Combine(dir, "导出", "history.CSV");
    log.ExportCsv(csv);
    Check(File.ReadAllBytes(csv).AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
    Check(File.ReadAllText(csv) == "Time,RunId,Code,Message,BlockIndex\r\n"
        + "2026-12-18T12:00:00.0000000+08:00,\"'=4+2\",\"'@CODE\",\"'   +危险,\"\"引号\"\"\r\n下一行\",7\r\n"
        + "2026-12-18T12:00:02.0000000+08:00,\"R1\",\"NOTE\",\"'\t@formula\",-1\r\n");
    Check(log.ReadRecent(2)[0] == sample);
}

static void ConcurrentWriters(string dir)
{
    var journals = new[] { new RunJournal(dir), new RunJournal(dir) };
    Parallel.For(0, 40, i => journals[i % 2].Append(Event("NOTE", $"R{i}", i)));
    Check(journals[0].ReadRecent(100).SequenceEqual(Enumerable.Range(0, 40).Select(i => Event("NOTE", $"R{i}", i))));
}

static void ConcurrentReader(string dir)
{
    var log = new RunJournal(dir);
    log.Append(Event("RUN_START"));
    using (var writer = File.Open(LogPath(dir), FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
    {
        writer.Position = writer.Length;
        writer.Write("{\"Time\""u8);
        writer.Flush(true);
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--reader");
        info.ArgumentList.Add(dir);
        using var process = Process.Start(info)!;
        Check(process.WaitForExit(15000) && process.ExitCode == 0);
        Check(File.ReadAllLines(Path.Combine(dir, "concurrent.csv")).Length == 2);
    }
    log.Append(Event("RUN_UNKNOWN"));
    Check(log.UnfinishedRunId() is null);
}
