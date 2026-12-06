using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hibi.Core;

public sealed class AppConfig
{
    public string DataDirectory { get; set; } = @"%APPDATA%\hibi";
    public string ReportDirectory { get; set; } = @"%USERPROFILE%\Documents\hibi\reports";
    public string DayBoundary { get; set; } = "04:00";
    public double ForgottenTimerWarningHours { get; set; } = 8;

    /// <summary>この業務日数のあいだ触っていない未完了タスクを [保留] にまとめる。0 なら使わない。</summary>
    public int StaleTaskDays { get; set; } = 14;

    /// <summary>完了して最後に触ってからこの日数以上たったタスクを、Shift+X でアーカイブに移す（<see cref="TaskArchive"/>）。</summary>
    public int ArchiveAfterDays { get; set; } = 90;

    /// <summary>1日に使える作業時間（hibi-desktop の「今日」の目安）。</summary>
    public double DailyCapacityHours { get; set; } = 6;

    /// <summary>PC のロック・スリープから戻ったとき、この分数以上離れていてタイマーが動いていたら確認する（hibi-desktop）。0 なら確認しない。</summary>
    public int AwayWarningMinutes { get; set; } = 15;

    [JsonIgnore] public string DataDirectoryPath => Expand(DataDirectory);
    [JsonIgnore] public string ReportDirectoryPath => Expand(ReportDirectory);

    [JsonIgnore]
    public TimeSpan DayBoundaryTime =>
        TimeSpan.TryParseExact(DayBoundary, @"hh\:mm", CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1)
            ? t
            : throw new ConfigException($"dayBoundary は HH:mm 形式で指定してください: \"{DayBoundary}\"");

    [JsonIgnore]
    public TimeSpan ForgottenTimerWarning =>
        IsValidWarningHours(ForgottenTimerWarningHours)
            ? TimeSpan.FromHours(ForgottenTimerWarningHours)
            : throw new ConfigException("forgottenTimerWarningHours は 0 より大きい値にしてください。");

    [JsonIgnore]
    public TimeSpan AwayWarning =>
        AwayWarningMinutes >= 0
            ? TimeSpan.FromMinutes(AwayWarningMinutes)
            : throw new ConfigException("awayWarningMinutes は 0 以上にしてください（0 なら使わない）。");

    /// <summary>止め忘れの警告に使える時間か。0 より大きく、NaN・無限大・TimeSpan に入らない大きさでない。</summary>
    public static bool IsValidWarningHours(double hours) => hours > 0 && hours < TimeSpan.MaxValue.TotalHours;

    private static string Expand(string path) => Path.GetFullPath(Environment.ExpandEnvironmentVariables(path));

    /// <summary>設定ファイルの場所は固定（%APPDATA%\hibi\config.json）。</summary>
    public static string DefaultConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "hibi", "config.json");

    /// <summary>読み込む。なければ既定値で作る（6.3）。</summary>
    public static AppConfig LoadOrCreate(string path) => LoadOrCreate(path, () => new AppConfig());

    /// <summary>読み込む。なければ <paramref name="defaults"/> で作る（アプリごとに既定の場所を変えるとき）。</summary>
    public static AppConfig LoadOrCreate(string path, Func<AppConfig> defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        if (!File.Exists(path))
        {
            var config = defaults();
            AtomicFile.WriteAllText(path, Json.Serialize(config, Json.Context.AppConfig));
            return config;
        }
        try
        {
            var loaded = JsonSerializer.Deserialize(File.ReadAllText(path), Json.Context.AppConfig)
                ?? throw new ConfigException("config.json が空です。");
            loaded.Validate();
            return loaded;
        }
        catch (JsonException ex)
        {
            throw new ConfigException($"config.json を読めません: {ex.Message}", ex);
        }
    }

    /// <summary>値を確かめる。おかしければ <see cref="ConfigException"/>。</summary>
    public void Validate()
    {
        CheckDirectory(DataDirectory, "dataDirectory");
        CheckDirectory(ReportDirectory, "reportDirectory");
        _ = DayBoundaryTime;
        _ = ForgottenTimerWarning;
        if (StaleTaskDays < 0)
            throw new ConfigException("staleTaskDays は 0 以上にしてください（0 なら保留を使わない）。");
        if (ArchiveAfterDays < 1)
            throw new ConfigException("archiveAfterDays は 1 以上にしてください。");
        // NaN は比べるとどれも false になるので、入るほうで確かめる
        if (DailyCapacityHours is not (> 0 and <= 24))
            throw new ConfigException("dailyCapacityHours は 0 より大きく 24 以下にしてください。");
        _ = AwayWarning;
    }

    private static void CheckDirectory(string path, string name)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ConfigException($"{name} を入力してください。");
        try
        {
            _ = Expand(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ConfigException($"{name} はフォルダのパスとして使えません: \"{path}\"", ex);
        }
    }

    /// <summary>確かめてから書く（画面から変えたとき）。</summary>
    public void Save(string path)
    {
        Validate();
        AtomicFile.WriteAllText(path, Json.Serialize(this, Json.Context.AppConfig));
    }

    public AppConfig Clone() => (AppConfig)MemberwiseClone();
}

public sealed class ConfigException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class DataLoadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>tasks.json の読み書きとバックアップ（N-R-01〜04）。</summary>
public sealed class TaskStore(string dataDirectory)
{
    public const int BackupGenerations = 7;

    public string DataPath => Path.Combine(dataDirectory, "tasks.json");
    public string BackupDirectory => Path.Combine(dataDirectory, "backup");

    /// <summary>古い完了タスクを移しておくフォルダ（<see cref="TaskArchive"/>）。</summary>
    public string ArchiveDirectory => Path.Combine(dataDirectory, "archive");

    public TaskData Load() => LoadFile(DataPath);

    /// <summary>tasks.json と同じ形のファイルを読む。なければ空のデータ。</summary>
    private static TaskData LoadFile(string path)
    {
        var name = Path.GetFileName(path);
        if (!File.Exists(path)) return new TaskData();
        try
        {
            var data = JsonSerializer.Deserialize(File.ReadAllText(path), Json.Context.TaskData)
                ?? throw new DataLoadException($"{name} が空です。");
            if (data.SchemaVersion > TaskData.CurrentSchemaVersion)
                throw new DataLoadException($"{name} のバージョン({data.SchemaVersion})にこのアプリは対応していません。");
            Migrate(data);
            return data;
        }
        catch (JsonException ex)
        {
            throw new DataLoadException($"{name} を読めません: {ex.Message}", ex);
        }
    }

    // ---------- アーカイブ（archive\tasks-YYYY.json。tasks.json と同じ形で、days は空） ----------

    public string ArchivePath(int year) =>
        Path.Combine(ArchiveDirectory, $"tasks-{year.ToString("0000", CultureInfo.InvariantCulture)}.json");

    /// <summary>アーカイブのある年（古い順）。</summary>
    public IReadOnlyList<int> ArchiveYears()
    {
        if (!Directory.Exists(ArchiveDirectory)) return [];
        return Directory.GetFiles(ArchiveDirectory, "tasks-*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f)["tasks-".Length..])
            .Select(y => int.TryParse(y, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && y.Length == 4 ? n : (int?)null)
            .OfType<int>()
            .Order()
            .ToList();
    }

    /// <summary>その年のアーカイブを読む。なければ空。</summary>
    public TaskData LoadArchive(int year) => LoadFile(ArchivePath(year));

    public void SaveArchive(int year, TaskData data) =>
        AtomicFile.WriteAllText(ArchivePath(year), Json.Serialize(data, Json.Context.TaskData));

    /// <summary>古い形のデータを今の形に直す。ファイルには次に保存したときに書かれる。</summary>
    private static void Migrate(TaskData data)
    {
        if (data.SchemaVersion < 2)
        {
            // 1 → 2: 並び順を作成順で振る
            var i = 0;
            foreach (var t in data.Tasks.OrderBy(t => t.CreatedAt)) t.Order = i++;
        }
        if (data.SchemaVersion < 5)
        {
            // 〜4 → 5: 選んでいない日は予定を null にする。選んだと見なすのは
            // - v4 で選んだ印がある日
            // - 予定が空でない日
            // - 所感もない日（記録ができるのは所感を書いたときか日報を出力したときだけなので、日報を出力した日）
            // 所感があって予定が空の日だけは区別できないので、選んでいない扱い。
            foreach (var day in data.Days.Values)
            {
                var chosen = day.LegacyTomorrowChosen == true || day.TomorrowTaskIds is { Count: > 0 } || day.Note is null;
                day.TomorrowTaskIds = chosen ? day.TomorrowTaskIds ?? [] : null;
                day.LegacyTomorrowChosen = null;
            }
        }
        // 5 → 6: problem / try は省略時 null で読めるので直すものはない
        data.SchemaVersion = TaskData.CurrentSchemaVersion;
    }

    public void Save(TaskData data) =>
        AtomicFile.WriteAllText(DataPath, Json.Serialize(data, Json.Context.TaskData));

    /// <summary>tasks.json をバックアップし、古いものは <see cref="BackupGenerations"/> 世代を残して消す。</summary>
    public void Backup(DateTimeOffset now)
    {
        if (!File.Exists(DataPath)) return;
        Directory.CreateDirectory(BackupDirectory);
        var name = $"tasks.{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.json";
        File.Copy(DataPath, Path.Combine(BackupDirectory, name), overwrite: true);

        var old = Directory.GetFiles(BackupDirectory, "tasks.*.json")
            .Order(StringComparer.Ordinal)
            .SkipLast(BackupGenerations);
        foreach (var f in old) File.Delete(f);
    }
}

public static class ReportWriter
{
    /// <summary>日報: &lt;日報フォルダ&gt;\YYYY-MM-DD.md</summary>
    public static string Write(string reportDirectory, DateOnly day, string markdown) =>
        WriteFile(reportDirectory, BusinessDayCalendar.Key(day), markdown);

    /// <summary>その日の日報のファイルの場所（<see cref="Write"/> が書くところ。あるとは限らない）。</summary>
    public static string DailyPath(string reportDirectory, DateOnly day) => PathOf(reportDirectory, BusinessDayCalendar.Key(day));

    /// <summary>月報: &lt;日報フォルダ&gt;\YYYY-MM.md</summary>
    public static string WriteMonthly(string reportDirectory, DateOnly month, string markdown) =>
        WriteFile(reportDirectory, ReportPeriod.MonthOf(month).Name, markdown);

    /// <summary>週報: &lt;日報フォルダ&gt;\YYYY-Www.md（ISO 週番号）</summary>
    public static string WriteWeekly(string reportDirectory, ReportPeriod week, string markdown) =>
        WriteFile(reportDirectory, week.Name, markdown);

    private static string PathOf(string reportDirectory, string name) => Path.Combine(reportDirectory, $"{name}.md");

    private static string WriteFile(string reportDirectory, string name, string markdown)
    {
        var path = PathOf(reportDirectory, name);
        AtomicFile.WriteAllText(path, markdown);
        return path;
    }
}

public static class AtomicFile
{
    /// <summary>一時ファイルに書いてから置き換える。途中で落ちても元のファイルは壊れない。</summary>
    public static void WriteAllText(string path, string content)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
        {
            w.Write(content);
            w.Flush();
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}

internal static class Json
{
    public static readonly AppJsonContext Context = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // 日本語をエスケープせずに書く（人が読めるように）
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static string Serialize<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        JsonSerializer.Serialize(value, info) + "\n";
}

[JsonSerializable(typeof(TaskData))]
[JsonSerializable(typeof(AppConfig))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
