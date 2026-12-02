[CmdletBinding()]
param(
    [string]$Version,
    [string]$Notes,
    [switch]$BuildOnly,
    [switch]$SkipGit,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

try {
    $utf8NoBom = [Text.UTF8Encoding]::new($false)
    [Console]::InputEncoding = $utf8NoBom
    [Console]::OutputEncoding = $utf8NoBom
} catch {
}

[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
[Net.ServicePointManager]::Expect100Continue = $false

$repoRoot = $PSScriptRoot
$appVersionPath = Join-Path $repoRoot 'AppVersion.cs'
$buildScriptPath = Join-Path $repoRoot 'build-installer.ps1'
$outputDir = Join-Path $repoRoot 'output'
$portableDir = Join-Path $outputDir 'portable'
$setupPath = Join-Path $outputDir 'MusicCueLive-Setup.exe'
$manifestPath = Join-Path $outputDir 'update.json'

function Write-Step([string]$Message) {
    Write-Host ''
    Write-Host "=== $Message ===" -ForegroundColor Cyan
}

function Write-Ok([string]$Message) {
    Write-Host "[OK] $Message" -ForegroundColor Green
}

function Write-Warn([string]$Message) {
    Write-Host "[WARN] $Message" -ForegroundColor Yellow
}

function Invoke-Git {
    param(
        [Parameter(Mandatory = $true)][string[]]$GitArgs,
        [switch]$AllowFailure
    )
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $rawOutput = & git -c core.quotepath=false -C $repoRoot @GitArgs 2>&1
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prevEap
    }
    $lines = @($rawOutput | Where-Object { $null -ne $_ } | ForEach-Object { $_.ToString() })
    if ($code -ne 0 -and !$AllowFailure) {
        $detail = ($lines -join [Environment]::NewLine).Trim()
        throw "git $($GitArgs -join ' ') 执行失败 (退出码 $code): $detail"
    }
    return [pscustomobject]@{
        ExitCode = $code
        Output   = $lines
    }
}

function Get-RepoSlug {
    $res = Invoke-Git -GitArgs @('remote', 'get-url', 'origin') -AllowFailure
    if ($res.ExitCode -eq 0 -and $res.Output.Count -gt 0) {
        $url = $res.Output[0].Trim()
        if ($url -match 'github\.com[:/](?<owner>[^/]+)/(?<repo>[^/.]+?)(?:\.git)?$') {
            return [pscustomobject]@{
                Owner = $Matches['owner']
                Repo  = $Matches['repo']
            }
        }
    }
    return [pscustomobject]@{
        Owner = 'renly-0203'
        Repo  = 'MusicCue-Live'
    }
}

function Get-NextPatchVersion([string]$Current) {
    $parts = $Current.Split('.')
    if ($parts.Length -eq 3) {
        return "$($parts[0]).$($parts[1]).$([int]$parts[2] + 1)"
    }
    return '1.0.1'
}

function ConvertTo-CSharpStringLiteral([string]$Text) {
    $normalized = $Text -replace "`r`n", "`n" -replace "`r", "`n"
    $normalized = $normalized.Replace('\', '\\').Replace('"', '\"').Replace("`n", '\n')
    return $normalized
}

function Get-GitCredentialToken {
    $payload = [Text.Encoding]::ASCII.GetBytes("protocol=https" + [char]10 + "host=github.com" + [char]10 + [char]10)
    foreach ($gitSubArgs in @('credential-manager get', 'credential fill')) {
        $psi = [Diagnostics.ProcessStartInfo]::new()
        $psi.FileName = 'git'
        $psi.Arguments = $gitSubArgs
        $psi.WorkingDirectory = $repoRoot
        $psi.UseShellExecute = $false
        $psi.RedirectStandardInput = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.CreateNoWindow = $true
        $psi.EnvironmentVariables['GCM_INTERACTIVE'] = 'never'
        $psi.EnvironmentVariables['GIT_TERMINAL_PROMPT'] = '0'

        $proc = $null
        try {
            $proc = [Diagnostics.Process]::Start($psi)
            $proc.StandardInput.BaseStream.Write($payload, 0, $payload.Length)
            $proc.StandardInput.BaseStream.Close()
            $stdout = $proc.StandardOutput.ReadToEnd()
            $null = $proc.StandardError.ReadToEnd()
            if (!$proc.WaitForExit(10000)) {
                try { $proc.Kill() } catch {}
                continue
            }
            if ($proc.ExitCode -ne 0) { continue }
            foreach ($line in ($stdout -split "`r?`n")) {
                if ($line -match '^password=(.+)$') {
                    return $Matches[1].Trim()
                }
            }
        } catch {
            continue
        } finally {
            if ($proc) { $proc.Dispose() }
        }
    }
    return $null
}

function Get-GitHubHeaders([string]$Token) {
    return @{
        'Authorization'        = "Bearer $Token"
        'Accept'               = 'application/vnd.github+json'
        'X-GitHub-Api-Version' = '2022-11-28'
        'User-Agent'           = 'MusicCueLive-ReleaseTool'
    }
}

function Get-HttpErrorMessage($ErrorRecord) {
    try {
        $resp = $ErrorRecord.Exception.Response
        if ($resp -and $resp.GetResponseStream) {
            $reader = [IO.StreamReader]::new($resp.GetResponseStream(), [Text.Encoding]::UTF8)
            try {
                $body = $reader.ReadToEnd()
                if ($body) { return "$($ErrorRecord.Exception.Message) | $body" }
            } finally {
                $reader.Dispose()
            }
        }
    } catch {
    }
    return $ErrorRecord.Exception.Message
}

function Test-GitHubToken([string]$Token, [string]$Owner, [string]$Repo) {
    if ([string]::IsNullOrWhiteSpace($Token)) { return $false }
    try {
        $headers = Get-GitHubHeaders $Token
        $repoInfo = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$Owner/$Repo" -Headers $headers -TimeoutSec 20
        return ($null -ne $repoInfo.permissions -and [bool]$repoInfo.permissions.push)
    } catch {
        return $false
    }
}

function Resolve-PublishAuth([string]$Owner, [string]$Repo) {
    $ghCmd = Get-Command gh -ErrorAction SilentlyContinue
    if ($ghCmd) {
        $prevEap = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $null = & gh auth status 2>&1
            $ghCode = $LASTEXITCODE
        } finally {
            $ErrorActionPreference = $prevEap
        }
        if ($ghCode -eq 0) {
            return [pscustomobject]@{ Mode = 'gh'; Token = $null; Source = 'GitHub CLI (gh)' }
        }
    }

    foreach ($envName in @('GITHUB_TOKEN', 'GH_TOKEN')) {
        $candidate = [Environment]::GetEnvironmentVariable($envName)
        if (![string]::IsNullOrWhiteSpace($candidate)) {
            if (Test-GitHubToken -Token $candidate -Owner $Owner -Repo $Repo) {
                return [pscustomobject]@{ Mode = 'api'; Token = $candidate; Source = "环境变量 $envName" }
            }
        }
    }

    $gcmToken = Get-GitCredentialToken
    if (![string]::IsNullOrWhiteSpace($gcmToken)) {
        if (Test-GitHubToken -Token $gcmToken -Owner $Owner -Repo $Repo) {
            return [pscustomobject]@{ Mode = 'api'; Token = $gcmToken; Source = 'Git Credential Manager' }
        }
    }

    return [pscustomobject]@{ Mode = 'none'; Token = $null; Source = $null }
}

function Invoke-GitHubJson {
    param(
        [Parameter(Mandatory = $true)][string]$Method,
        [Parameter(Mandatory = $true)][string]$Uri,
        [Parameter(Mandatory = $true)][hashtable]$Headers,
        [Parameter(Mandatory = $true)]$BodyObject
    )
    $json = $BodyObject | ConvertTo-Json -Depth 6
    $bytes = [Text.Encoding]::UTF8.GetBytes($json)
    return Invoke-RestMethod -Method $Method -Uri $Uri -Headers $Headers -Body $bytes -ContentType 'application/json; charset=utf-8' -TimeoutSec 60
}

function Publish-GitHubReleaseApi {
    param(
        [string]$Token,
        [string]$Owner,
        [string]$Repo,
        [string]$TagName,
        [string]$BranchName,
        [string]$ReleaseTitle,
        [string]$ReleaseNotes,
        [string[]]$AssetPaths
    )
    $headers = Get-GitHubHeaders $Token
    $release = $null

    try {
        $release = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$Owner/$Repo/releases/tags/$TagName" -Headers $headers -TimeoutSec 30
        Write-Warn "GitHub 上已存在 $TagName 对应的 Release，将更新其说明并重新上传附件。"
        $release = Invoke-GitHubJson -Method 'Patch' -Uri "https://api.github.com/repos/$Owner/$Repo/releases/$($release.id)" -Headers $headers -BodyObject @{
            name        = $ReleaseTitle
            body        = $ReleaseNotes
            draft       = $false
            prerelease  = $false
            make_latest = 'true'
        }
    } catch {
        $statusCode = $null
        try { $statusCode = [int]$_.Exception.Response.StatusCode } catch {}
        if ($statusCode -ne 404) {
            throw "查询 GitHub Release 失败: $(Get-HttpErrorMessage $_)"
        }
        $release = Invoke-GitHubJson -Method 'Post' -Uri "https://api.github.com/repos/$Owner/$Repo/releases" -Headers $headers -BodyObject @{
            tag_name         = $TagName
            target_commitish = $BranchName
            name             = $ReleaseTitle
            body             = $ReleaseNotes
            draft            = $false
            prerelease       = $false
            make_latest      = 'true'
        }
    }

    $existingAssets = @()
    if ($release.assets) { $existingAssets = @($release.assets) }

    foreach ($assetPath in $AssetPaths) {
        $fileName = [IO.Path]::GetFileName($assetPath)
        foreach ($oldAsset in @($existingAssets | Where-Object { $_.name -eq $fileName })) {
            Write-Host "  清理旧附件: $fileName ..."
            Invoke-RestMethod -Method Delete -Uri "https://api.github.com/repos/$Owner/$Repo/releases/assets/$($oldAsset.id)" -Headers $headers -TimeoutSec 30 | Out-Null
        }

        $contentType = if ($fileName.EndsWith('.json', [StringComparison]::OrdinalIgnoreCase)) { 'application/json' } else { 'application/octet-stream' }
        $uploadUri = "https://uploads.github.com/repos/$Owner/$Repo/releases/$($release.id)/assets?name=$([Uri]::EscapeDataString($fileName))"
        Write-Host "  正在上传附件: $fileName ..."
        $null = Invoke-RestMethod -Method Post -Uri $uploadUri -Headers $headers -InFile $assetPath -ContentType $contentType -TimeoutSec 300
        Write-Ok "已上传 $fileName"
    }

    return $release.html_url
}

# --- Main ---
Write-Host '==================================================' -ForegroundColor Cyan
Write-Host '  MusicCue Live 一键打包与自动发布新版工具' -ForegroundColor Cyan
Write-Host '==================================================' -ForegroundColor Cyan

if (!(Test-Path -LiteralPath $appVersionPath -PathType Leaf)) {
    throw "未找到 AppVersion.cs: $appVersionPath"
}
if (!(Test-Path -LiteralPath $buildScriptPath -PathType Leaf)) {
    throw "未找到 build-installer.ps1: $buildScriptPath"
}
if (!(Get-Command git -ErrorAction SilentlyContinue)) {
    throw '未找到 git 命令，请确认 Git 已安装并加入 PATH。'
}

$null = Invoke-Git -GitArgs @('rev-parse', '--is-inside-work-tree')
$branchRes = Invoke-Git -GitArgs @('rev-parse', '--abbrev-ref', 'HEAD')
$branchName = if ($branchRes.Output.Count -gt 0) { $branchRes.Output[0].Trim() } else { '' }
if ([string]::IsNullOrWhiteSpace($branchName) -or $branchName -eq 'HEAD') {
    throw '当前处于游离 HEAD 状态，请先切换到 main 分支后再发布。'
}
$slug = Get-RepoSlug

$originalAppVersion = [IO.File]::ReadAllText($appVersionPath)
$displayMatch = [regex]::Match($originalAppVersion, '(?m)(?<=const string Display = ")[0-9.]+(?=";)')
$notesMatch = [regex]::Match($originalAppVersion, '(?m)(?<=const string DefaultNotes = ")(?:\\.|[^"\\\r\n])+(?=";)')
if (!$displayMatch.Success -or !$notesMatch.Success) {
    throw '无法解析 AppVersion.cs 中的 Display 或 DefaultNotes 常量。'
}

$currentVersion = $displayMatch.Value
$suggestedVersion = Get-NextPatchVersion $currentVersion

Write-Host "仓库目录: $repoRoot"
Write-Host "输出目录: $outputDir"
Write-Host "GitHub 仓库: $($slug.Owner)/$($slug.Repo) (当前分支: $branchName)"
Write-Host "当前版本: v$currentVersion"

$gitStatusLines = @((Invoke-Git -GitArgs @('status', '--short')).Output | Where-Object { ![string]::IsNullOrWhiteSpace($_) })
if ($gitStatusLines.Count -gt 0) {
    Write-Host ''
    Write-Host '检测到以下本地变更（将随新版一并提交）:' -ForegroundColor Yellow
    foreach ($line in $gitStatusLines) { Write-Host "  $line" }
} else {
    Write-Host '工作区当前无未提交修改。'
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    Write-Host ''
    $inputVer = Read-Host "请输入要发布的新版本号 (当前 $currentVersion，直接回车使用 $suggestedVersion)"
    $Version = if ([string]::IsNullOrWhiteSpace($inputVer)) { $suggestedVersion } else { $inputVer.Trim() }
}
$Version = $Version.Trim().TrimStart('v', 'V')

if ($Version -notmatch '\A(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\z' -or
    @($Version.Split('.') | Where-Object { [int]$_ -gt 65534 }).Count -gt 0) {
    throw "版本号格式无效: '$Version'。请使用类似 1.0.1 的三段版本号（每段 0~65534）。"
}

$tagName = "v$Version"

if (!$BuildOnly -and !$SkipGit) {
    $localTag = @((Invoke-Git -GitArgs @('tag', '-l', $tagName)).Output | Where-Object { $_ -eq $tagName })
    if ($localTag.Count -gt 0) {
        throw "本地已存在标签 $tagName。请使用更高的版本号；若上次已推送标签仅需补传 Release，请加参数 -SkipGit。"
    }
    if (!$DryRun) {
        $remoteCheck = Invoke-Git -GitArgs @('ls-remote', '--tags', 'origin', "refs/tags/$tagName") -AllowFailure
        $remoteMatches = @($remoteCheck.Output | Where-Object { ![string]::IsNullOrWhiteSpace($_) })
        if ($remoteCheck.ExitCode -eq 0 -and $remoteMatches.Count -gt 0) {
            throw "GitHub 远端已存在标签 $tagName。请使用更高的版本号；若需补传 Release，请加参数 -SkipGit。"
        }
    }
}

if (!$PSBoundParameters.ContainsKey('Notes')) {
    $defaultReleaseNotes = "MusicCue Live $tagName 更新与体验优化。"
    $inputNotes = Read-Host "请输入更新说明 (直接回车使用默认说明)"
    $Notes = if ([string]::IsNullOrWhiteSpace($inputNotes)) { $defaultReleaseNotes } else { $inputNotes.Trim() }
} elseif ([string]::IsNullOrWhiteSpace($Notes)) {
    $Notes = "MusicCue Live $tagName 更新与体验优化。"
}

Write-Host ''
Write-Host '准备执行方案:' -ForegroundColor White
Write-Host "  目标版本: $tagName"
Write-Host "  更新说明: $Notes"
Write-Host "  模式:     $(if ($DryRun) { '预演 (-DryRun，不改文件不发布)' } elseif ($BuildOnly) { '仅本地编译打包 (-BuildOnly)' } elseif ($SkipGit) { '编译并仅发布 GitHub Release (-SkipGit)' } else { '完整自动流程（更新版本 -> 编译打包 -> Git提交推送 -> 发布 GitHub Release）' })"

$auth = $null
if (!$BuildOnly -and !$DryRun) {
    Write-Step '1/5 检查 GitHub 发布凭证'
    $auth = Resolve-PublishAuth -Owner $slug.Owner -Repo $slug.Repo
    if ($auth.Mode -eq 'gh') {
        Write-Ok '已检测到可用的 GitHub CLI (gh) 登录状态。'
    } elseif ($auth.Mode -eq 'api') {
        Write-Ok "已通过 $($auth.Source) 验证 GitHub API 推送权限（无需额外输入密码）。"
    } else {
        Write-Warn '未自动获取到具备 Release 权限的 GitHub Token。'
        Write-Host '你可以输入一个 GitHub Personal Access Token（需 repo 权限），或直接按回车：稍后会自动推送代码并打开网页供你拖拽上传。'
        $securePat = Read-Host '请输入 GitHub Token (隐藏输入，直接回车跳过)' -AsSecureString
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePat)
        try {
            $plainPat = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
        } finally {
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
        }
        if (![string]::IsNullOrWhiteSpace($plainPat)) {
            if (Test-GitHubToken -Token $plainPat.Trim() -Owner $slug.Owner -Repo $slug.Repo) {
                $auth = [pscustomobject]@{ Mode = 'api'; Token = $plainPat.Trim(); Source = '手动输入 Token' }
                Write-Ok 'Token 权限验证通过！'
            } else {
                Write-Warn '输入的 Token 无效或缺少该仓库权限，将在推送后回退为打开 GitHub 发布页。'
            }
        }
    }
}

if ($DryRun) {
    Write-Step 'DryRun 预演检查'
    $dryAuth = Resolve-PublishAuth -Owner $slug.Owner -Repo $slug.Repo
    if ($dryAuth.Mode -eq 'gh') {
        Write-Ok 'GitHub 发布凭证就绪: GitHub CLI (gh)'
    } elseif ($dryAuth.Mode -eq 'api') {
        Write-Ok "GitHub 发布凭证就绪: $($dryAuth.Source)（全自动创建 Release 并上传附件）"
    } else {
        Write-Warn '当前环境未检测到可用 GitHub API 凭证（实际发布时可输入 Token 或回退到网页上传）。'
    }
    Write-Ok "版本号 ($Version)、更新说明、Git 分支 ($branchName) 与脚本路径均正常。未修改任何文件。"
    exit 0
}

Write-Step '2/5 更新 AppVersion.cs 并编译打包到 output\'
$escapedNotes = ConvertTo-CSharpStringLiteral $Notes
$updatedAppVersion = [regex]::Replace($originalAppVersion, '(?m)(?<=const string Display = ")[0-9.]+(?=";)', [Text.RegularExpressions.MatchEvaluator]{ param($m) $Version }, 1)
$updatedAppVersion = [regex]::Replace($updatedAppVersion, '(?m)(?<=const string DefaultNotes = ")(?:\\.|[^"\\\r\n])+(?=";)', [Text.RegularExpressions.MatchEvaluator]{ param($m) $escapedNotes }, 1)

$utf8NoBomFile = [Text.UTF8Encoding]::new($false)
$appVersionModified = ($updatedAppVersion -ne $originalAppVersion)
if ($appVersionModified) {
    [IO.File]::WriteAllText($appVersionPath, $updatedAppVersion, $utf8NoBomFile)
}

try {
    $null = & $buildScriptPath -Version $Version -Notes $Notes
} catch {
    if ($appVersionModified) {
        [IO.File]::WriteAllText($appVersionPath, $originalAppVersion, $utf8NoBomFile)
        Write-Warn '编译失败，已自动回滚 AppVersion.cs。'
    }
    throw
}

if (!(Test-Path -LiteralPath $setupPath -PathType Leaf) -or !(Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "未找到预期的编译输出文件: $setupPath 或 $manifestPath"
}

$manifestObj = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$actualHash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash.ToLowerInvariant()
$actualSize = (Get-Item -LiteralPath $setupPath).Length
if ($manifestObj.version -ne $Version -or $manifestObj.sha256 -ne $actualHash -or [int64]$manifestObj.sizeBytes -ne $actualSize) {
    throw 'update.json 校验信息与 MusicCueLive-Setup.exe 不一致，已中止发布。'
}

Write-Ok "便携版输出: $portableDir"
Write-Ok "安装包输出: $setupPath ($actualSize 字节)"
Write-Ok "更新清单:   $manifestPath (SHA-256: $actualHash)"

if ($BuildOnly) {
    Write-Host ''
    Write-Ok "仅编译打包模式完成！所有输出物已位于 $outputDir"
    exit 0
}

if (!$SkipGit) {
    Write-Step "3/5 提交代码并推送标签 $tagName 到 GitHub"
    $null = Invoke-Git -GitArgs @('add', '-A')
    $diffCheck = Invoke-Git -GitArgs @('diff', '--cached', '--quiet') -AllowFailure
    if ($diffCheck.ExitCode -ne 0) {
        $null = Invoke-Git -GitArgs @('commit', '-m', "Release $tagName")
        Write-Ok "已创建提交: Release $tagName"
    } else {
        Write-Host '没有需要新提交的源码改动，将直接基于当前提交打标签。'
    }
    $null = Invoke-Git -GitArgs @('tag', '-a', $tagName, '-m', "MusicCue Live $tagName")
    Write-Ok "已创建标签: $tagName"

    Write-Host "  正在推送分支 $branchName ..."
    $null = Invoke-Git -GitArgs @('push', 'origin', $branchName)
    Write-Host "  正在推送标签 $tagName ..."
    $null = Invoke-Git -GitArgs @('push', 'origin', $tagName)
    Write-Ok "已推送 $branchName 与标签 $tagName 到 origin。"
} else {
    Write-Step '3/5 跳过 Git 提交与推送 (-SkipGit)'
}

Write-Step "4/5 发布 GitHub 正式 Release ($tagName)"
$releaseTitle = "MusicCue Live $tagName"
$releaseUrl = "https://github.com/$($slug.Owner)/$($slug.Repo)/releases/tag/$tagName"
$publishedOnline = $false

if ($auth.Mode -eq 'gh') {
    & gh release create $tagName $setupPath $manifestPath --title $releaseTitle --notes $Notes --latest
    if ($LASTEXITCODE -ne 0) {
        throw "gh release create 执行失败 (退出码 $LASTEXITCODE)"
    }
    $publishedOnline = $true
    Write-Ok "已通过 gh CLI 发布正式版: $releaseUrl"
} elseif ($auth.Mode -eq 'api') {
    $releaseUrl = Publish-GitHubReleaseApi -Token $auth.Token -Owner $slug.Owner -Repo $slug.Repo -TagName $tagName -BranchName $branchName -ReleaseTitle $releaseTitle -ReleaseNotes $Notes -AssetPaths @($setupPath, $manifestPath)
    $publishedOnline = $true
    Write-Ok "已通过 GitHub API 发布正式版并设为 Latest: $releaseUrl"
} else {
    $newReleaseUrl = "https://github.com/$($slug.Owner)/$($slug.Repo)/releases/new?tag=$([Uri]::EscapeDataString($tagName))&title=$([Uri]::EscapeDataString($releaseTitle))"
    Write-Warn '由于未提供 API Token，已自动打开 GitHub 发布页面和本地 output 文件夹。'
    Write-Host '请在网页中将以下两个文件拖入附件区并点击 Publish release（勾选 Set as the latest release）:' -ForegroundColor Yellow
    Write-Host "  1. $setupPath"
    Write-Host "  2. $manifestPath"
    try { Start-Process $newReleaseUrl } catch {}
    try { Start-Process explorer.exe -ArgumentList "`"$outputDir`"" } catch {}
}

if ($publishedOnline) {
    Write-Step '5/5 验证线上自动更新清单 (releases/latest/download/update.json)'
    $latestManifestUrl = "https://github.com/$($slug.Owner)/$($slug.Repo)/releases/latest/download/update.json"
    $verified = $false
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        try {
            $liveJson = Invoke-RestMethod -Method Get -Uri $latestManifestUrl -Headers @{ 'User-Agent' = 'MusicCueLive-ReleaseTool' } -TimeoutSec 20
            if ($liveJson.version -eq $Version -and $liveJson.sha256 -eq $actualHash) {
                $verified = $true
                break
            }
            Write-Host "  等待 GitHub 刷新 Latest 指向 ($attempt/4)..."
        } catch {
            Write-Host "  等待 GitHub 发布生效 ($attempt/4)..."
        }
        Start-Sleep -Seconds 2
    }
    if ($verified) {
        Write-Ok "线上自动更新已生效！旧版用户在软件内点击「设置 -> 检查更新」即可自动检测到 $tagName。"
    } else {
        Write-Warn "Release 已创建，但 GitHub CDN 刷新略有延迟。稍等几秒后可访问: $latestManifestUrl"
    }
}

Write-Host ''
Write-Host '==================================================' -ForegroundColor Green
Write-Host "  发布流程完成: MusicCue Live $tagName" -ForegroundColor Green
Write-Host "  Release 地址: $releaseUrl" -ForegroundColor Green
Write-Host "  安装包路径:   $setupPath" -ForegroundColor Green
Write-Host '==================================================' -ForegroundColor Green
