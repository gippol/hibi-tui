using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>
/// メモのリンク（<see cref="MemoLinks"/>）を開く。開く前に必ず行き先を見せて確認する（TUI 版の LinkOpener と同じ決まり）。
/// <list type="bullet">
/// <item>URL は http / https だけ。ブラウザで開く</item>
/// <item>フォルダはエクスプローラーで開く</item>
/// <item>ファイルは、許可した拡張子（文書・画像など）だけ既定のアプリで開く。
/// 実行ファイル・スクリプト・ショートカットなどは開かず、エクスプローラーで場所を見せるだけにする</item>
/// <item>ネットワーク上の場所（\\サーバー\...）は、つなぎに行く前に確認する
/// （有るか無いかを調べるだけでもサーバーにつなぐため）</item>
/// </list>
/// </summary>
internal static class LinkOpener
{
    private const string Caption = "リンクを開く";

    public static void Open(Window owner, MemoLinks.Link link)
    {
        if (link.Kind == MemoLinks.Kind.Url) OpenUrl(owner, link.Target);
        else OpenPath(owner, link.Target);
    }

    private static void OpenUrl(Window owner, string url)
    {
        var insecure = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? "\n※ 暗号化されていない接続（http）です。\n"
            : "";
        var message =
            "ブラウザで次の URL を開きますか？\n\n" +
            $"行き先: {MemoLinks.HostOf(url)}\n" +
            $"{url}\n{insecure}\n" +
            "行き先に心当たりがなければ開かないでください。";
        if (!Confirm(owner, message)) return;
        Start(owner, new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private static void OpenPath(Window owner, string path)
    {
        if (MemoLinks.IsNetworkPath(path))
        {
            var server = path.TrimStart('\\').Split('\\')[0];
            var message =
                "ネットワーク上の場所にアクセスしますか？\n\n" +
                $"サーバー: {server}\n{path}\n\n" +
                "知らないサーバーには、つなぐだけで Windows のサインイン情報が送られることがあります。\n" +
                "心当たりがなければ続けないでください。";
            if (!Confirm(owner, message)) return;
        }

        if (Directory.Exists(path))
        {
            if (!Confirm(owner, $"エクスプローラーで次のフォルダを開きますか？\n\n{path}")) return;
            Start(owner, Explorer($"\"{path}\""));
        }
        else if (File.Exists(path))
        {
            var name = Path.GetFileName(path);
            if (MemoLinks.CanOpenFileDirectly(path))
            {
                var answer = MessageBox.Show(owner,
                    $"次のファイルを既定のアプリで開きますか？\n\n{name}\n{path}\n\n" +
                    "はい: 開く　いいえ: フォルダで表示　キャンセル: やめる",
                    Caption, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                if (answer == MessageBoxResult.Yes) Start(owner, new ProcessStartInfo(path) { UseShellExecute = true });
                else if (answer == MessageBoxResult.No) Start(owner, ShowInFolder(path));
            }
            else
            {
                var ext = Path.GetExtension(path);
                var kind = ext.Length > 0 ? $"この種類のファイル（{ext}）" : "拡張子のないファイル";
                var message =
                    $"{kind}は、プログラムとして動くことがあるため、hibi からは直接開きません。\n" +
                    "エクスプローラーで場所を見せるので、中身を確かめてから開いてください。\n\n" +
                    $"{name}\n{path}\n\nフォルダで表示しますか？";
                if (!Confirm(owner, message)) return;
                Start(owner, ShowInFolder(path));
            }
        }
        else
        {
            MessageBox.Show(owner, $"見つかりません（消えたか、名前が変わったか、つながっていません）。\n\n{path}", Caption,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static bool Confirm(Window owner, string message) =>
        MessageBox.Show(owner, message, Caption, MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel)
            == MessageBoxResult.OK;

    /// <summary>
    /// エクスプローラーは Windows のフォルダのものを使う（PATH やカレントフォルダに置かれた同じ名前のものを拾わないように）。
    /// パスには " を含めない（<see cref="MemoLinks"/> で弾いている）ので、引数は " で囲むだけでいい。
    /// </summary>
    private static ProcessStartInfo Explorer(string arguments) =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), arguments)
        {
            UseShellExecute = false,
        };

    /// <summary>ファイルを開かず、それを選んだ状態でフォルダを開く。</summary>
    private static ProcessStartInfo ShowInFolder(string path) => Explorer($"/select,\"{path}\"");

    private static void Start(Window owner, ProcessStartInfo info)
    {
        try
        {
            using var _ = Process.Start(info);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            MessageBox.Show(owner, $"開けませんでした: {ex.Message}", Caption, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
