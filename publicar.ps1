# Gera dist\EzChat.exe: um único arquivo nativo, com o .NET embutido.
# A versão que estava em dist vai para dist\<versão dela>\EzChat.exe.
# Requer o SDK do .NET 10 e o Visual Studio com "Desenvolvimento para desktop com C++".
$ErrorActionPreference = 'Stop'
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"   # vswhere, usado pelo compilador nativo
$dist = "$PSScriptRoot\dist"
$build = "$PSScriptRoot\src\EzChat\obj\publicado"
dotnet publish "$PSScriptRoot\src\EzChat" -c Release -r win-x64 -o $build --nologo
if ($LASTEXITCODE -ne 0) { throw 'A publicação falhou.' }

$new = Get-Item "$build\EzChat.exe"
$current = "$dist\EzChat.exe"
New-Item -ItemType Directory -Force $dist | Out-Null
if (Test-Path $current) {
    $old = [version](Get-Item $current).VersionInfo.FileVersion
    if ($old -ne [version]$new.VersionInfo.FileVersion) {
        $archive = "$dist\$($old.ToString(3))"
        New-Item -ItemType Directory -Force $archive | Out-Null
        Move-Item $current "$archive\EzChat.exe" -Force
    }
}
try { Copy-Item $new.FullName $current -Force }
catch { throw "Não foi possível gravar $current. Se o EzChat estiver aberto, encerre em Sistema > Sair e publique de novo." }
Get-ChildItem $dist -Recurse -Filter *.exe | ForEach-Object {
    '{0}  {1}  {2:n1} MB' -f $_.FullName, $_.VersionInfo.FileVersion, ($_.Length / 1MB)
}
