# 任务①真机验证脚本：以管理员运行，采集 10 秒真实流量，并与 Windows 网卡计数做量级对照。
# 用法（管理员 PowerShell）：
#   pwsh -NoProfile -ExecutionPolicy Bypass -File tools\verify-capture.ps1
# 结果同时写进 %TEMP%\stunetwork-capture-verify.log

$ErrorActionPreference = 'Continue'

# 让 PowerShell 用 UTF-8 解码子进程输出，否则中文会变乱码
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$repo = Split-Path -Parent $PSScriptRoot
$log = Join-Path $env:TEMP 'stunetwork-capture-verify.log'

function Write-Log([string] $text) {
    $text | Out-File -FilePath $log -Append -Encoding utf8
}

"=== StuNetwork 任务①真机验证 ===" | Out-File -FilePath $log -Encoding utf8
Write-Log ("时间: " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$isAdmin = [Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
Write-Log ("用户: " + $identity.Name)
Write-Log ("管理员: " + $isAdmin)

if (-not $isAdmin) {
    Write-Log '不是管理员权限，无法采集 ETW。请在“以管理员身份运行”的 PowerShell 里重跑。'
    Write-Log '=== DONE ==='
    exit 3
}

Set-Location $repo
Write-Log ("工作目录: " + (Get-Location).Path)
Write-Log ("dotnet : " + (dotnet --version))

# 采集前的网卡累计字节，用来和采集结果做量级对照
$before = @{}
foreach ($nic in Get-NetAdapterStatistics) {
    $before[$nic.Name] = [long]$nic.ReceivedBytes + [long]$nic.SentBytes
}

Write-Log ''
Write-Log '--- 开始采集（10 秒） ---'

$captureOutput = & dotnet run --project tools\StuNetwork.Smoke -- --seconds 10 --probe-mb 5 2>&1
$captureExitCode = $LASTEXITCODE
$captureOutput | ForEach-Object { Write-Log ([string]$_) }
Write-Log ("采集退出码: " + $captureExitCode)

# 采集后的网卡累计字节
$after = @{}
foreach ($nic in Get-NetAdapterStatistics) {
    $after[$nic.Name] = [long]$nic.ReceivedBytes + [long]$nic.SentBytes
}

Write-Log ''
Write-Log '--- 网卡计数对照（同一 10 秒窗口，仅供参考：含协议头、可能含非本程序流量） ---'
foreach ($name in $before.Keys) {
    if (-not $after.ContainsKey($name)) { continue }
    $delta = $after[$name] - $before[$name]
    if ($delta -ne 0) {
        Write-Log ("  {0,-42} {1,14:N0} 字节" -f $name, $delta)
    }
}

Write-Log ''
Write-Log '=== DONE ==='
exit $captureExitCode
