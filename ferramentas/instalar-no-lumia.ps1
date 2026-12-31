<#
.SYNOPSIS
Instala ou atualiza o CorreioX 0.3.0 no Lumia por USB ou Wi-Fi.

.DESCRIPTION
Usa o WinAppDeployCmd.exe do Windows 10 SDK. Antes, no Lumia:
Configuracoes > Atualizacao e seguranca > Para desenvolvedores >
ative Modo de desenvolvedor e Descoberta de dispositivo.
Deixe a tela desbloqueada durante a instalacao.

USB: nao passe -Ip; o script procura 127.0.0.1 na lista de aparelhos.
Wi-Fi: passe -Ip com o IP do Lumia e -Pin com o codigo de pareamento
mostrado em Para desenvolvedores > Parear. Nao envie o PIN no chat.
Papel: instalar ou atualizar o .appx ja compilado no Lumia por USB
(127.0.0.1) ou Wi-Fi com pareamento.
Entradas: pacote e dependencias ARM em .\saida, WinAppDeployCmd do SDK,
-Ip/-Pin opcionais e -Atualizar para pacote existente.
Saidas: instalacao pelo WinAppDeployCmd e instrucao para abrir o CorreioX no
aparelho.
Invariantes: aparelho precisa estar listado antes de tentar conectar; PIN de
pareamento nunca vai para chat nem log.
Limites: script ASCII puro com CRLF; nao compila, nao configura conta e nao
apaga o espelho local do app.
Falhas: USB/servico IpOverUsbSvc, descoberta desligada, tela bloqueada ou
pacote ja existente param com o proximo passo exato.
#>

param(
    [switch]$Atualizar,
    [string]$Ip = "127.0.0.1",
    [string]$Pin = ""
)

$ErrorActionPreference = "Stop"
$raiz = Split-Path -Parent $PSScriptRoot
$saida = Join-Path $raiz "saida"

if (-not (Test-Path -LiteralPath $saida)) {
    throw "Nao achei a pasta saida. Compile primeiro com .\ferramentas\compilar.ps1."
}

# Ordem: achar o .appx mais recente e as dependencias ARM, localizar o
# WinAppDeployCmd, listar aparelhos e so conectar se o alvo aparecer.
$pacote = Get-ChildItem -LiteralPath $saida -Recurse -Filter "*.appx" |
    Where-Object { $_.FullName -notmatch "\\Dependencies\\" } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if (-not $pacote) {
    throw "Nao achei nenhum .appx em $saida. Compile primeiro."
}

$dependencias = @(Get-ChildItem -LiteralPath $saida -Recurse -Filter "*.appx" |
    Where-Object { $_.FullName -match "\\Dependencies\\ARM\\" } |
    Sort-Object FullName |
    ForEach-Object { $_.FullName })

$candidatos = @(
    (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin\10.0.19041.0\x86\WinAppDeployCmd.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin\x86\WinAppDeployCmd.exe")
)

$ferramenta = $candidatos | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $ferramenta) {
    throw "Nao achei o WinAppDeployCmd.exe. Confira se o Windows 10 SDK 10.0.19041 esta instalado."
}

Write-Host "Pacote: $($pacote.FullName)"
Write-Host "Dependencias ARM: $($dependencias.Count)"
$dependencias | ForEach-Object { Write-Host "  $_" }

if ($Ip -eq "127.0.0.1") {
    $servico = Get-Service -Name "IpOverUsbSvc" -ErrorAction SilentlyContinue
    if ($null -eq $servico) {
        Write-Host "Servico IpOverUsbSvc: nao encontrado neste PC."
    } else {
        Write-Host "Servico IpOverUsbSvc: $($servico.Status)"
        if ($servico.Status -ne "Running") {
            try {
                Start-Service -Name "IpOverUsbSvc" -ErrorAction Stop
                Write-Host "Servico IpOverUsbSvc iniciado."
            } catch {
                Write-Host "Nao consegui iniciar o IpOverUsbSvc: $($_.Exception.Message)"
                Write-Host "Abra o PowerShell como administrador e rode: Start-Service IpOverUsbSvc"
            }
        }
    }
}

Write-Host ""
Write-Host "Aparelhos vistos pelo SDK:"
$preferenciaAnterior = $ErrorActionPreference
$ErrorActionPreference = "Continue"
$listaAparelhos = @(& $ferramenta devices 2>&1 | ForEach-Object { "$_" })
$codigoSaida = $LASTEXITCODE
$ErrorActionPreference = $preferenciaAnterior
$listaAparelhos | ForEach-Object { Write-Host $_ }
if ($codigoSaida -ne 0) {
    throw "O WinAppDeployCmd nao conseguiu listar aparelhos. Confira USB, tela desbloqueada, Modo de desenvolvedor e Descoberta de dispositivo."
}

$textoAparelhos = $listaAparelhos -join "`n"
if ($textoAparelhos -notmatch [regex]::Escape($Ip)) {
    Write-Host ""
    Write-Host "O endereco $Ip nao apareceu na lista de aparelhos."
    if ($Ip -eq "127.0.0.1") {
        Write-Host "Isso significa que o canal IP por USB nao subiu. Confira, nesta ordem:"
        Write-Host "1. Lumia ligado por cabo de dados, tela desbloqueada e acesa."
        Write-Host "2. Modo de desenvolvedor ligado no Lumia."
        Write-Host "3. Descoberta de dispositivo ligada no Lumia."
        Write-Host "4. Troque de porta/cabo USB e rode de novo."
        Write-Host "5. Se o servico IpOverUsbSvc estiver parado, inicie como administrador."
        Write-Host "Alternativa Wi-Fi: mesmo Wi-Fi no PC e no Lumia, depois rode com -Ip IP_DO_LUMIA -Pin CODIGO_DO_PAREAMENTO."
    } else {
        Write-Host "Confira se o Lumia esta no mesmo Wi-Fi, com Descoberta de dispositivo ligada, e se o IP esta certo."
    }
    throw "Instalacao interrompida antes de tentar conectar: aparelho nao listado em $Ip."
}

# install para primeira vez, update com -Atualizar; dependencias ARM vao
# junto e o PIN so entra no comando quando o pareamento e pedido.
$comando = if ($Atualizar) { "update" } else { "install" }
$argumentos = @($comando, "-file", $pacote.FullName, "-ip", $Ip)
if ($Pin) {
    $argumentos += @("-pin", $Pin)
}
if ($dependencias.Count -gt 0) {
    $argumentos += "-dependency"
    $argumentos += $dependencias
}

Write-Host ""
Write-Host "Instalando no Lumia em $Ip ($comando) ..."
$preferenciaAnterior = $ErrorActionPreference
$ErrorActionPreference = "Continue"
$saidaInstalacao = @(& $ferramenta @argumentos 2>&1 | ForEach-Object { "$_" })
$codigoSaida = $LASTEXITCODE
$ErrorActionPreference = $preferenciaAnterior
$saidaInstalacao | ForEach-Object { Write-Host $_ }
if ($codigoSaida -ne 0) {
    $textoInstalacao = $saidaInstalacao -join "`n"
    if ((-not $Atualizar) -and ($textoInstalacao -match "already|ja existe|0x80073CF6|0x80073D02")) {
        Write-Host ""
        Write-Host "O pacote parece ja existir. Rode de novo com -Atualizar:"
        Write-Host "powershell -ExecutionPolicy Bypass -File .\ferramentas\instalar-no-lumia.ps1 -Atualizar"
    }
    if ($textoInstalacao -match "-pin|pin") {
        Write-Host ""
        Write-Host "O aparelho pede pareamento. No Lumia, em Para desenvolvedores, toque em Parear e rode com -Ip $Ip -Pin CODIGO. Nao envie o codigo no chat."
    }
    throw "A instalacao falhou. Envie a mensagem exata que o WinAppDeployCmd mostrou."
}

Write-Host ""
Write-Host "Instalado. Abra 'CorreioX' na lista de aplicativos do Lumia."
