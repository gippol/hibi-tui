using Hibi.Core;
using System.Collections.ObjectModel;
using System.Globalization;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

// TextView は v2.5 で非推奨（別パッケージの EditorView が後継）だが、読むだけの欄には標準の TextView で足りる
#pragma warning disable CS0618

namespace Hibi;

/// <summary>メイン画面（要件 5.1）。</summary>
internal sealed class MainWindow : Window
{
    private const string AppTitle = "hibi";

    /// <summary>今日の作業がこれを超えたら、タイトル行にこっそり「おつかれさま」と出す（隠し機能。ヘルプには書かない）。</summary>
    private static readonly TimeSpan WellDoneAfter = TimeSpan.FromHours(8);

    /// <summary>詳細欄の、メモより上の行数（タイトル〜累計の7行・空行・「メモ」の見出し）。</summary>
    private const int DetailHeaderLines = 9;

    /// <summary>詳細欄を出しているときの、一覧の幅（%）。</summary>
    private const int ListWidthPercent = 55;

    private const string FooterText = "?:ヘルプ  a:追加  Enter/1〜9:開始/停止  0:停止  d:完了  /:絞込  r:日報  ^O:日報を見る  q:終了";

    private readonly IApplication _app;
    private readonly TaskService _service;
    private readonly TaskStore _store;
    private readonly AppConfig _config;
    private readonly string _configPath;

    /// <summary>
    /// config.json に書いてあるデータのフォルダ。画面で変えても今のデータの置き場（<see cref="_store"/>）は
    /// 次の起動まで変えないので、<see cref="_config"/> とは別に持つ。
    /// </summary>
    private string _savedDataDirectory;

    private readonly FrameView _listFrame;
    private readonly FrameView _detailFrame;
    private readonly TextView _preview;
    private readonly ShortcutListView _list;
    private readonly Label _detail;
    private readonly MemoView _memo; // 詳細のメモ。長いと切れるので、一覧にいたまま Ctrl+↑↓ でスクロールする
    private Guid? _memoTaskId; // _memo に出しているタスク。別のタスクを選んだら先頭に戻す
    private readonly Label _footer;
    private readonly Label _filterPrompt;
    private readonly TextField _filterField;
    private readonly ObservableCollection<string> _rows = [];
    private readonly List<Span[]> _rowSpans = []; // _rows と同じ行を部分ごとの色で
    private readonly List<TaskItem?> _rowTasks = []; // 見出し行は null
    private readonly List<TaskItem> _numbered = []; // 数字キー 1〜9 で開始・停止できるタスク（上から順）

    private DateOnly _shownDay;
    private object? _timer;

    /// <summary>一覧の絞り込み（<see cref="TaskFilter"/>）。null なら全部出す。</summary>
    private string? _filter;

    /// <summary>今 [今日の予定] に出しているタスク。並べ替えを区切りの中に閉じるのに使う。</summary>
    private HashSet<Guid> _plannedIds = [];

    /// <summary>[保留] を開いて出すか。</summary>
    private bool _showStale;

    /// <summary>詳細欄を出すか（i で切り替え）。隠すと一覧が横いっぱいに広がる。起動のたびに出す側に戻る。</summary>
    private bool _showDetail = true;

    public MainWindow(IApplication app, TaskService service, TaskStore store, AppConfig config, string configPath)
    {
        _app = app;
        _service = service;
        _store = store;
        _config = config;
        _configPath = configPath;
        _savedDataDirectory = config.DataDirectory;

        Title = AppTitle;

        var listFrame = _listFrame = new FrameView
        {
            Title = "タスク",
            X = 0,
            Y = 0,
            Width = Dim.Percent(ListWidthPercent),
            Height = Dim.Fill(1),
        };
        _list = new ShortcutListView
        {
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            Shortcut = HandleKey,
        };
        _list.Source = new TaskListSource(_rows, _rowSpans);
        _list.ValueChanged += (_, _) => UpdateDetail();
        listFrame.Add(_list);

        var detailFrame = _detailFrame = new FrameView
        {
            Title = "詳細",
            X = Pos.Right(listFrame),
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(1),
            // 詳細は見るだけ。FrameView は既定でフォーカスを取り（TabGroup）、クリックで移ると矢印キーで一覧に戻れないので取らせない
            CanFocus = false,
        };
        _detail = new Label { Width = Dim.Fill(), Height = DetailHeaderLines };
        // 毎秒書き直す時間の欄とは分けておく（同じ欄だと、書き直すたびにスクロールが先頭へ戻る）
        _memo = new MemoView
        {
            Y = DetailHeaderLines,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
        };
        detailFrame.Add(_detail, _memo);

        // よく使うものだけ。全部は ? で出す（幅のせまい端末でも切れにくいように1行に収める）
        _footer = new Label
        {
            X = 1,
            Y = Pos.AnchorEnd(1),
            Width = Dim.Fill(),
            Height = 1,
            Text = FooterText,
        };

        // 絞り込みの入力欄。/ で出してフッターと入れ替える。打つたびに一覧を絞る
        _filterPrompt = new Label { X = 1, Y = Pos.AnchorEnd(1), Text = "絞り込み（#名前: プロジェクト・作業分類  Enter: 決定  Esc: 解除）:", Visible = false };
        _filterField = new TextField
        {
            X = Pos.Right(_filterPrompt) + 1,
            Y = Pos.AnchorEnd(1),
            Width = Dim.Fill(1),
            Visible = false,
        };
        _filterField.TextChanged += (_, _) =>
        {
            if (!_filterField.Visible) return;
            _filter = string.IsNullOrWhiteSpace(_filterField.Text) ? null : _filterField.Text.Trim();
            Refresh();
        };
        _filterField.KeyDown += (_, key) =>
        {
            if (key == Key.Esc) CloseFilter(clear: true);
            else if (key == Key.Enter) CloseFilter(clear: false);
            else if (key == Key.CursorUp || key == Key.CursorDown)
            {
                CloseFilter(clear: false);
                HandleKey(key); // そのまま一覧の選択を動かす
            }
            else return;
            key.Handled = true;
        };
        // マウスで一覧をクリックしたときなど、ほかへ移ったら絞り込みを残して閉じる
        _filterField.HasFocusChanged += (_, e) =>
        {
            if (!e.NewValue && _filterField.Visible) CloseFilter(clear: false);
        };

        // Ctrl+O で一覧と詳細を隠して、今日の日報を画面いっぱいに出す（Norton Commander の Ctrl+O 風）
        _preview = new TextView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(1),
            ReadOnly = true,
            WordWrap = true,
            Visible = false,
        };
        Dialogs.ScrollOnArrows(_preview);
        _preview.KeyDown += (_, key) =>
        {
            if (key != Key.O.WithCtrl && key != Key.Esc && key != Key.Q) return;
            key.Handled = true;
            ClosePreview();
        };

        Add(listFrame, detailFrame, _preview, _footer, _filterPrompt, _filterField);

        _service.Changed += Save;
        Refresh();

        // 毎秒: ヘッダーと詳細の時間を更新し、業務日の切り替わりを見る（F-D-03）
        _timer = _app.AddTimeout(TimeSpan.FromSeconds(1), () =>
        {
            if (_service.Today != _shownDay) Refresh();
            else
            {
                UpdateTitle();
                UpdateDetail();
            }
            return true;
        });

        // 起動直後に止め忘れを確認する（F-W-07）
        _app.AddTimeout(TimeSpan.FromMilliseconds(100), () =>
        {
            CheckForgottenTimer();
            return false;
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _service.Changed -= Save;
            if (_timer is not null) _app.RemoveTimeout(_timer);
            _timer = null;
        }
        base.Dispose(disposing);
    }

    // ---------- 表示 ----------

    private TaskItem? Selected =>
        _list.Value is int i && i >= 0 && i < _rowTasks.Count ? _rowTasks[i] : null;

    private void Refresh()
    {
        var keep = Selected?.Id;
        _shownDay = _service.Today;

        _rows.Clear();
        _rowSpans.Clear();
        _rowTasks.Clear();
        _numbered.Clear();

        // 前の業務日の日報で選んだ「明日の予定」を上に出す。下の未完了には重ねて出さない
        var planned = _service.PlannedToday();
        _plannedIds = planned.Select(t => t.Id).ToHashSet();
        var shownPlanned = planned.Where(IsShown).ToList();
        if (shownPlanned.Count > 0)
        {
            AddHeader("[今日の予定]");
            foreach (var t in shownPlanned) AddTask(t, OpenMark(t));
        }

        // 手で保留にしたもの・長く触っていないものは [保留] に分ける。ふだんはたたんでおき、件数だけ出す
        var open = _service.OpenTasks().Where(IsInOpenSections).ToList();
        var held = open.Where(IsHeld).ToList();

        AddHeader("[未完了]");
        foreach (var t in open.Where(t => !IsHeld(t)))
            AddTask(t, OpenMark(t));

        if (held.Count > 0)
        {
            var expanded = HeldExpanded;
            var why = _config.StaleTaskDays > 0 ? $"手で保留・{_config.StaleTaskDays}日以上触っていない" : "手で保留";
            AddHeader($"[保留 {held.Count}件（{why}）]" +
                      (_filter is not null ? "" : expanded ? "  h: たたむ" : "  h: 開く"));
            if (expanded)
                foreach (var t in held) AddTask(t, OpenMark(t));
        }

        AddHeader("[今日の完了]");
        foreach (var t in _service.CompletedOn(_shownDay).Where(IsShown))
            AddTask(t, "✓");

        _listFrame.Title = _filter is null ? "タスク" : $"タスク（絞り込み: {_filter}　Esc: 解除）";

        // 選択を戻す。なければ最初のタスク行
        var idx = keep is { } id ? _rowTasks.FindIndex(t => t?.Id == id) : -1;
        if (idx < 0) idx = _rowTasks.FindIndex(t => t is not null);
        if (idx < 0) idx = 0;
        _list.Value = idx;

        UpdateTitle();
        UpdateDetail();
    }

    private bool IsShown(TaskItem t) => TaskFilter.Matches(t, _filter);

    /// <summary>[未完了] か [保留] に出る（[今日の予定] には出ていない）、絞り込みに当たるタスク。</summary>
    private bool IsInOpenSections(TaskItem t) => !_plannedIds.Contains(t.Id) && IsShown(t);

    /// <summary>[保留] を開いて出しているか。絞り込み中は探しているものが隠れないように開く。</summary>
    private bool HeldExpanded => _showStale || _filter is not null;

    private bool IsHeld(TaskItem t) => _service.IsOnHold(t, _config.StaleTaskDays);

    private static string OpenMark(TaskItem t) => t.IsRunning ? "▶" : t.WorkLogs.Count > 0 ? "・" : " ";

    private void AddHeader(string text) => AddRow(null, new Span(text, Tone.Header));

    /// <summary>
    /// 1行: 印、優先度（! 高 / ↓ 低）、タイトル、#プロジェクト/作業分類、〆期限。
    /// 色: 作業中は緑、! は黄、#プロジェクトと期限は灰色（今日は黄、期限切れは赤）、完了した行は全部暗い灰色。
    /// </summary>
    private void AddTask(TaskItem t, string mark)
    {
        var done = t.IsCompleted;
        Tone Or(Tone tone) => done ? Tone.Done : tone;

        var main = Or(t.IsRunning ? Tone.Running : Tone.Normal);
        var priority = t.Priority switch
        {
            TaskPriority.High => new Span("!", Or(Tone.High)),
            TaskPriority.Low => new Span("↓", Or(Tone.Muted)),
            _ => new Span(""),
        };
        var project = new Span(t.ProjectLabel is { } p ? $"  #{p}" : "", Or(Tone.Muted));
        var due = done || t.Due is not { } d ? new Span("")
            : _service.IsOverdue(t) ? new Span($"  〆{d:MM-dd} 期限切れ", Tone.Overdue)
            : d == _shownDay ? new Span("  〆今日", Tone.DueToday)
            : new Span($"  〆{d:MM-dd}", Tone.Muted);

        // 未完了で見えているタスクに上から 1〜9 の番号を振る（数字キーで開始・停止）
        var number = "  ";
        if (!done && _numbered.Count < 9)
        {
            _numbered.Add(t);
            number = $"{_numbered.Count} ";
        }

        AddRow(t, new Span(number, Or(t.IsRunning ? Tone.Running : Tone.Muted)), new Span($"{mark} ", main),
            priority, new Span(t.Title, main), project, due);
    }

    private void AddRow(TaskItem? task, params Span[] spans)
    {
        // 色の情報を先に入れる: _rows を変えると一覧が描き直されるので、そのときに揃っているように
        _rowSpans.Add(spans);
        _rowTasks.Add(task);
        _rows.Add(string.Concat(spans.Select(s => s.Text)));
    }

    /// <summary>
    /// 作業中はタスクのその日の合計（今までに止めた分も入れる）と、今回の計測を出す。
    /// 今回の分だけだと、止めて開き直すたびに 0 から数え直しに見えるため。
    /// 日の切り替わりをまたいで動かしていたら、合計は今の業務日に入る分だけ（今回の分は始めてからずっと）。
    /// </summary>
    private void UpdateTitle()
    {
        var title = _service.Running is { } r
            ? $"{AppTitle}  ▶ 作業中: {r.Task.Title} " +
              $"{DurationFormat.Clock(_service.DurationOn(r.Task, _service.Today))}" +
              $"（今回 {DurationFormat.Clock(r.Log.DurationAt(_service.Now))}）"
            : $"{AppTitle}  {BusinessDayCalendar.Key(_shownDay)}（{BusinessDayCalendar.JaWeekday(_shownDay)}）";
        if (_service.TotalDurationOn(_shownDay) > WellDoneAfter) title += "  おつかれさま";
        Title = title;

        // ターミナルのタブ・タスクバー: 切れても状態が分かるように、印と時間を先に置く。時間は分まで（今日の合計）
        ConsoleTitle.Set(_service.Running is { } running
            ? $"▶ {ShortClock(_service.DurationOn(running.Task, _service.Today))} {running.Task.Title} - hibi"
            : "⏸ 停止中 - hibi");
    }

    /// <summary>`0:42` 形式（時間:分）。</summary>
    private static string ShortClock(TimeSpan d) =>
        d < TimeSpan.Zero ? "0:00" : $"{(long)d.TotalHours}:{d.Minutes:00}";

    private void UpdateDetail()
    {
        if (Selected is not { } t)
        {
            _detail.Text = "";
            SetMemo(null, null);
            return;
        }
        var state = t.State switch
        {
            TaskState.Running => "作業中",
            TaskState.Completed => $"完了（{t.CompletedAt:MM-dd HH:mm}）",
            _ when t.OnHold => "保留（手で保留）",
            _ when IsHeld(t) => "保留（長く触っていない）",
            _ => t.WorkLogs.Count > 0 ? "未完了" : "未着手",
        };
        var last = _service.LastActivityDay(t);
        var ago = _shownDay.DayNumber - last.DayNumber;
        var due = t.Due is { } d
            ? $"{BusinessDayCalendar.Key(d)}（{BusinessDayCalendar.JaWeekday(d)}）{(_service.IsOverdue(t) ? " 期限切れ" : "")}"
            : "-";
        _detail.Text =
            $"タイトル: {t.Title}\n" +
            $"プロジェクト: {t.Project ?? "-"}\n" +
            $"作業分類: {t.Activity ?? "-"}\n" +
            $"状態: {state}\n" +
            $"優先度: {Dialogs.PriorityLabel(t.Priority)}  期限: {due}\n" +
            $"最後に触った日: {BusinessDayCalendar.Key(last)}（{(ago <= 0 ? "今日" : $"{ago}日前")}）\n" +
            $"今日: {DurationFormat.Compact(_service.DurationOn(t, _shownDay))} / 累計: {DurationFormat.Compact(_service.TotalDuration(t))}\n" +
            $"\nメモ{MemoHint(t.Memo)}:";
        SetMemo(t.Id, t.Memo ?? "-");
    }

    private static string MemoHint(string? memo) =>
        MemoLinks.Extract(memo).Count > 0 ? "（Ctrl+↑↓: スクロール  l: リンクを開く）"
        : memo is null ? ""
        : "（Ctrl+↑↓: スクロール）";

    /// <summary>メモの欄を書き直す。中身が同じなら触らない（スクロールを保つ）。別のタスクなら先頭から出す。</summary>
    private void SetMemo(Guid? taskId, string? text)
    {
        var sameTask = taskId == _memoTaskId;
        if (sameTask && _memo.Source == (text ?? "")) return;
        var top = _memo.Viewport.Y;
        _memoTaskId = taskId;
        _memo.SetMemo(text ?? "");
        ScrollMemoTo(sameTask ? top : 0);
    }

    private void ScrollMemo(int delta) => ScrollMemoTo(_memo.Viewport.Y + delta);

    private void ScrollMemoTo(int top)
    {
        top = Math.Clamp(top, 0, Math.Max(0, _memo.Lines - _memo.Viewport.Height));
        _memo.InsertionPoint = new System.Drawing.Point(0, top);
        _memo.ScrollTo(new System.Drawing.Point(0, top));
        _memo.SetNeedsDraw();
    }

    // ---------- キー操作（要件 5.2） ----------

    private bool HandleKey(Key key)
    {
        // 見出し行は飛ばして移動する
        if (key == Key.CursorUp || key == Key.CursorDown)
        {
            var step = key == Key.CursorUp ? -1 : 1;
            for (var i = (_list.Value ?? 0) + step; i >= 0 && i < _rowTasks.Count; i += step)
                if (_rowTasks[i] is not null)
                {
                    _list.Value = i;
                    break;
                }
            return true;
        }

        if (key == Key.CursorUp.WithShift || key == Key.CursorDown.WithShift)
        {
            Run(() => MoveSelected(key == Key.CursorUp.WithShift ? -1 : 1));
            return true;
        }

        // 一覧にいたまま詳細のメモをスクロールする（Ctrl+PageUp/PageDown は1画面分）
        int? memoDelta =
            key == Key.CursorDown.WithCtrl ? 1
            : key == Key.CursorUp.WithCtrl ? -1
            : key == Key.PageDown.WithCtrl ? Math.Max(1, _memo.Viewport.Height - 1)
            : key == Key.PageUp.WithCtrl ? -Math.Max(1, _memo.Viewport.Height - 1)
            : null;
        if (memoDelta is { } md)
        {
            if (_showDetail) ScrollMemo(md);
            return true;
        }

        // 絞り込み中の Esc は解除。絞り込んでいなければ今までどおり（アプリの既定の動き）に任せる
        if (key == Key.Esc && _filter is not null)
        {
            _filter = null;
            Refresh();
            return true;
        }

        // 1〜9: その番号のタスクを選んで、タイマーを開始 / 停止
        if (key.AsRune.Value is >= '1' and <= '9' && key.AsRune.Value - '1' is var n && n < _numbered.Count)
        {
            _list.Value = _rowTasks.IndexOf(_numbered[n]);
            Run(ToggleTimer);
            return true;
        }

        // 0: 計測中のタイマーを止める（どのタスクを選んでいても。動いていなければ何もしない）
        if (key.AsRune.Value == '0')
        {
            if (_service.Running is not null) Run(_service.Stop);
            return true;
        }

        Action? action =
            key.AsRune.Value == '/' ? OpenFilter
            : key.AsRune.Value == '?' ? () => Dialogs.Help(_app, HelpText)
            : key == Key.O.WithCtrl ? OpenPreview
            : key.AsRune.Value == '+' ? () => ChangePriority(1)
            : key.AsRune.Value == '-' ? () => ChangePriority(-1)
            : key == Key.A ? AddTask
            : key == Key.Enter ? ToggleTimer
            : key == Key.Enter.WithShift ? StartFromTime
            : key == Key.D ? ToggleComplete
            : key == Key.E ? EditTask
            : key == Key.T ? EditWorkLogs
            : key == Key.X ? DeleteTask
            : key == Key.X.WithShift ? ArchiveOld
            : key == Key.N ? () => EditNote(_service.Today)
            : key == Key.N.WithShift ? () => WithPastDay("ふり返りを書く", EditNote)
            : key == Key.R ? () => OutputReport(_service.Today)
            : key == Key.R.WithShift ? () => WithPastDay("日報を出力", OutputReport)
            : key == Key.M ? OutputMonthlyReport
            : key == Key.W ? OutputWeeklyReport
            : key == Key.H ? () => _showStale = !_showStale
            : key == Key.I ? ToggleDetail
            : key == Key.L ? OpenLink
            : key == Key.P ? ToggleHold
            : key == Key.S ? GroupByProject
            : key == Key.C ? EditConfig
            : key == Key.Q ? ConfirmQuit
            : null;
        if (action is null) return false;

        Run(action);
        return true;
    }

    /// <summary>? で出すキー操作の一覧。</summary>
    private const string HelpText =
        """
        [タスク]
          ↑ / ↓          タスクを選ぶ
          a              追加
          e              編集（タイトル・プロジェクト・作業分類・期限・優先度・メモ）
          Enter          タイマーを開始 / 停止
          1〜9           その番号のタスクのタイマーを開始 / 停止（未完了のタスクに上から番号が付く）
          0              動いているタイマーを停止
          Shift+Enter    さかのぼって開始（9:30 / -15 などの時刻から）
          d              完了にする / 完了を取り消す
          t              作業記録を修正
          x              削除
          Shift+X        古い完了タスクをアーカイブに移す（tasks.json を小さくする）
          p              保留にする / 保留から戻す
          + / -          優先度を1つ上げる / 下げる（低 ↔ 普通 ↔ 高）

        [一覧]
          /              絞り込み（スペース区切り: すべてを含む  #名前: プロジェクト・作業分類）
          Esc            絞り込みを解除
          Shift+↑ / ↓    区切りの中で並べ替える
          s              区切りごとにプロジェクト・作業分類でまとめる
          h              [保留] を開く / たたむ
          i              詳細欄を隠す / 出す（隠すと一覧が横いっぱいになる）
          Ctrl+↑ / ↓     詳細欄のメモをスクロール（Ctrl+PageUp / PageDown で1画面分）
          l              メモの中のリンク（URL・ファイル・フォルダ）を開く（開く前に確認する）

        [ふり返り・日報]
          n              今日のふり返りを書く
          r              明日の予定を選んで日報を出力（クリップボードにもコピー）
          Shift+N / R    過去の業務日を選んで、ふり返り / 日報
          w              週報を出力
          m              月報を出力

        [その他]
          Ctrl+O         今日の日報を画面いっぱいに出す（もう一度 Ctrl+O か Esc で戻る）
          c              設定（フォルダ・日の切り替わり・止め忘れの警告・自動で保留）
          ?              このヘルプ
          q              終了

        [ダイアログの中]
          Enter          1行の欄で OK
          Ctrl+S         保存（複数行の欄でも）
          Esc            キャンセル
        """;

    /// <summary>操作を実行し、入力エラーはメッセージで知らせる。</summary>
    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException)
        {
            Dialogs.Error(_app, ex.Message);
        }
        Refresh();
    }

    private void AddTask()
    {
        if (Dialogs.EditTask(_app, "タスクを追加", null, _service.Projects(), _service.Activities(), _service.Today) is not { } r) return;
        var t = _service.Add(r.Title, r.Project, r.Memo, r.Due, r.Priority, r.Activity);
        Refresh();
        if (_rowTasks.IndexOf(t) is var i and >= 0) _list.Value = i; // 絞り込みで見えないときは選択を動かさない
    }

    private void ConfirmQuit()
    {
        var running = _service.Running is { } r ? $"\n「{r.Task.Title}」のタイマーは動いたままです。" : "";
        if (Dialogs.Confirm(_app, "終了", $"hibi を終了しますか？{running}", "終了"))
            _app.RequestStop();
    }

    /// <summary>
    /// メイン画面では Esc で終了させない（Terminal.Gui の既定は Esc = 終了）。
    /// ダイアログを閉じた直後の Esc（日本語入力の取り消しなど）で、うっかり終わってしまうため。
    /// 絞り込みの解除は一覧のキー操作（<see cref="HandleKey"/>）で先に処理している。
    /// </summary>
    protected override bool OnKeyDown(Key key) => key == Key.Esc || base.OnKeyDown(key);

    /// <summary>フッターを絞り込みの入力欄に替える。今の絞り込みの続きから打てる。</summary>
    private void OpenFilter()
    {
        _footer.Visible = false;
        _filterPrompt.Visible = true;
        _filterField.Visible = true;
        _filterField.Text = _filter ?? "";
        _filterField.SetFocus();
        _filterField.MoveEnd();
    }

    /// <summary>
    /// 一覧と詳細を隠して、今日の日報をそのまま見せる。開いたときの内容で、保存も出力もしない
    /// （明日の予定とふり返りは、今保存されているものが入る）。
    /// </summary>
    private void OpenPreview()
    {
        _preview.Text = ReportGenerator.Generate(_service, _service.Today);
        _listFrame.Visible = false;
        _detailFrame.Visible = false;
        _preview.Visible = true;
        _footer.Text = "日報のプレビュー（まだ出力していません）  ↑↓: スクロール  Ctrl+O/Esc: 一覧に戻る";
        _preview.SetFocus();
    }

    /// <summary>
    /// 選んでいるタスクのメモにあるリンクを開く。複数あれば選んでもらう。開く前に必ず行き先を見せて確認する
    /// （<see cref="LinkOpener"/>）。
    /// </summary>
    private void OpenLink()
    {
        if (Selected is not { } t) return;
        var links = MemoLinks.Extract(t.Memo);
        if (links.Count == 0)
        {
            Dialogs.Info(_app, "リンクを開く",
                """
                メモにリンクがありません。
                開けるのは https:// / http:// の URL と、C:\... や \\サーバー\共有\... のパスです
                （空白を含むパスは "..." で囲みます）。
                """);
            return;
        }
        var link = links.Count == 1 ? links[0]
            : Dialogs.Pick(_app, "開くリンクを選ぶ", links.Select(l => l.Text).ToList()) is int i ? links[i]
            : null;
        if (link is not null) LinkOpener.Open(_app, link);
    }

    /// <summary>詳細欄を隠す / 出す。せまい画面で一覧を広く使うため。</summary>
    private void ToggleDetail()
    {
        _showDetail = !_showDetail;
        ApplyDetailVisibility();
    }

    private void ApplyDetailVisibility()
    {
        _detailFrame.Visible = _showDetail;
        _listFrame.Width = _showDetail ? Dim.Percent(ListWidthPercent) : Dim.Fill();
    }

    private void ClosePreview()
    {
        _preview.Visible = false;
        _listFrame.Visible = true;
        ApplyDetailVisibility();
        _footer.Text = FooterText;
        _list.SetFocus();
        Refresh();
    }

    /// <summary>入力欄を閉じて一覧に戻る。<paramref name="clear"/> なら絞り込みも解除する。</summary>
    private void CloseFilter(bool clear)
    {
        // 先に隠す: Text を消したときの TextChanged と、フォーカスが外れたときの呼び直しを止める
        _filterField.Visible = false;
        _filterPrompt.Visible = false;
        _footer.Visible = true;
        if (clear)
        {
            _filterField.Text = "";
            _filter = null;
        }
        _list.SetFocus();
        Refresh();
    }

    /// <summary>
    /// 選んでいるタスクを、同じ区切り（[今日の予定]・[未完了]・[保留]）の中で見えている隣と入れ替える。
    /// [今日の予定] は前の業務日の日報で選んだ予定の順を変える。
    /// </summary>
    private void MoveSelected(int delta)
    {
        if (Selected is not { } t || t.IsCompleted) return;
        if (_plannedIds.Contains(t.Id))
        {
            _service.MovePlanned(t.Id, delta, IsShown);
            return;
        }
        var held = IsHeld(t);
        _service.MoveOpen(t.Id, delta, o => IsInOpenSections(o) && IsHeld(o) == held);
    }

    /// <summary>
    /// 今見えている未完了タスクを、区切りごとにプロジェクトでまとめる。[今日の予定] は日報で選んだ予定の順を変える。
    /// たたんでいる [保留] は見えていないので動かさない。
    /// </summary>
    private void GroupByProject()
    {
        _service.GroupPlannedByProject(IsShown);
        _service.GroupOpenByProject(t => IsInOpenSections(t) && (HeldExpanded || !IsHeld(t)));
    }

    /// <summary>選んでいる未完了タスクの優先度を1段上げ下げする。端なら何もしない。</summary>
    private void ChangePriority(int delta)
    {
        if (Selected is { IsCompleted: false } t) _service.ChangePriority(t.Id, delta);
    }

    /// <summary>保留（手で・自動どちらも）なら戻し、そうでなければ手で保留にする。</summary>
    private void ToggleHold()
    {
        if (Selected is not { } t || t.IsCompleted) return;
        if (t.IsRunning)
            throw new InvalidOperationException("計測中のタスクは保留にできません。先にタイマーを止めてください。");
        _service.SetOnHold(t.Id, !IsHeld(t));
    }

    private void ToggleTimer()
    {
        if (Selected is { } t) _service.Toggle(t.Id);
    }

    /// <summary>
    /// 開始を押し忘れたとき: 時刻を聞いて、その時刻から計測を始める。
    /// 入力欄の最初の値は、同じタスクが計測中ならその開始、そうでなければ最後に止めた時刻（12時間以内なら）。
    /// </summary>
    private void StartFromTime()
    {
        if (Selected is not { } t) return;
        TaskService.RequireStartable(t); // 時刻を聞く前に知らせる

        var now = _service.Now;
        var running = _service.Running;
        var last = _service.LatestEnd(except: running?.Log);
        string Clock(DateTimeOffset at) => at.ToString(at.Date == now.Date ? "H:mm" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        string initial;
        string? hint;
        if (running is { } same && same.Task == t)
        {
            initial = Clock(same.Log.Start);
            hint = $"いま計測中（{Clock(same.Log.Start)} から）。開始時刻を直します。";
        }
        else if (last is { } l && now - l.At <= TimeSpan.FromHours(12))
        {
            initial = Clock(l.At);
            hint = $"最後に止めた時刻: {Clock(l.At)}（{l.Task.Title}）";
        }
        else
        {
            initial = "-15";
            hint = null;
        }
        if (running is { } other && other.Task != t)
            hint = $"いま計測中の「{other.Task.Title}」は、入れた時刻で止めます。";

        Dialogs.AskStartTime(_app, t.Title, initial, hint, () => _service.Now, at => _service.StartAt(t.Id, at));
    }

    private void ToggleComplete()
    {
        if (Selected is not { } t) return;
        if (!t.IsCompleted)
        {
            _service.Complete(t.Id);
            return;
        }
        if (Dialogs.Confirm(_app, "完了の取り消し", $"「{t.Title}」を未完了に戻しますか？", "戻す"))
            _service.Uncomplete(t.Id);
    }

    private void EditTask()
    {
        if (Selected is not { } t) return;
        if (Dialogs.EditTask(_app, "タスクを編集", new TaskInput(t.Title, t.Project, t.Activity, t.Memo, t.Due, t.Priority),
                _service.Projects(), _service.Activities()) is { } r)
            _service.Edit(t.Id, r.Title, r.Project, r.Activity, r.Memo, r.Due, r.Priority);
    }

    private void EditWorkLogs()
    {
        if (Selected is not { } t) return;
        Dialogs.EditWorkLogs(_app, $"作業記録: {t.Title}", t.WorkLogs, logs => _service.ReplaceWorkLogs(t.Id, logs));
    }

    private void DeleteTask()
    {
        if (Selected is not { } t) return;
        if (Dialogs.Confirm(_app, "削除", $"「{t.Title}」を削除しますか？\n作業記録も消えます。", "削除"))
            _service.Delete(t.Id);
    }

    /// <summary>業務日を選んでから実行する。最初は前の業務日が入っている。</summary>
    private void WithPastDay(string title, Action<DateOnly> action)
    {
        var today = _service.Today;
        if (Dialogs.AskDay(_app, title, today.AddDays(-1), today) is { } day) action(day);
    }

    private void EditNote(DateOnly day)
    {
        if (Dialogs.EditNotes(_app, $"ふり返り {BusinessDayCalendar.Key(day)}", _service.GetNotes(day)) is { } notes)
            _service.SetNotes(day, notes);
    }

    private void OutputReport(DateOnly day)
    {
        if (ReportView(day) is not { } view) return;
        if (Dialogs.PrepareReport(_app, _service, view, day) is not { } input) return;
        var previous = _service.GetDay(day);
        var previousTomorrow = previous?.TomorrowTaskIds?.ToList();
        var previousNotes = _service.GetNotes(day);
        _service.SetTomorrow(day, input.Tomorrow);
        _service.SetNotes(day, input.Notes);

        var markdown = ReportGenerator.Generate(view, day);
        // ファイルに書けなくても、貼り付けには使えるように先にコピーしておく。
        var copied = CopyToClipboard(markdown);
        var copyNote = copied ? "クリップボードにもコピーしました" : "クリップボードにはコピーできませんでした";
        if (WriteReport("日報", () => ReportWriter.Write(_config.ReportDirectoryPath, day, markdown), copyNote) is { } path)
            Dialogs.Info(_app, "日報を出力しました", $"{path}\n{copyNote}");
        else if (!copied)
        {
            // ファイルにもクリップボードにも出せなかったなら日報は出ていないので、選んだ予定とふり返りも元に戻す。
            _service.SetTomorrow(day, previousTomorrow);
            _service.SetNotes(day, previousNotes);
        }
    }

    /// <summary>
    /// 報告のファイルを書いてパスを返す。書けなければ「<paramref name="kind"/>を保存できませんでした」と知らせて null
    /// （<paramref name="note"/> があれば、その下に添える）。
    /// </summary>
    private string? WriteReport(string kind, Func<string> write, string? note = null)
    {
        try
        {
            return write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(_app, $"{kind}を保存できませんでした: {ex.Message}" + (note is null ? "" : $"\n{note}"));
            return null;
        }
    }

    private bool CopyToClipboard(string text)
    {
        try
        {
            return _app.Clipboard is { IsSupported: true } clipboard && clipboard.TrySetClipboardData(text);
        }
        catch (Exception)
        {
            // クリップボードは他のアプリが掴んでいることがある。日報の出力は止めない。
            return false;
        }
    }

    private void OutputMonthlyReport()
    {
        if (Dialogs.AskMonth(_app, "月報を出力", _service.Today) is not { } month) return;

        if (ReportView(ReportPeriod.MonthOf(month).From) is not { } view) return;
        var markdown = ReportGenerator.GenerateMonthly(view, month);
        if (WriteReport("月報", () => ReportWriter.WriteMonthly(_config.ReportDirectoryPath, month, markdown)) is { } path)
            Dialogs.Info(_app, "月報を出力しました", path);
    }

    private void OutputWeeklyReport()
    {
        var today = _service.Today;
        if (Dialogs.AskDay(_app, "週報を出力", today, today, "その週の中の業務日（yyyy-MM-dd）。週は月曜〜日曜") is not { } day)
            return;

        var week = ReportPeriod.WeekOf(day);
        if (ReportView(week.From) is not { } view) return;
        var markdown = ReportGenerator.GenerateWeekly(view, day);
        if (WriteReport("週報", () => ReportWriter.WriteWeekly(_config.ReportDirectoryPath, week, markdown)) is { } path)
            Dialogs.Info(_app, "週報を出力しました",
                $"{BusinessDayCalendar.Key(week.From)} 〜 {BusinessDayCalendar.Key(week.To)}\n{path}");
    }

    // ---------- アーカイブ ----------

    /// <summary>
    /// <paramref name="from"/> からの期間の報告に使うサービス。古い期間ならアーカイブを読み足す（<see cref="TaskArchive.ViewFrom"/>）。
    /// アーカイブが読めなければ知らせて null（足りない内容で出力しないように）。
    /// </summary>
    private TaskService? ReportView(DateOnly from)
    {
        try
        {
            return TaskArchive.ViewFrom(_service, _store, from);
        }
        catch (Exception ex) when (ex is DataLoadException or IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(_app, $"アーカイブを読めないので出力しません: {ex.Message}\n{_store.ArchiveDirectory}");
            return null;
        }
    }

    /// <summary>古い完了タスクをアーカイブに移す（<see cref="TaskArchive"/>）。件数を見せて確認し、先にバックアップを取る。</summary>
    private void ArchiveOld()
    {
        var days = _config.ArchiveAfterDays;
        var plan = TaskArchive.Plan(_service, days);
        if (plan.Count == 0)
        {
            Dialogs.Info(_app, "アーカイブ",
                $"移すものはありません。\n完了してから {days} 日以上触っていないタスクを移します（日数は c の設定で変えられます）。");
            return;
        }
        var files = string.Join("\n", plan.Select(p => $"  {Path.GetFileName(_store.ArchivePath(p.Year))}  {p.Count} 件"));
        var message =
            $"完了してから {days} 日以上触っていないタスク {plan.Sum(p => p.Count)} 件を、\n" +
            $"{_store.ArchiveDirectory} に移します。\n\n{files}\n\n" +
            "一覧と、プロジェクト・作業分類の候補には出なくなります。\n" +
            "過去の日報・週報・月報には今までどおり入ります。\n" +
            "移す前に tasks.json のバックアップを取ります。";
        if (!Dialogs.Confirm(_app, "古い完了タスクをアーカイブ", message, "移す")) return;

        try
        {
            _store.Backup(_service.Now);
            var moved = TaskArchive.Archive(_service, _store, days); // tasks.json は Changed で保存される
            Dialogs.Info(_app, "アーカイブ", $"{moved} 件を移しました。\n{_store.ArchiveDirectory}");
        }
        catch (Exception ex) when (ex is DataLoadException or IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(_app, $"アーカイブできませんでした（何も移していません）: {ex.Message}");
        }
    }

    // ---------- 設定 ----------

    /// <summary>
    /// 設定を画面で変えて config.json に書く。データのフォルダ以外はすぐに効く
    /// （止め忘れの警告は起動したときに見るので、次の起動から）。
    /// </summary>
    private void EditConfig()
    {
        var shown = _config.Clone();
        shown.DataDirectory = _savedDataDirectory;
        if (Dialogs.EditConfig(_app, shown, _configPath) is not { } edited) return;

        if (!SamePath(edited.DataDirectoryPath, shown.DataDirectoryPath) && !ConfirmDataDirectory(edited.DataDirectoryPath))
            return;

        try
        {
            edited.Save(_configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(_app, $"設定を保存できませんでした: {ex.Message}");
            return;
        }

        _savedDataDirectory = edited.DataDirectory;
        _config.ReportDirectory = edited.ReportDirectory;
        _config.DayBoundary = edited.DayBoundary;
        _config.ForgottenTimerWarningHours = edited.ForgottenTimerWarningHours;
        _config.StaleTaskDays = edited.StaleTaskDays;
        _config.ArchiveAfterDays = edited.ArchiveAfterDays;
        if (edited.DayBoundaryTime != _service.Calendar.Boundary)
            _service.Calendar = new BusinessDayCalendar(edited.DayBoundaryTime);
    }

    /// <summary>データのフォルダを変えるときは、次の起動でどうなるかを先に見せる。</summary>
    private bool ConfirmDataDirectory(string newDirectory)
    {
        var next = new TaskStore(newDirectory);
        var what = File.Exists(next.DataPath)
            ? "そのフォルダの tasks.json を使います。"
            : "そのフォルダにはまだデータがないので、空の状態から始まります。\n" +
              $"今のデータを使い続けるなら、終了してから\n  {_store.DataPath}\nをそのフォルダにコピーしてください。";
        return Dialogs.Confirm(_app, "データのフォルダを変える",
            $"次の起動から\n  {newDirectory}\nを使います。今のデータは移しません。\n{what}", "変える");
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    // ---------- 止め忘れ（F-W-07） ----------

    private void CheckForgottenTimer()
    {
        if (_service.Running is not { } r) return;
        var elapsed = r.Log.DurationAt(_service.Now);
        if (elapsed < _config.ForgottenTimerWarning) return;

        var stop = Dialogs.Confirm(_app, "止め忘れていませんか？",
            $"「{r.Task.Title}」のタイマーが {DurationFormat.Compact(elapsed)} 動いています。\n" +
            $"開始: {r.Log.Start:yyyy-MM-dd HH:mm}",
            "終了時刻を入れて止める", "続ける");
        if (!stop) return;

        Dialogs.AskDateTime(_app, "終了時刻", "作業を終えた時刻（yyyy-MM-dd HH:mm）", r.Log.Start.AddHours(1),
            end => _service.StopAt(end));
        Refresh();
    }

    // ---------- 保存（N-R-01） ----------

    private void Save()
    {
        try
        {
            _store.Save(_service.Data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(_app, $"データを保存できませんでした: {ex.Message}");
        }
    }
}

/// <summary>キー操作を先に受け取れる ListView（文字キーでの項目ジャンプより優先する）。</summary>
internal sealed class ShortcutListView : ListView
{
    public Func<Key, bool>? Shortcut { get; set; }

    protected override bool OnKeyDown(Key key) => Shortcut?.Invoke(key) == true || base.OnKeyDown(key);
}
