<#
.SYNOPSIS
Compila o CorreioX 0.2.7 para o Lumia 532 (Windows 10 Mobile 14393, ARM).

.DESCRIPTION
Localiza o Visual Studio 2022 ou o Build Tools 2022 com as ferramentas UWP,
confere o Windows 10
SDK 10.0.19041, cria ou reutiliza um certificado local de desenvolvimento
CN=Gabriel Santos e gera o .appx Release|ARM em .\saida.

O SDK de compilacao e o 19041; o piso do pacote continua 10.0.14393.0.
Nao e o dotnet moderno que compila isto: e o MSBuild do Visual Studio com as
ferramentas XAML/UWP e o .NET Native 1.7 vindo do pacote UWP 5.4.7.
Papel: compilar o CorreioX Release|ARM e gerar o .appx de sideload em
.\saida, com log em compilacao.log.
Entradas: Visual Studio/Build Tools 2022 com ferramentas UWP, Windows 10 SDK
10.0.19041 e certificado local CN=Gabriel Santos.
Saidas: pacote .appx ARM mais recente em .\saida e o comando seguinte para
instalar no Lumia.
Invariantes: SDK de compilacao 19041, piso do pacote 10.0.14393.0; quem
compila e o MSBuild do Visual Studio, nao o dotnet moderno.
Limites: script ASCII puro com CRLF para o Windows PowerShell nao tropecar
em codificacao; nao instala nem apaga dados do Lumia.
Falhas: ferramenta, SDK ou certificado ausente para com mensagem exata;
falha de Restore/Rebuild aponta o fim de compilacao.log.
#>

$ErrorActionPreference = "Stop"
$raiz = Split-Path -Parent $PSScriptRoot
$projeto = Join-Path $raiz "CorreioX\CorreioX.csproj"
$saida = Join-Path $raiz "saida"
$registro = Join-Path $raiz "compilacao.log"

function Escrever($mensagem) {
    Write-Host $mensagem
    Add-Content -LiteralPath $registro -Value $mensagem -Encoding UTF8
}

if (Test-Path -LiteralPath $registro) {
    Remove-Item -LiteralPath $registro -Force
}

Escrever "CorreioX 0.2.7 - compilacao para Lumia 532 (ARM, piso 14393)"
Escrever "Comando exato: powershell -ExecutionPolicy Bypass -File .\ferramentas\compilar.ps1"
Escrever "Requisitos: Build Tools 2022 + Ferramentas de compilacao WinUI (UniversalBuildTools) + Windows 10 SDK 10.0.19041."

# Ordem: localizar Visual Studio/Build Tools, conferir SDK e certificado,
# restaurar NuGet e so entao recompilar Release|ARM gerando o .appx.
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path -LiteralPath $vswhere)) {
    throw "Nao achei o vswhere.exe. Instale so o Build Tools 2022 com 'Ferramentas de compilacao de desenvolvimento de aplicativos WinUI' e o Windows 10 SDK 10.0.19041; nao precisa instalar o Visual Studio inteiro."
}

# No Visual Studio completo a carga e Workload.Universal. No Build Tools,
# sem IDE, a carga equivalente e Workload.UniversalBuildTools.
$instalacao = & $vswhere -latest -products * `
    -requires Microsoft.VisualStudio.Workload.Universal `
    -property installationPath

if (-not $instalacao) {
    $instalacao = & $vswhere -latest -products * `
        -requires Microsoft.VisualStudio.Workload.UniversalBuildTools `
        -property installationPath
}

if (-not $instalacao) {
    throw "Achei Visual Studio/Build Tools, mas sem as ferramentas UWP. No Visual Studio Installer > Modificar, marque 'Desenvolvimento de aplicativos WinUI' no Visual Studio ou 'Ferramentas de compilacao de desenvolvimento de aplicativos WinUI' no Build Tools."
}

$msbuild = Join-Path $instalacao "MSBuild\Current\Bin\MSBuild.exe"
if (-not (Test-Path -LiteralPath $msbuild)) {
    throw "Nao achei o MSBuild em: $msbuild"
}
Escrever "Visual Studio: $instalacao"
Escrever "MSBuild: $msbuild"

$sdk19041 = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\Platforms\UAP\10.0.19041.0\Platform.xml"
if (-not (Test-Path -LiteralPath $sdk19041)) {
    throw "Falta o Windows 10 SDK 10.0.19041. No Visual Studio Installer > Modificar > Componentes individuais, marque 'Windows 10 SDK (10.0.19041.0)'."
}
Escrever "Windows 10 SDK 10.0.19041: presente"

# Certificado local so para sideload no aparelho de teste.
# O assunto precisa ser igual ao Publisher do Package.appxmanifest.
$assunto = "CN=Gabriel Santos"
$certificado = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object { $_.Subject -eq $assunto -and $_.HasPrivateKey } |
    Sort-Object NotAfter -Descending |
    Select-Object -First 1

if (-not $certificado) {
    Escrever "Criando certificado local de desenvolvimento $assunto ..."
    $certificado = New-SelfSignedCertificate `
        -Type Custom `
        -Subject $assunto `
        -KeyUsage DigitalSignature `
        -FriendlyName "CorreioX - desenvolvimento" `
        -CertStoreLocation "Cert:\CurrentUser\My" `
        -TextExtension @(
            "2.5.29.37={text}1.3.6.1.5.5.7.3.3",
            "2.5.29.19={text}"
        )
}

Escrever "Certificado: $($certificado.Thumbprint)"

New-Item -ItemType Directory -Path $saida -Force | Out-Null

# Restore e Rebuild usam os mesmos argumentos base; o Rebuild acrescenta
# modo sideload, pasta de saida e o certificado local de desenvolvimento.
$argumentosComuns = @(
    $projeto,
    "/p:Configuration=Release",
    "/p:Platform=ARM",
    "/m",
    "/nodeReuse:false",
    "/verbosity:minimal"
)

Escrever "Restaurando pacotes NuGet ..."
$preferenciaAnterior = $ErrorActionPreference
$ErrorActionPreference = "Continue"
& $msbuild @argumentosComuns "/t:Restore" 2>&1 | Tee-Object -FilePath $registro -Append
$codigoSaida = $LASTEXITCODE
$ErrorActionPreference = $preferenciaAnterior
if ($codigoSaida -ne 0) {
    throw "A restauracao falhou. Veja o fim de compilacao.log e envie o erro exato."
}

Escrever "Compilando Release|ARM e gerando o .appx ..."
$argumentosBuild = $argumentosComuns + @(
    "/t:Rebuild",
    "/p:AppxBundle=Never",
    "/p:AppxBundlePlatforms=ARM",
    "/p:UapAppxPackageBuildMode=SideloadOnly",
    "/p:GenerateAppxPackageOnBuild=true",
    "/p:AppxPackageDir=$saida",
    "/p:PackageCertificateThumbprint=$($certificado.Thumbprint)",
    "/p:PackageCertificateKeyFile="
)

$preferenciaAnterior = $ErrorActionPreference
$ErrorActionPreference = "Continue"
& $msbuild @argumentosBuild 2>&1 | Tee-Object -FilePath $registro -Append
$codigoSaida = $LASTEXITCODE
$ErrorActionPreference = $preferenciaAnterior
if ($codigoSaida -ne 0) {
    throw "A compilacao falhou. Veja o fim de compilacao.log e envie o erro exato."
}

$pacote = Get-ChildItem -LiteralPath $saida -Recurse -Filter "*.appx" |
    Where-Object { $_.FullName -notmatch "\\Dependencies\\" } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if (-not $pacote) {
    throw "O MSBuild terminou, mas nao achei o .appx em $saida."
}

Escrever ""
Escrever "Pronto. Pacote ARM gerado:"
Escrever $pacote.FullName
Escrever ""
Escrever "Agora ligue o Lumia no USB, desbloqueie a tela e rode:"
Escrever "powershell -ExecutionPolicy Bypass -File .\ferramentas\instalar-no-lumia.ps1"
