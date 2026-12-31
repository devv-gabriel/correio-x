# CorreioX 0.2.0 para Windows 10 Mobile

Cliente de e-mail Metro para Lumia/Windows 10 Mobile (piso 14393, ARM),
de Gabriel Santos, GNU GPL v3. Uso pessoal e comunitário. Não está em loja,
não tem telemetria nem nuvem própria.

O CorreioX nasceu com foco em desktop e, infelizmente, não funcionou bem
naquele formato. Agora ele serve como ferramenta no Windows 10 Mobile, até
quando der. Desenvolvedor sozinho e independente, por paixão em programar.
Espero que a comunidade faça bons frutos disso.

## O que mudou na 0.2.0

- **Recebimento refeito:** caixa de entrada primeiro, cabeçalhos em lotes,
  importação parcial (uma pasta lenta do Gmail não esconde mais o que já
  baixou), diagnóstico com contagens por etapa e primeira falha exata.
- **Sem demonstração:** mensagens fictícias removidas, inclusive as já
  gravadas pela 0.1.x. Conta real, mensagens reais e rascunhos ficam.
- **Rede neural local de verdade:** MLP esparso 384→48→8 categorias +
  probabilidade de spam, treinado no aparelho com dados sintéticos e com as
  suas correções. Categorias e spam só no espelho local; nada sai do Lumia.
- **Segundo plano leve:** tarefa no mesmo processo, intervalo de 15/30/60/120
  minutos com internet, só cabeçalhos recentes da caixa de entrada, toast e
  Live Tile. O Windows decide o horário exato; não é push instantâneo.
- **Ícone oficial novo**, enviado por Gabriel (`docs/icone-original.jpg` é o
  original sem alteração). Nas variantes do app, o envelope e o coração foram
  centralizados e o texto “Email” foi retirado para legibilidade em tamanho
  pequeno.

## Compilar e instalar

Na raiz `correiox-lumia`, em pasta curta fora do OneDrive, com Build Tools
2022 (workload Universal) e Windows 10 SDK 19041:

```powershell
powershell -ExecutionPolicy Bypass -File .\ferramentas\compilar.ps1
powershell -ExecutionPolicy Bypass -File .\ferramentas\instalar-no-lumia.ps1
```

Wi-Fi: acrescente `-Ip IP_DO_LUMIA -Pin CODIGO`. Pacote já existente:
`-Atualizar`. Confira o SHA-256 do ZIP antes de compilar.

## Provedores (somente senha, somente TLS)

| Provedor | Funciona só com senha? | Como |
|---|---|---|
| Gmail pessoal | Sim, com senha de aplicativo | Verificação em duas etapas + senha de aplicativo de 16 dígitos. Senha principal é recusada. IMAP `imap.gmail.com:993`, POP `pop.gmail.com:995` (ligar no Gmail web), SMTP `smtp.gmail.com:465/587`. Trocar a senha principal revoga as senhas de aplicativo. Workspace depende do administrador. |
| Outlook/Microsoft | **Não** | Outlook.com/Hotmail/Live/MSN e Microsoft 365 desligaram autenticação básica e exigem OAuth2. Senha de aplicativo não contorna. O preset só mostra o aviso. |
| Yahoo | Sim, com senha de aplicativo | `imap.mail.yahoo.com:993`, `pop.mail.yahoo.com:995`, `smtp.mail.yahoo.com:465/587`. A opção de gerar pode exigir uso habitual da conta. A senha de aplicativo sobrevive à troca da principal: revogue manualmente. |
| iCloud | Sim, com senha específica de app | 2FA obrigatório. Sem POP. IMAP `imap.mail.me.com:993` (usuário costuma ser só o nome antes do @), SMTP `smtp.mail.me.com:587` (endereço completo). |
| Manual | Depende do servidor | IMAP/POP3/SMTP somente com TLS válido; sem TLS, o CorreioX recusa. |

Fontes oficiais conferidas em 31/12/2026: Google
(<https://support.google.com/accounts/answer/185833>,
<https://support.google.com/mail/answer/7126229>), Microsoft
(<https://support.microsoft.com/pt-br/outlook/pop-imap-and-smtp-settings-for-outlook-com>,
<https://learn.microsoft.com/en-us/exchange/clients-and-mobile-in-exchange-online/pop3-and-imap4/pop3-and-imap4>),
Apple (<https://support.apple.com/pt-br/102654>), Yahoo
(<https://help.yahoo.com/kb/SLN4075.html>).

## Rede neural local

- Entrada: 384 características (tokens e bigramas pt-BR com hashing de
  assunto/remetente/prévia/corpo, domínio, links, anexos, cabeçalhos de
  autenticação, List-Unsubscribe, Reply-To divergente, formulário pedindo
  senha).
- Oculta: 48 neurônios `tanh`. Saída: softmax de 8 categorias + sigmoide de
  spam/perigosidade. 18.864 pesos, persistidos no estado cifrado.
- Treino inicial sintético equilibrado no primeiro uso; correções de
  categoria e marcações spam/não spam treinam online.
- A tela de leitura mostra categoria, confiança e motivos aproximados.
- Avaliação em conjunto sintético reservado com redação diferente do treino
  (450 exemplos): acurácia de categoria 82,0%; spam precisão/revocação/F1
  100% **neste sintético** — não é promessa para caixa real de ninguém.

## Integridade e segurança

- Somente TLS, sem downgrade e sem aceitar certificado inválido.
- Senha somente no cofre do Windows (PasswordVault); nunca no estado local.
- Estado local cifrado pelo Windows (`DataProtectionProvider`, `LOCAL=user`),
  incluindo pesos da rede neural e diagnóstico sem conteúdo nem senha.
- HTML sem script e imagens remotas desligadas por padrão.
- Categorias/spam só no espelho local; o provedor não é reorganizado.
- Permissão mínima `internetClient`. Sideload com certificado local de teste,
  não assinatura de loja.
- Windows 10 Mobile está fora de suporte e sem correções; sem auditoria
  externa. Use senha de aplicativo revogável, conta secundária se puder e PIN
  forte. Sem promessa de segurança absoluta.

## Limites honestos

- Recebimento real depende do reteste no aparelho com conta real.
- Segundo plano: o Windows pode atrasar ou não executar (bateria, rede,
  memória, política). Não é push.
- Outlook/Microsoft não entra só com senha (ver tabela).
- Anexos recebidos e corpo completo são baixados sob demanda; HTML é
  simplificado e sem script.
