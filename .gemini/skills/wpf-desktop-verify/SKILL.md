---
name: wpf-desktop-verify
description: >-
  Verifies a Windows WPF desktop application without touching production user data.
  Use this skill when the user asks to launch, smoke-test, or visually verify a WPF
  desktop app (such as Hibi.Desktop) after code changes, including automated UI state
  checks and RenderTargetBitmap screenshot inspection inside a sandboxed environment.
---

# WPF Desktop App Verification

Verify a WPF desktop application safely in three stages without modifying production
data or polluting the repository working tree:

1. Build the WPF project offline/without build servers.
2. Smoke-launch the built `.exe` using an isolated temporary config/data directory.
3. Run an in-process STA WPF verification harness in the agent scratch directory to
   assert UI state and capture `RenderTargetBitmap` PNG screenshots for visual inspection.

## Prerequisites & Rules

- **Never touch production data**: Always redirect app config/data paths to a temporary
  folder under the conversation scratch directory (for `Hibi.Desktop`, set
  `HIBI_DESKTOP_CONFIG`).
- **Keep the repository clean**: Put all temporary harnesses, configs, logs, and
  screenshots under the scratch directory (`<appDataDir>/brain/<conversation-id>/scratch/`),
  never inside the project workspace.
- **Avoid build-server hangs in sandboxes**: Pass `--disable-build-servers -p:UseSharedCompilation=false`
  to `dotnet build`.

## Step 1: Build the Target WPF Project

```powershell
dotnet build src\Hibi.Desktop\Hibi.Desktop.csproj --no-restore --disable-build-servers -p:UseSharedCompilation=false -v minimal
```

Confirm `0 Warning(s)` and `0 Error(s)` before continuing.

## Step 2: Smoke-Launch the Executable with Isolated Data

Run [scripts/smoke-launch.ps1](./scripts/smoke-launch.ps1) against the built `.exe`
and a temporary folder in `scratch`:

```powershell
powershell -ExecutionPolicy Bypass -File ".gemini\skills\wpf-desktop-verify\scripts\smoke-launch.ps1" `
  -ExePath "src\Hibi.Desktop\bin\Debug\net10.0-windows\hibi-desktop.exe" `
  -WorkDir "<scratch-dir>\smoke"
```

Verify that the output reports:
- `Exited=False` while waiting for the window
- `Handle` is non-zero and `Title` matches the expected main window title
- `CloseMainWindow=True` and `ExitCode=0`

## Step 3: Run In-Process STA UI Checks & Capture Screenshots

When verifying specific UI behaviors, dialogs, scrollbars, or visual layouts:

1. Create a temporary console project under `<scratch-dir>\VerifyDesktop\` that
   targets `net10.0-windows` with `<UseWPF>true</UseWPF>` and references the built
   target DLLs (`Hibi.Core.dll`, `hibi-desktop.dll`, etc.) via `<HintPath>`.
2. Start from [examples/VerifyHarness.cs](./examples/VerifyHarness.cs) to:
   - Spin up a `Thread` with `ApartmentState.STA`.
   - Create an `Application` (`ShutdownMode.OnExplicitShutdown`) and merge the app's
     theme dictionary (`pack://application:,,,/<AssemblyName>;component/Theme.xaml`).
   - Instantiate windows (using reflection for `internal` constructors/methods when needed),
     pump the WPF `Dispatcher`, assert control state (`IsEnabled`, `Visibility`, `Title`,
     `Text`, `ItemsSource`, etc.), and save PNGs via `RenderTargetBitmap`.
3. Build the scratch harness while pointing `$env:APPDATA` to a scratch subfolder so
   NuGet does not fail reading the user's protected `%APPDATA%\NuGet\NuGet.Config`:

```powershell
$env:APPDATA = "<scratch-dir>\VerifyDesktop\appdata"
dotnet build "<scratch-dir>\VerifyDesktop\VerifyDesktop.csproj" `
  --disable-build-servers -p:UseSharedCompilation=false `
  -p:RestorePackagesPath="<scratch-dir>\VerifyDesktop\pkgs" -v minimal
```

4. Run the built `VerifyDesktop.exe` and verify `Total failures: 0` (exit code `0`).
5. Inspect every generated PNG screenshot using `read_file` to verify typography,
   layout bounds, scrollbars, clipping, and visual polish.

## Step 4: Final Cleanliness Check & Limitations

- Run `git status -s` to ensure no temporary harness or screenshot files leaked into
  the workspace.
- Note in your report any areas that still benefit from manual user verification on
  the live desktop (e.g., Japanese IME composition keys, system-wide hotkeys, drag-and-drop
  from Explorer, or real UNC network shares).
