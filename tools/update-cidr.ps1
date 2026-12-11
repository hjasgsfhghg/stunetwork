# 校园网网段维护脚本
#
# 用途：
#   1. 校验 config/campus.txt 里的网段是否仍登记在校园网/CERNET 名下（走 APNIC RDAP）
#   2. 从 RIPEstat 拉取 AS4538（CERNET）当前宣告的前缀，生成参考表
#   3. 按内置的已知网段生成 config/campus.txt
#
# 用法（不需要管理员权限，只发 HTTPS 请求）：
#   pwsh -File tools/update-cidr.ps1 -Mode Verify
#   pwsh -File tools/update-cidr.ps1 -Mode FetchCernet
#   pwsh -File tools/update-cidr.ps1 -Mode Write
#   pwsh -File tools/update-cidr.ps1 -Mode All
#
# 退出码：0 正常；1 校验未通过（或数据源返回异常内容）；2 网络/数据源不可用
#
# 注意：RDAP 只登记到 CERNET 这一级（202.192.0.0/13），校内再分配的 /20 查不到校名。
# 所以 IPv4 的校验结论是“仍在 CERNET 分配内”，真正精确到校只能靠网络中心提供的清单。

param(
    [ValidateSet('Verify', 'FetchCernet', 'Write', 'All')]
    [string] $Mode = 'Verify',

    [string] $CampusFile = (Join-Path (Split-Path -Parent $PSScriptRoot) 'config/campus.txt'),
    [string] $CernetFile = (Join-Path (Split-Path -Parent $PSScriptRoot) 'config/cernet.reference.txt'),
    [int] $TimeoutSec = 25
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# 已知的校园网网段（IPv4 为校内再分配，IPv6 为注册局直接登记）
$KnownCampusCidrs = @(
    '202.192.144.0/20'
    '2001:250:3003::/48'
)

function Compare-Address {
    param([byte[]] $Left, [byte[]] $Right)

    if ($Left.Length -ne $Right.Length) { return [Math]::Sign($Left.Length - $Right.Length) }

    for ($i = 0; $i -lt $Left.Length; $i++) {
        if ($Left[$i] -lt $Right[$i]) { return -1 }
        if ($Left[$i] -gt $Right[$i]) { return 1 }
    }

    return 0
}

function Test-AddressInRange {
    param([string] $Address, [string] $Start, [string] $End)

    $target = [System.Net.IPAddress]::Parse($Address).GetAddressBytes()
    $first = [System.Net.IPAddress]::Parse($Start).GetAddressBytes()
    $last = [System.Net.IPAddress]::Parse($End).GetAddressBytes()

    if ((Compare-Address $target $first) -lt 0) { return $false }
    if ((Compare-Address $target $last) -gt 0) { return $false }
    return $true
}

function Test-CidrText {
    param([string] $Text)

    $parts = $Text.Trim() -split '/'
    if ($parts.Count -ne 2) { return $false }

    $address = $null
    if (-not [System.Net.IPAddress]::TryParse($parts[0].Trim(), [ref] $address)) { return $false }
    if ($parts[1].Trim() -notmatch '^\d{1,3}$') { return $false }

    $prefix = [int] $parts[1].Trim()
    return ($prefix -ge 0 -and $prefix -le 128)
}

function Read-CidrFile {
    param([string] $Path)

    if (-not (Test-Path $Path)) { return @() }

    $result = @()
    foreach ($raw in Get-Content -Path $Path -Encoding utf8) {
        $text = $raw
        foreach ($token in '#', '//', ';') {
            $at = $text.IndexOf($token)
            if ($at -ge 0) { $text = $text.Substring(0, $at) }
        }

        $text = $text.Trim()
        if ($text.Length -eq 0) { continue }

        $cidr = ($text -split '\s+')[0]
        $result += $cidr
    }

    return $result
}

function Invoke-RdapLookup {
    param([string] $Address)

    $uri = "https://rdap.apnic.net/ip/$Address"
    return Invoke-RestMethod -Uri $uri -TimeoutSec $TimeoutSec -Headers @{ Accept = 'application/rdap+json' }
}

function Invoke-Verify {
    # 函数返回空数组会被展开成 $null，统一用 @() 包一层
    $cidrs = @(Read-CidrFile -Path $CampusFile)

    if ($cidrs.Count -eq 0) {
        Write-Host "[校验] $CampusFile 不存在或为空，跳过"
        return 0
    }

    Write-Host "[校验] $CampusFile 共 $($cidrs.Count) 条"

    $failed = 0

    foreach ($cidr in $cidrs) {
        Write-Host ""
        Write-Host "[检查] $cidr"

        if (-not (Test-CidrText $cidr)) {
            Write-Host "  格式   : 无法解析为 CIDR"
            $failed++
            continue
        }

        $address = ($cidr -split '/')[0].Trim()

        try {
            $rdap = Invoke-RdapLookup -Address $address
        }
        catch {
            Write-Host "  查询   : 失败（$($_.Exception.Message)）"
            return 2
        }

        $name = [string] $rdap.name
        $start = [string] $rdap.startAddress
        $end = [string] $rdap.endAddress
        $covered = Test-AddressInRange -Address $address -Start $start -End $end

        Write-Host "  登记名 : $name"
        Write-Host "  登记段 : $start - $end"

        if (-not $covered) {
            Write-Host "  结论   : 该地址不在登记段内，检查是否抄错"
            $failed++
            continue
        }

        if ($name -match 'STU') {
            Write-Host "  结论   : 注册局直接登记为校园网段"
        }
        elseif ($name -match 'CERNET') {
            Write-Host "  结论   : 在 CERNET 分配内（校内再分配段，注册局查不到校名）"
        }
        else {
            Write-Host "  结论   : 登记名与预期不符，需人工确认"
            $failed++
        }
    }

    Write-Host ""
    Write-Host "[汇总] 共 $($cidrs.Count) 条，未通过 $failed 条"

    if ($failed -gt 0) { return 1 }
    return 0
}

function Invoke-FetchCernet {
    $uri = 'https://stat.ripe.net/data/announced-prefixes/data.json?resource=AS4538'

    Write-Host "[拉取] AS4538 宣告前缀（RIPEstat）"

    try {
        $data = Invoke-RestMethod -Uri $uri -TimeoutSec 60
    }
    catch {
        Write-Host "  失败: $($_.Exception.Message)"
        return 2
    }

    $prefixes = @($data.data.prefixes | ForEach-Object { [string] $_.prefix } | Sort-Object -Unique)

    if ($prefixes.Count -eq 0) {
        Write-Host "  返回内容为空，数据源可能异常"
        return 2
    }

    $v4 = @($prefixes | Where-Object { $_ -notmatch ':' })
    $v6 = @($prefixes | Where-Object { $_ -match ':' })

    $header = @(
        '# CERNET (AS4538) 当前宣告前缀，由 tools/update-cidr.ps1 生成'
        "# 生成时间: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
        '# 用途: 仅作对照参考，不要直接当作校园网段——CERNET 覆盖全国高校，'
        '#       直接使用会把其他学校的地址误判成校内。'
        "# 数量: IPv4 $($v4.Count) 条，IPv6 $($v6.Count) 条"
    )

    $directory = Split-Path -Parent $CernetFile
    if ($directory -and -not (Test-Path $directory)) { New-Item -ItemType Directory -Path $directory -Force | Out-Null }

    $header + $prefixes | Set-Content -Path $CernetFile -Encoding utf8

    Write-Host "  已写入 $CernetFile"
    Write-Host "  IPv4 $($v4.Count) 条，IPv6 $($v6.Count) 条"
    return 0
}

function Invoke-Write {
    $existing = @(Read-CidrFile -Path $CampusFile)

    if ($existing.Count -gt 0) {
        Write-Host "[生成] $CampusFile 已存在 $($existing.Count) 条，先备份为 $CampusFile.bak"
        Copy-Item -Path $CampusFile -Destination "$CampusFile.bak" -Force
    }

    $directory = Split-Path -Parent $CampusFile
    if ($directory -and -not (Test-Path $directory)) { New-Item -ItemType Directory -Path $directory -Force | Out-Null }

    $lines = @(
        '# 校园网公网段（由 tools/update-cidr.ps1 -Mode Write 生成）'
        '# IPv4 202.192.144.0/20: 归属库标注 STU-CN，范围 202.192.144.0 - 202.192.159.255'
        '# IPv6 2001:250:3003::/48: APNIC RDAP 登记名 STU6-CERNET'
        ''
    ) + $KnownCampusCidrs

    $lines | Set-Content -Path $CampusFile -Encoding utf8

    Write-Host "[生成] 已写入 $CampusFile（$($KnownCampusCidrs.Count) 条）"
    Write-Host "  如需精确到校内其他公网段，请向网络中心索取清单后手工追加"
    return 0
}

$exitCode = 0

switch ($Mode) {
    'Verify' { $exitCode = Invoke-Verify }
    'FetchCernet' { $exitCode = Invoke-FetchCernet }
    'Write' { $exitCode = Invoke-Write }
    'All' {
        $exitCode = Invoke-Verify
        if ($exitCode -eq 0) {
            $fetchCode = Invoke-FetchCernet
            if ($fetchCode -ne 0) { $exitCode = $fetchCode }
        }
    }
}

exit $exitCode
