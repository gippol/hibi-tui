<#
.SYNOPSIS
  README の画面の画像を撮るためのサンプルデータを作る（hibi-desktop 用）。

.DESCRIPTION
  実行した日を「今日」として、日付を合わせた tasks.json と config.json を -OutDir に書く。
  いつものデータ（%APPDATA%\hibi-desktop）には触らない。

  入っているもの:
  - まとまり 3 つ（進み具合が違う）
  - 今日 / 今週 / あとで の3列。今日は見積もりの合計が使える時間（6h）に収まる
  - 計測中のタスク 1 つ（フォーカスの小窓用）、今日の完了 2 つ
  - 期限（今日・明日・切れ・先）、優先度 高・低、Markdown 風のメモとリンク
  - 前の業務日までの作業記録とふり返り（日報・週報の画面用）

.EXAMPLE
  ./tools/New-SampleData.ps1 -Launch
  作って、そのデータでアプリを起動する。

.EXAMPLE
  ./tools/New-SampleData.ps1
  $env:HIBI_DESKTOP_CONFIG = "$env:TEMP\hibi-sample\config.json"
  dotnet run --project src/Hibi.Desktop
#>
param(
    [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) 'hibi-sample'),
    [switch]$Launch
)

$ErrorActionPreference = 'Stop'

$OutDir = [IO.Path]::GetFullPath($OutDir)
$dataDir = Join-Path $OutDir 'data'
$reportDir = Join-Path $OutDir 'reports'
New-Item -ItemType Directory -Force $dataDir, $reportDir | Out-Null

$now = Get-Date
# 日の切り替わり（04:00）より前は前の日を今日とみなす
$today = if ($now.Hour -lt 4) { $now.Date.AddDays(-1) } else { $now.Date }

function Format-Time([datetime]$t) { $t.ToString("yyyy-MM-dd'T'HH:mm:sszzz") }
function Format-Day([datetime]$d) { $d.ToString('yyyy-MM-dd') }

# 今日から n 業務日（月〜金）前の日
function Get-WorkDayBefore([int]$n) {
    $d = $today
    while ($n -gt 0) {
        $d = $d.AddDays(-1)
        if ($d.DayOfWeek -notin 'Saturday', 'Sunday') { $n-- }
    }
    $d
}

# その日の hh:mm
function At([datetime]$day, [string]$hhmm) {
    $p = $hhmm.Split(':')
    $day.Date.AddHours([int]$p[0]).AddMinutes([int]$p[1])
}

function Log([datetime]$start, [datetime]$end) {
    [ordered]@{ start = Format-Time $start; end = Format-Time $end }
}

# ---------- まとまり ----------
$goalAuth = [guid]::NewGuid()
$goalReport = [guid]::NewGuid()
$goalStudy = [guid]::NewGuid()
$goals = @(
    [ordered]@{ id = $goalAuth; name = 'ログイン機能'; createdAt = Format-Time (At (Get-WorkDayBefore 8) '09:10') }
    [ordered]@{ id = $goalReport; name = '月次レポート自動化'; createdAt = Format-Time (At (Get-WorkDayBefore 6) '10:00') }
    [ordered]@{ id = $goalStudy; name = '社内勉強会の準備'; createdAt = Format-Time (At (Get-WorkDayBefore 3) '13:30') }
)

# ---------- タスク ----------
$tasks = [System.Collections.Generic.List[object]]::new()
$order = 0

function Add-Task {
    param(
        [string]$Title, [string]$Project, [string]$Activity, [string]$Slot = 'later',
        [int]$Estimate = 0, [guid]$Goal = [guid]::Empty, [string]$Priority = 'normal',
        [object]$Due, [string]$Memo, [datetime]$Created = (At (Get-WorkDayBefore 2) '09:00'),
        [object]$Completed, [object[]]$Logs = @(), [switch]$OnHold
    )
    $t = [ordered]@{
        id        = [guid]::NewGuid()
        title     = $Title
        project   = if ($Project) { $Project } else { $null }
        activity  = if ($Project -and $Activity) { $Activity } else { $null }
        memo      = if ($Memo) { $Memo } else { $null }
        order     = $script:order++
        createdAt = Format-Time $Created
        updatedAt = $null
        onHold    = [bool]$OnHold
        due       = if ($Due) { Format-Day $Due } else { $null }
        priority  = $Priority
        estimateMinutes = if ($Estimate -gt 0) { $Estimate } else { $null }
        goalId    = if ($Goal -ne [guid]::Empty) { $Goal } else { $null }
        slot      = $Slot
        completedAt = if ($Completed) { Format-Time $Completed } else { $null }
        workLogs  = @($Logs)
    }
    $tasks.Add($t)
    $t
}

$d1 = Get-WorkDayBefore 1
$d2 = Get-WorkDayBefore 2
$d3 = Get-WorkDayBefore 3
$d4 = Get-WorkDayBefore 4

# 今日の作業は「今」からさかのぼって置く（何時に実行しても未来の記録にならない）
$runStart = $now.AddMinutes(-25)
$done2End = $now.AddMinutes(-35)
$done2Start = $done2End.AddMinutes(-40)
$done1End = $done2Start.AddMinutes(-10)
$done1Start = $done1End.AddMinutes(-55)

# --- 前の日までに終わったもの（日報・週報の中身） ---
Add-Task -Title 'ログイン画面のワイヤーを描く' -Project 'webapp' -Activity '設計' -Slot 'today' -Estimate 60 -Goal $goalAuth `
    -Created (At $d4 '09:15') -Completed (At $d4 '11:20') `
    -Logs @((Log (At $d4 '10:05') (At $d4 '11:20'))) | Out-Null
Add-Task -Title '認証方式を決める（セッション / JWT）' -Project 'webapp' -Activity '設計' -Slot 'today' -Estimate 90 -Goal $goalAuth `
    -Created (At $d4 '09:20') -Completed (At $d3 '15:40') `
    -Logs @((Log (At $d3 '13:30') (At $d3 '15:40'))) | Out-Null
Add-Task -Title 'ユーザーテーブルのマイグレーション' -Project 'webapp' -Activity '実装' -Slot 'today' -Estimate 60 -Goal $goalAuth `
    -Created (At $d3 '09:00') -Completed (At $d2 '10:50') `
    -Logs @((Log (At $d2 '09:30') (At $d2 '10:50'))) | Out-Null
Add-Task -Title '先月の数字を集める SQL を書く' -Project '経理' -Activity '実装' -Slot 'week' -Estimate 120 -Goal $goalReport `
    -Created (At $d4 '14:00') -Completed (At $d2 '16:30') `
    -Logs @((Log (At $d4 '14:10') (At $d4 '15:30')), (Log (At $d2 '15:20') (At $d2 '16:30'))) | Out-Null
Add-Task -Title '週次定例' -Project 'webapp' -Activity '会議' -Slot 'today' -Estimate 30 `
    -Created (At $d1 '09:00') -Completed (At $d1 '10:30') `
    -Logs @((Log (At $d1 '10:00') (At $d1 '10:30'))) | Out-Null
Add-Task -Title 'パスワードのハッシュ化を入れる' -Project 'webapp' -Activity '実装' -Slot 'today' -Estimate 90 -Goal $goalAuth `
    -Created (At $d2 '11:00') -Completed (At $d1 '15:10') `
    -Logs @((Log (At $d1 '13:20') (At $d1 '15:10'))) | Out-Null

# --- 今日の完了 ---
Add-Task -Title 'ログイン API のテストを書く' -Project 'webapp' -Activity '実装' -Slot 'today' -Estimate 60 -Goal $goalAuth `
    -Created (At $d1 '16:00') -Completed $done1End `
    -Logs @((Log $done1Start $done1End)) | Out-Null
Add-Task -Title 'PR #42 のレビュー' -Project 'webapp' -Activity 'レビュー' -Slot 'today' -Estimate 30 `
    -Created (At $d1 '17:00') -Completed $done2End `
    -Logs @((Log $done2Start $done2End)) | Out-Null

# --- 今日（未完了。見積もり合計 5h） ---
$tRunning = Add-Task -Title 'ログイン失敗時のエラー表示' -Project 'webapp' -Activity '実装' -Slot 'today' -Estimate 90 -Goal $goalAuth `
    -Priority 'high' -Due $today -Created (At $d1 '15:30') `
    -Memo @"
# やること
- [x] メッセージの文言を決める
- [ ] 5 回失敗したらロックする
- [ ] 画面の赤枠を出す

デザイン: https://example.com/design/login
"@ `
    -Logs @([ordered]@{ start = Format-Time $runStart; end = $null })
$tLogout = Add-Task -Title 'ログアウトのボタンを付ける' -Project 'webapp' -Activity '実装' -Slot 'today' -Estimate 30 -Goal $goalAuth `
    -Created (At $d1 '15:35')
$tSlides = Add-Task -Title '勉強会のスライドの骨組み' -Project '社内勉強会' -Activity '資料' -Slot 'today' -Estimate 60 -Goal $goalStudy `
    -Due $today.AddDays(1) -Created (At $d3 '13:40') `
    -Memo @"
> 30 分で「テストを書く習慣」を話す

1. なぜ書くか
2. 最初の 1 本
3. **続けるコツ**
"@
$tMail = Add-Task -Title '請求書の確認と返信' -Project '経理' -Activity '連絡' -Slot 'today' -Estimate 30 `
    -Priority 'high' -Created (At $d1 '17:20')
Add-Task -Title 'グラフの色を決める' -Project '経理' -Activity '設計' -Slot 'today' -Estimate 60 -Goal $goalReport `
    -Created (At $d2 '10:00') | Out-Null
Add-Task -Title '日報を書く' -Slot 'today' -Estimate 15 -Created (At $today '09:00') | Out-Null
Add-Task -Title '依存ライブラリの更新' -Project 'webapp' -Activity '保守' -Slot 'today' -Estimate 15 -Priority 'low' `
    -Created (At $d2 '17:00') | Out-Null

# --- 今週 ---
Add-Task -Title 'パスワード再設定のメール' -Project 'webapp' -Activity '実装' -Slot 'week' -Estimate 120 -Goal $goalAuth `
    -Due $today.AddDays(4) -Created (At $d2 '11:10') | Out-Null
Add-Task -Title 'レポートを PDF で書き出す' -Project '経理' -Activity '実装' -Slot 'week' -Estimate 180 -Goal $goalReport `
    -Created (At $d2 '10:05') `
    -Memo "候補: C:\Users\Public\Documents\report-template.xlsx" | Out-Null
Add-Task -Title 'デモ用のサンプルコードを用意' -Project '社内勉強会' -Activity '資料' -Slot 'week' -Estimate 90 -Goal $goalStudy `
    -Created (At $d3 '13:45') | Out-Null
Add-Task -Title '経費精算' -Slot 'week' -Estimate 15 -Due $d1 -Created (At $d4 '18:00') | Out-Null
Add-Task -Title '1on1 の話すことをまとめる' -Project 'webapp' -Activity '会議' -Slot 'week' -Estimate 30 `
    -Created (At $d1 '12:00') | Out-Null

# --- あとで ---
Add-Task -Title '二段階認証' -Project 'webapp' -Activity '設計' -Slot 'later' -Estimate 240 -Goal $goalAuth `
    -Priority 'low' -Created (At $d4 '09:30') | Out-Null
Add-Task -Title 'レポートを毎月 1 日に自動で送る' -Project '経理' -Activity '実装' -Slot 'later' -Estimate 120 -Goal $goalReport `
    -Created (At $d2 '10:10') | Out-Null
Add-Task -Title '勉強会のアンケートを作る' -Project '社内勉強会' -Activity '資料' -Slot 'later' -Estimate 30 -Goal $goalStudy `
    -Created (At $d3 '13:50') | Out-Null
Add-Task -Title 'CI のキャッシュを見直す' -Project 'webapp' -Activity '保守' -Slot 'later' -Estimate 60 `
    -Created (At $d3 '16:00') | Out-Null
Add-Task -Title '本棚を片付ける' -Slot 'later' -Created (At $d1 '19:00') | Out-Null

# ---------- 業務日ごとの記録 ----------
$days = [ordered]@{}
$days[(Format-Day $d2)] = [ordered]@{
    problem = 'マイグレーションの手順が README になく、調べるのに時間がかかった'
    try = '手順を docs に書いておいた'
    note = $null
    tomorrowTaskIds = @()
}
$days[(Format-Day $d1)] = [ordered]@{
    problem = $null
    try = 'ハッシュ化はライブラリに任せるほうが安全で早い'
    note = '定例で、ログイン機能を今週中に出す方針になった'
    tomorrowTaskIds = @($tRunning.id, $tLogout.id, $tSlides.id, $tMail.id)
}

$data = [ordered]@{
    schemaVersion = 9
    tasks = $tasks
    days = $days
    archivedThrough = $null
    goals = $goals
}

$config = [ordered]@{
    dataDirectory = $dataDir
    reportDirectory = $reportDir
    dayBoundary = '04:00'
    forgottenTimerWarningHours = 8
    staleTaskDays = 14
    archiveAfterDays = 90
    dailyCapacityHours = 6
}

$utf8 = [Text.UTF8Encoding]::new($false)
$configPath = Join-Path $OutDir 'config.json'
[IO.File]::WriteAllText((Join-Path $dataDir 'tasks.json'), ($data | ConvertTo-Json -Depth 10), $utf8)
[IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json), $utf8)

Write-Host "サンプルデータを作りました: $OutDir"
Write-Host "起動するには:"
Write-Host "  `$env:HIBI_DESKTOP_CONFIG = '$configPath'"
Write-Host "  dotnet run --project src/Hibi.Desktop"

if ($Launch) {
    $env:HIBI_DESKTOP_CONFIG = $configPath
    $repo = Split-Path $PSScriptRoot -Parent
    dotnet run --project (Join-Path $repo 'src/Hibi.Desktop')
}
