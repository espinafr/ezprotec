# Gera dist\EzChat.exe: um único arquivo nativo, com o .NET embutido.
# Requer o SDK do .NET 10 e o Visual Studio com "Desenvolvimento para desktop com C++".
$ErrorActionPreference = 'Stop'
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"   # vswhere, usado pelo compilador nativo
dotnet publish "$PSScriptRoot\src\EzChat" -c Release -r win-x64 -o "$PSScriptRoot\dist" --nologo
if ($LASTEXITCODE -ne 0) { throw 'A publicação falhou.' }
Remove-Item "$PSScriptRoot\dist\*.pdb" -ErrorAction SilentlyContinue
Get-ChildItem "$PSScriptRoot\dist" | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
