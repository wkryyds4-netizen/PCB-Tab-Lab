[CmdletBinding()]
param([string]$Dotnet="dotnet", [switch]$Portable)
$ErrorActionPreference = "Stop"
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $env:DOTNET_CLI_HOME = Join-Path $PWD ".local"
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
    $env:DOTNET_NOLOGO = "1"
    $env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = "1"
    function Invoke-RouterDotnet {
        & $Dotnet @args
        if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $args" }
    }
    Invoke-RouterDotnet build VisionRouter.sln -c Release '-m:1' '-p:UseSharedCompilation=false'
    Invoke-RouterDotnet tests/Router.Tests/bin/Release/net8.0/Router.Tests.dll
    Invoke-RouterDotnet tests/Journal.Tests/bin/Release/net8.0/Journal.Tests.dll
    if ($Portable) {
        $dest = (New-Item -ItemType Directory -Force 'dist/VisionRouter-0.4-win-x64').FullName
        Invoke-RouterDotnet publish src/Router.Desktop/Router.Desktop.csproj -c Release -o $dest --no-restore '-m:1' '-p:UseSharedCompilation=false' '-p:DebugType=None' '-p:DebugSymbols=false'
        $root=Split-Path (Get-Command $Dotnet).Source
        $fx = Get-ChildItem (Join-Path $root 'shared/Microsoft.WindowsDesktop.App') -Directory |
            Where-Object { $_.Name -match '^8\.0\.\d+$' -and (Test-Path (Join-Path $root "shared/Microsoft.NETCore.App/$($_.Name)")) } |
            Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
        if (!$fx) {throw "Use x64 .NET 8 SDK with Desktop Runtime and Core Runtime."}
        foreach($framework in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App'){
            $runtime=(New-Item -ItemType Directory -Force (Join-Path $dest "shared/$framework/$fx")).FullName
            Get-ChildItem -LiteralPath (Join-Path $root "shared/$framework/$fx") | Copy-Item -Destination $runtime -Recurse -Force
        }
        Copy-Item -LiteralPath (Join-Path $root "host/fxr/$fx/hostfxr.dll") -Destination $dest -Force
        foreach($file in 'LICENSE.txt','ThirdPartyNotices.txt'){
            Copy-Item -LiteralPath (Join-Path $root $file) -Destination $dest -Force
        }
        if(Test-Path '使用说明.txt'){Copy-Item -LiteralPath '使用说明.txt' -Destination $dest -Force}
        $support = (New-Item -ItemType Directory -Force (Join-Path $dest '对接说明')).FullName
        Get-ChildItem docs -File -Filter '*-0.4.md' | Copy-Item -Destination $support -Force
        Copy-Item -LiteralPath 'docs/运动板卡接入.md','docs/平台扩展与相机接口.md' -Destination $support -Force
        if(Test-Path 'dist/verification-0.4/01-ready.png'){
            $figures = (New-Item -ItemType Directory -Force (Join-Path $dest 'guide')).FullName
            $html = Get-Content -Raw -Encoding UTF8 'docs/操作图解-0.4.html'
            foreach($match in [regex]::Matches($html, 'src="\.\./dist/verification-0\.4/([\w-]+\.png)"')){
                Copy-Item -LiteralPath (Join-Path 'dist/verification-0.4' $match.Groups[1].Value) -Destination $figures -Force
            }
            $html.Replace('../dist/verification-0.4/','guide/') | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $dest '操作图解.html')
        }
        Write-Output "Portable x64 build with local runtime $fx in $dest"
    }
} finally { Pop-Location }
