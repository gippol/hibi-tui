param(
    [Parameter(Mandatory = $true)]
    [string]$ExePath,

    [Parameter(Mandatory = $true)]
    [string]$WorkDir,

    [string]$ConfigEnvVar = "HIBI_DESKTOP_CONFIG",

    [int]$StartupTimeoutSeconds = 5
)

$ErrorActionPreference = "Stop"

$resolvedExe = (Resolve-Path $ExePath).Path
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
$reportsDir = Join-Path $WorkDir "reports"
$configPath = Join-Path $WorkDir "config.json"

$configJson = @{
    dataDirectory   = $WorkDir
    reportDirectory = $reportsDir
} | ConvertTo-Json
Set-Content -Path $configPath -Value $configJson -Encoding UTF8

$prevValue = [Environment]::GetEnvironmentVariable($ConfigEnvVar, "Process")
[Environment]::SetEnvironmentVariable($ConfigEnvVar, $configPath, "Process")

try {
    $proc = Start-Process -FilePath $resolvedExe -PassThru
    $deadline = (Get-Date).AddSeconds($StartupTimeoutSeconds)
    while ((Get-Date) -lt $deadline -and -not $proc.HasExited -and $proc.MainWindowHandle -eq 0) {
        Start-Sleep -Milliseconds 100
        $proc.Refresh()
    }

    Write-Output "Exited=$($proc.HasExited) Handle=$($proc.MainWindowHandle) Title=$($proc.MainWindowTitle)"

    if ($proc.HasExited) {
        Write-Error "Application exited prematurely with code $($proc.ExitCode)."
        exit 1
    }
    if ($proc.MainWindowHandle -eq 0) {
        $proc.Kill()
        Write-Error "Main window did not appear within $StartupTimeoutSeconds seconds."
        exit 1
    }

    $closed = $proc.CloseMainWindow()
    $exited = $proc.WaitForExit(3000)
    if (-not $exited) {
        $proc.Kill()
        Write-Error "Application did not exit cleanly after CloseMainWindow."
        exit 1
    }

    Write-Output "CloseMainWindow=$closed ExitCode=$($proc.ExitCode)"
    if ($proc.ExitCode -ne 0) {
        exit $proc.ExitCode
    }
}
finally {
    [Environment]::SetEnvironmentVariable($ConfigEnvVar, $prevValue, "Process")
}
