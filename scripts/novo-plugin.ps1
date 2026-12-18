# Cria um plugin novo em plugins/ a partir do modelo.
# Uso: powershell -ExecutionPolicy Bypass -File scripts/novo-plugin.ps1 -Nome MeuPlugin -Titulo "Meu Plugin"
param(
    [Parameter(Mandatory = $true)][string]$Nome,
    [string]$Titulo = $Nome
)
$ErrorActionPreference = 'Stop'

if ($Nome -cnotmatch '^[A-Z][A-Za-z0-9]+$') {
    throw 'Use um nome sem espacos nem acentos, comecando com maiuscula. Exemplo: MeuPlugin'
}
if ($Titulo -match '[<>&"\\{}]') {
    throw 'O titulo nao pode ter os caracteres < > & " \ { }'
}

$raiz = Split-Path -Parent $PSScriptRoot
$origem = Join-Path (Join-Path $raiz 'modelo') 'ModeloPlugin'
$destino = Join-Path (Join-Path $raiz 'plugins') $Nome
if (Test-Path $destino) { throw "Ja existe: $destino" }

$utf8 = New-Object System.Text.UTF8Encoding($false)
$arquivos = Get-ChildItem $origem -Recurse -File |
    Where-Object { $_.FullName.Substring($origem.Length) -notmatch '[\\/](bin|obj)[\\/]' }
foreach ($arquivo in $arquivos) {
    $relativo = $arquivo.FullName.Substring($origem.Length + 1).Replace('ModeloPlugin', $Nome)
    $novo = Join-Path $destino $relativo
    New-Item -ItemType Directory -Force (Split-Path -Parent $novo) | Out-Null
    $texto = [IO.File]::ReadAllText($arquivo.FullName)
    $texto = $texto.Replace('Modelo Plugin', $Titulo).Replace('ModeloPlugin', $Nome).Replace('modeloplugin', $Nome.ToLowerInvariant())
    [IO.File]::WriteAllText($novo, $texto, $utf8)
}
Write-Host "Plugin criado em plugins/$Nome. Comando no jogo: /$($Nome.ToLowerInvariant())"
