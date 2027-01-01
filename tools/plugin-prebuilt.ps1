# 플러그인은 게임 DLL 을 참조해서 GitHub 서버에서는 빌드할 수 없다. 게임이 있는 PC 에서 미리 빌드해 저장소에 넣어 둔다.
#   pwsh tools/plugin-prebuilt.ps1          플러그인을 빌드해 BazaarAdvisor.Plugin/prebuilt 에 넣는다(플러그인을 고쳤으면 릴리즈 전에)
#   pwsh tools/plugin-prebuilt.ps1 -Check   넣어 둔 것이 지금 소스로 만든 것인지만 본다(release.yml 이 부른다)
param([switch]$Check)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'BazaarAdvisor.Plugin/prebuilt'

# 소스 해시: 줄바꿈(CRLF/LF)은 PC 마다 달라서 빼고 센다.
$files = @(Get-ChildItem "$root/BazaarAdvisor.Plugin" -File | Where-Object Extension -in '.cs', '.csproj') +
         @(Get-ChildItem "$root/BazaarAdvisor.Main/Lang" -File) + @(Get-Item "$root/Directory.Build.props")
$names = [string[]]$files.FullName
[Array]::Sort($names, [StringComparer]::Ordinal)
$text = ($names | ForEach-Object { (Split-Path $_ -Leaf) + "`n" + [IO.File]::ReadAllText($_).Replace("`r", '') }) -join "`n"
$hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text)))

# 자동 진행은 릴리즈에 넣지 않는다: 넣은 빌드에만 있는 글로 확인한다(dll 안의 글은 UTF-16).
function Assert-NoAutoPlay($dll) {
    $bytes = [IO.File]::ReadAllBytes($dll)
    foreach ($skip in 0, 1) {
        $content = [Text.Encoding]::Unicode.GetString($bytes, $skip, $bytes.Length - $skip)
        if ($content.Contains('run-request.txt') -or $content.Contains('auto-request.txt')) { throw "자동 진행이 들어 있는 플러그인입니다: $dll" }
    }
}

if ($Check) {
    Assert-NoAutoPlay "$out/BazaarAdvisor.Plugin.dll"
    if ((Get-Content "$out/source.sha256" -Raw).Trim() -ne $hash) {
        throw '미리 빌드한 플러그인이 지금 소스와 다릅니다. 게임이 있는 PC 에서 tools/plugin-prebuilt.ps1 을 돌리고 커밋하세요.'
    }
    Write-Host '플러그인: 소스와 일치 · 자동 진행 없음'
    return
}

# DebugType=none: dll 안에 이 PC 의 폴더 경로가 남지 않게.
$tmp = Join-Path ([IO.Path]::GetTempPath()) "bazaar-plugin-$PID"
dotnet build "$root/BazaarAdvisor.Plugin/BazaarAdvisor.Plugin.csproj" -c Release -o $tmp -p:DebugType=none -p:AutoPlay=false --no-incremental -v q
if ($LASTEXITCODE -ne 0) { throw '플러그인 빌드 실패' }
Assert-NoAutoPlay "$tmp/BazaarAdvisor.Plugin.dll"
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item "$tmp/BazaarAdvisor.Plugin.dll" $out -Force
Set-Content "$out/source.sha256" $hash
Remove-Item $tmp -Recurse -Force
Write-Host "플러그인: $out"
