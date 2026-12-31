# Builds installer\out\BoltSetup.exe: Bolt, its own Python, and the voice models. Made for GitHub's Windows PCs (installer.yml).
# Needs: the .NET 10 SDK, Python 3.12 as "python", Inno Setup 6, Visual Studio (for Microsoft's C++ runtime files).
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot; $stage = "$PSScriptRoot\stage"; $py = "$stage\agent\python"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $py | Out-Null

"== Bolt"
dotnet publish "$root\src\Bolt.Shell" -c Release -r win-x64 --self-contained -o $stage -p:DebugType=none
Copy-Item "$root\LICENSE", "$root\THIRD_PARTY_NOTICES.md" $stage

"== The voice agent"
$skip = '^agent/(tests/|make_|record_voice|test_wake|train_)'
Push-Location $root
git ls-files agent | Where-Object { $_ -notmatch $skip -and $_ -notlike 'agent/models/*' } | ForEach-Object { Copy-Item $_ "$stage\agent\" }
$env:BOLT_TEST_MEMORY_GB = '8'          # leaves the big second speech model out; the installer fetches it on roomy PCs
python -m pip install -q huggingface_hub==2.6.0
python agent/setup_models.py
Pop-Location
Copy-Item "$root\agent\models" "$stage\agent\models" -Recurse
Get-ChildItem "$stage\agent\models" -Recurse -Force -Directory -Filter .cache | Remove-Item -Recurse -Force
if (Test-Path "$stage\agent\models\parakeet") { Remove-Item "$stage\agent\models\parakeet" -Recurse -Force }

"== Its own Python"
$v = '3.12.10'
$zip = "$env:TEMP\python-embed.zip"
Invoke-WebRequest "https://www.python.org/ftp/python/$v/python-$v-embed-amd64.zip" -OutFile $zip
if ((Get-FileHash $zip).Hash -ne '4ACBED6DD1C744B0376E3B1CF57CE906F9DC9E95E68824584C8099A63025A3C3') { throw 'python.org sent a different file than last time' }
Expand-Archive $zip $py
Set-Content "$py\python312._pth" "python312.zip`n.`nLib\site-packages`nimport site"
python -m pip install -q --prefer-binary --target "$py\Lib\site-packages" -r "$root\agent\requirements.txt"
$sp = "$py\Lib\site-packages"
if (Test-Path "$sp\bin") { Remove-Item "$sp\bin" -Recurse -Force }
Get-ChildItem $sp -Recurse -Directory | Where-Object Name -in 'tests', '__pycache__' | Sort-Object { $_.FullName.Length } -Descending | Remove-Item -Recurse -Force

"== Microsoft's C++ runtime, which a new PC may not have"
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath
$crt = Get-ChildItem "$vs\VC\Redist\MSVC\*\x64\Microsoft.VC*.CRT" -Directory | Sort-Object FullName | Select-Object -Last 1
Copy-Item "$($crt.FullName)\*.dll" $py -Force
'msvcp140', 'vcruntime140', 'vcruntime140_1' | ForEach-Object { Copy-Item "$($crt.FullName)\$_.dll" $stage -Force }      # for datachannel.dll, the direct connection to a phone

"== Sizes"
Get-ChildItem $stage, "$stage\agent", "$stage\agent\models" -Directory | ForEach-Object {
    '{0,7:n0} MB  {1}' -f ((Get-ChildItem $_ -Recurse -File -Force | Measure-Object Length -Sum).Sum / 1MB), $_.FullName.Substring($stage.Length) }

"== The installer"
$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$version = ([xml](Get-Content "$root\src\Bolt.Shell\Bolt.Shell.csproj")).SelectSingleNode('//Version').InnerText
& $iscc /Qp "/DVersion=$version" "$PSScriptRoot\Bolt.iss"
'BoltSetup.exe: {0:n0} MB' -f ((Get-Item "$PSScriptRoot\out\BoltSetup.exe").Length / 1MB)
