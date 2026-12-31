// Papel: metadados do assembly (título, empresa, versão) lidos pelo pacote UWP.
// Entradas: valores fixos definidos na entrega.
// Saídas: atributos de assembly; a versão aqui acompanha a do manifesto, sem
// ser fonte de regra.
// Invariantes: não contém lógica nem segredo; mudar versão é decisão de
// entrega, não desta revisão de comentários.
// Limites: não substitui Package.appxmanifest, que é quem o Windows usa para
// instalar/atualizar.
// Falhas: divergência de versão aqui não quebra a lógica, mas confunde
// diagnóstico e suporte.
//
using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("CorreioX")]
[assembly: AssemblyDescription("Cliente de e-mail local e cifrado para Lumia 532 com Windows 10 Mobile 14393")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("Gabriel Santos")]
[assembly: AssemblyProduct("CorreioX")]
[assembly: AssemblyCopyright("Copyright © Gabriel Santos - GNU GPL v3")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]
[assembly: ComVisible(false)]
[assembly: AssemblyVersion("0.3.1.0")]
[assembly: AssemblyFileVersion("0.3.1.0")]
