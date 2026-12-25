using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Router.Core;

public sealed partial class RunJournal
{
    public void SavePlan(string runId, RunPlan plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentNullException.ThrowIfNull(plan);
        if (runId.Length > 200 || runId[0] == '.' || runId[^1] == '.' || runId.Contains("..")
            || runId.Any(c => !char.IsLetterOrDigit(c) && c is not ('-' or '_' or '.'))
            || IsDeviceName(runId))
            throw new ArgumentException("运行编号不能作为本地计划文件名。", nameof(runId));

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(plan, Json);
        string plans = Path.Combine(_directory, "plans");
        string path = Path.Combine(plans, runId + ".json");
        lock (Gate)
        {
            RejectLink(_directory);
            Directory.CreateDirectory(plans);
            RejectLink(plans);
            RejectLink(path);
            if (File.Exists(path))
            {
                if (bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path))) return;
                throw new InvalidDataException($"运行 {runId} 已有不同的计划，禁止覆盖。");
            }
            WriteAtomic(path, file => file.Write(bytes), overwrite: false);
        }
    }

    public void ExportCsv(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string target = Path.GetFullPath(path);
        string name = Path.GetFileName(target);
        if (!Path.GetExtension(name).Equals(".csv", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))
            || target.AsSpan(Path.GetPathRoot(target)!.Length).Contains(':')
            || path.Split('/', '\\').Contains("..") || IsDeviceName(name))
            throw new ArgumentException("请选择有效的本地 CSV 文件名。", nameof(path));

        string folder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);
        RejectLink(folder);
        RejectLink(target);
        var rows = ReadRecent(int.MaxValue);
        WriteAtomic(target, file =>
        {
            using var writer = new StreamWriter(file, new UTF8Encoding(true), leaveOpen: true);
            writer.NewLine = "\r\n";
            writer.WriteLine("Time,RunId,Code,Message,BlockIndex");
            foreach (var e in rows)
            {
                writer.Write(e.Time.ToString("O", CultureInfo.InvariantCulture));
                writer.Write(',');
                writer.Write(CsvText(e.RunId));
                writer.Write(',');
                writer.Write(CsvText(e.Code));
                writer.Write(',');
                writer.Write(CsvText(e.Message));
                writer.Write(',');
                writer.WriteLine(e.BlockIndex.ToString(CultureInfo.InvariantCulture));
            }
        }, overwrite: true);
    }

    private static string CsvText(string value)
    {
        // Quoting alone does not prevent a spreadsheet from evaluating a formula.
        int i = 0;
        while (i < value.Length && (char.IsWhiteSpace(value[i]) || char.IsControl(value[i])
               || char.GetUnicodeCategory(value[i]) == UnicodeCategory.Format)) i++;
        bool guard = (value.Length > 0 && value[0] is '\t' or '\r' or '\n')
            || (i < value.Length && value[i] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠');
        return (guard ? "\"'" : "\"") + value.Replace("\"", "\"\"") + "\"";
    }

    private static bool IsDeviceName(string name)
    {
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(stem[3]));
    }

    private static void RejectLink(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"拒绝通过链接写入运行记录或导出文件。路径为 {path}");
        }
        catch (FileNotFoundException) { } // New output file.
    }

    private static void WriteAtomic(string path, Action<FileStream> write, bool overwrite)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                write(file);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
