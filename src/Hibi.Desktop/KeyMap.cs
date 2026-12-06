using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>画面に出すキーの説明（下の早見表と ? の一覧）。</summary>
internal static class KeyMap
{
    public static IReadOnlyList<KeyHint> Footer { get; } =
    [
        new(["A"], "追加"),
        new(["↑↓←→"], "選ぶ"),
        new(["Shift+↑↓"], "並べ替え"),
        new(["Space"], "開始/停止"),
        new(["D"], "完了"),
        new(["S"], "分ける"),
        new(["E"], "書き直す"),
        new(["T"], "作業記録"),
        new(["M"], "まとまり"),
        new(["P"], "プロジェクト"),
        new(["+", "−"], "見積もり"),
        new(SlotDigits, string.Join("/", PlanSlots.All.Select(s => s.Label)) + "へ"),
        new(["/"], "絞り込み"),
        new(["F"], "フォーカス"),
        new(["?"], "一覧"),
    ];

    public static IReadOnlyList<KeyGroup> Groups { get; } =
    [
        new("全体",
        [
            new(["A"], "さっと追加"),
            new(["Ctrl+Alt+Space"], "どこからでもさっと追加"),
            new(["F"], "見渡す ⇄ フォーカス"),
            new(["/"], "文字で絞り込み（タイトル・プロジェクト・まとまり）"),
            new(["G"], "まとまりで絞り込み（順に切り替え）"),
            new(["Shift+G"], "まとまりの整理（名前変更・統合・削除）"),
            new(["Esc"], "絞り込みの解除・閉じる"),
            new(["R"], "ふり返りを書いて、今日の日報を書き出してコピー"),
            new(["N"], "今日のふり返り（課題・学び・所感）を書く"),
            new(["Shift+R"], "過去の日を選んで、ふり返りを書き直して日報を書き出す"),
            new(["Shift+N"], "過去の日を選んで、ふり返りを書き直す"),
            new(["W"], "週報・月報を書き出してコピー（←→ で期間、W / M で切り替え）"),
            new(["I"], "カレンダー（.ics / .zip）から予定を取り込む（ドロップでも）"),
            new(["Shift+I"], "JSON（LLM に作ってもらったタスクなど）から取り込む（.json のドロップでも）"),
            new(["Shift+X"], "古い完了タスクをアーカイブに移す（確認あり）"),
            new(["C"], "設定"),
            new(["0"], "タイマーを止める"),
            new(["?"], "この一覧"),
        ]),
        new("選ぶ（見渡す）",
        [
            new(["↑", "↓"], "上下のタスク（J / K も可）"),
            new(["←", "→"], "隣の列（H / L も可）"),
            new(["Shift+↑", "Shift+↓"], "列の中で並べ替える"),
        ]),
        new("選んだタスク（フォーカスでは今のタスク）",
        [
            new(["Space"], "タイマーを開始 / 停止"),
            new(["Shift+Space"], "時刻を指定して開始 / 止める（さかのぼって）"),
            new(["T"], "作業記録を直す（完了したタスクはダブルクリック）"),
            new(["D"], "完了（フォーカスでは完了して次へ）"),
            new(["S"], "小さく分ける"),
            new(["E", "Enter"], "書き直す（一行記法・期限・優先度・メモ）"),
            new(["O"], "メモのリンクを開く（クリックでも）"),
            new(["M"], "まとまりを付け替える（ラベルのクリックでも）"),
            new(["P"], "プロジェクトを付け替える"),
            new(["+", "−"], "見積もりを1段上げる / 下げる"),
            new(["Del", "X"], "削除（確認あり）"),
        ]),
        new("予定を決める（見渡す）",
            PlanSlots.All.Select((s, i) => new KeyHint([(i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)], s.Label + "へ移す")).ToList()),
    ];

    private static List<string> SlotDigits =>
        PlanSlots.All.Select((_, i) => (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
}
