using System.Text.Json.Serialization;

namespace Hibi.Core;

/// <summary>tasks.json のルート。</summary>
public sealed class TaskData
{
    /// <summary>
    /// 2: TaskItem.Order を追加。
    /// 3: TaskItem.UpdatedAt / OnHold / Due / Priority を追加（どれも省略時は既定値）。
    /// 4: DayRecord.TomorrowChosen を追加。
    /// 5: TomorrowChosen をやめ、DayRecord.TomorrowTaskIds が null なら「選んでいない」にした。
    /// 6: DayRecord.Problem / Try を追加（どちらも省略時は null）。
    /// 7: TaskItem.Activity を追加（省略時は null）。
    /// 8: ArchivedThrough を追加（省略時は null）。
    /// 9: Goals と TaskItem.EstimateMinutes / GoalId / Slot を追加（hibi-desktop 用。省略時は既定値）。
    /// 10: Repeats と TaskItem.RepeatId を追加（hibi-desktop 用。省略時は空・null）。
    /// </summary>
    public const int CurrentSchemaVersion = 10;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<TaskItem> Tasks { get; set; } = [];

    /// <summary>業務日（yyyy-MM-dd）ごとの記録。</summary>
    public Dictionary<string, DayRecord> Days { get; set; } = [];

    /// <summary>
    /// アーカイブに移したタスクを最後に触った業務日のうち、いちばん新しい日（<see cref="TaskArchive"/>）。
    /// これより後の期間の報告ではアーカイブを読まない。null なら何も移していない。
    /// </summary>
    public DateOnly? ArchivedThrough { get; set; }

    /// <summary>まとまり（終わりのある目標）。タスクは <see cref="TaskItem.GoalId"/> で属する。</summary>
    public List<Goal> Goals { get; set; } = [];

    /// <summary>繰り返し（<see cref="Repeat"/>）。タスクは <see cref="TaskItem.RepeatId"/> で属する。</summary>
    public List<Repeat> Repeats { get; set; } = [];
}

/// <summary>まとまり: いくつかの小さなタスクで終わらせる目標（例: 認証まわりの実装）。</summary>
public sealed class Goal
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class TaskItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string? Project { get; set; }

    /// <summary>作業分類（設計・会議など）。名前は全プロジェクトで共通に使う。プロジェクトがなければ必ず null。</summary>
    public string? Activity { get; set; }

    public string? Memo { get; set; }

    /// <summary>一覧での並び順（小さいほど上）。すべてのタスクで通しの番号。</summary>
    public int Order { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>最後に手で変えた日時（編集・保留の切り替え・完了の取り消し）。null なら作ってから変えていない。</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>手で保留にしたか。日数による自動の保留とは別。</summary>
    public bool OnHold { get; set; }

    /// <summary>期限（業務日）。null なら期限なし。</summary>
    public DateOnly? Due { get; set; }

    public TaskPriority Priority { get; set; } = TaskPriority.Normal;

    /// <summary>見積もり（分）。<see cref="Estimate.Max"/> まで。null なら見積もっていない。</summary>
    public int? EstimateMinutes { get; set; }

    /// <summary>属するまとまり（<see cref="Goal"/>）。null ならまとまりなし。</summary>
    public Guid? GoalId { get; set; }

    /// <summary>いつやるか（今日・今週・あとで）。</summary>
    public PlanSlot Slot { get; set; } = PlanSlot.Later;

    /// <summary>
    /// この回を出した繰り返し（<see cref="Repeat"/>）。null なら繰り返しの回ではない。
    /// 繰り返しを止めたあとも、完了した回には残る（その繰り返しはもうない）。
    /// </summary>
    public Guid? RepeatId { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
    public List<WorkLog> WorkLogs { get; set; } = [];

    /// <summary>`プロジェクト/作業分類` の形（作業分類がなければプロジェクトだけ）。プロジェクトがなければ null。</summary>
    [JsonIgnore]
    public string? ProjectLabel => Project is null ? null : Activity is null ? Project : $"{Project}/{Activity}";

    [JsonIgnore]
    public bool IsCompleted => CompletedAt is not null;
    [JsonIgnore]
    public bool IsRunning => WorkLogs.Any(l => l.End is null);

    [JsonIgnore]
    public TaskState State =>
        IsCompleted ? TaskState.Completed
        : IsRunning ? TaskState.Running
        : TaskState.Open;
}

public sealed class WorkLog
{
    public DateTimeOffset Start { get; set; }

    /// <summary>null なら計測中。</summary>
    public DateTimeOffset? End { get; set; }

    public TimeSpan DurationAt(DateTimeOffset now)
    {
        var d = (End ?? now) - Start;
        return d < TimeSpan.Zero ? TimeSpan.Zero : d;
    }
}

public sealed class DayRecord
{
    /// <summary>課題・困ったこと（Problem）。</summary>
    public string? Problem { get; set; }

    /// <summary>学び・改善（Try）。</summary>
    public string? Try { get; set; }

    /// <summary>所感（自由に書く欄）。</summary>
    public string? Note { get; set; }

    /// <summary>
    /// この日に選んだ明日の予定（日報を出力したときに選ぶ）。null なら選んでいない（所感だけ書いた日など）、
    /// 空なら「何も選ばなかった」。
    /// </summary>
    public List<Guid>? TomorrowTaskIds { get; set; }

    /// <summary>schemaVersion 4 の tomorrowChosen。読み込んで移行するためだけに持つ。</summary>
    [JsonInclude, JsonPropertyName("tomorrowChosen"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal bool? LegacyTomorrowChosen { get; set; }
}

/// <summary>業務日ごとに手で書く3つの欄（ふり返り）。空の欄は null。</summary>
public sealed record DayNotes(string? Problem, string? Try, string? Note)
{
    public static readonly DayNotes Empty = new(null, null, null);
}

/// <summary>優先度。JSON には小文字の名前で書く。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TaskPriority>))]
public enum TaskPriority
{
    [JsonStringEnumMemberName("high")] High,
    [JsonStringEnumMemberName("normal")] Normal,
    [JsonStringEnumMemberName("low")] Low,
}

/// <summary>いつやるか。JSON には小文字の名前で書く。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PlanSlot>))]
public enum PlanSlot
{
    [JsonStringEnumMemberName("today")] Today,
    [JsonStringEnumMemberName("week")] Week,
    [JsonStringEnumMemberName("later")] Later,
}

public enum TaskState
{
    /// <summary>未完了（タイマー停止中）。作業記録の有無は問わない。</summary>
    Open,
    Running,
    Completed,
}
