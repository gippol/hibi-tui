namespace Hibi.Core;

/// <summary>
/// タスク一覧の絞り込み。スペースで区切った語をすべて含むものに当たる（大文字小文字は区別しない）。
/// 語はタイトル・プロジェクト・作業分類・まとまりの名前に当たる（メモの中身は探さない）。
/// <c>#</c> で始まる語は `プロジェクト/作業分類` だけに当たる（<c>#開発/設計</c> のようにまとめても探せる）。
/// <c>&gt;</c> で始まる語はまとまりの名前だけに当たる。<c>＃</c> <c>＞</c> も同じ。
/// </summary>
public static class TaskFilter
{
    /// <param name="goalName">タスクが入っているまとまりの名前（hibi-desktop）。なければ null。</param>
    public static bool Matches(TaskItem task, string? query, string? goalName = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        foreach (var term in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var ok = term[0] switch
            {
                '#' or '＃' => term.Length == 1 || Contains(task.ProjectLabel, term[1..]),
                '>' or '＞' => term.Length == 1 || Contains(goalName, term[1..]),
                _ => Contains(task.Title, term) || Contains(task.Project, term) || Contains(task.Activity, term)
                    || Contains(goalName, term),
            };
            if (!ok) return false;
        }
        return true;
    }

    private static bool Contains(string? s, string term) =>
        s is not null && s.Contains(term, StringComparison.OrdinalIgnoreCase);
}
