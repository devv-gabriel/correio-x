# CorreioX 0.3.1.0 para Windows 10 Mobile

Cliente de e-mail **UWP** com interface **Metro** para Lumia/Windows 10
Mobile (piso 14393, ARM), de Gabriel Santos, sob a licença **GNU GPL v3**.
Uso pessoal e comunitário. Não está em loja, não tem telemetria nem nuvem
própria.

O CorreioX nasceu com foco em desktop e, infelizmente, não funcionou bem
naquele formato. Agora ele serve como ferramenta no Windows Phone/Windows
10 Mobile, até quando der. Gabriel é desenvolvedor sozinho e independente,
por paixão em programar, e professor de língua portuguesa e espanhol ainda
não em sala de aula por falta de network. A esperança é que a comunidade
faça bons frutos disso, sem promessa de suporte comercial nem de
compatibilidade perfeita com todos os provedores.

## O que é

O CorreioX baixa mensagens completas do provedor, guarda tudo num espelho
local criptografado no aparelho e só depois mostra lista, contadores,
categorias e Recentes. Ele foi feito para continuar útil num Lumia 532
(Windows 10 Mobile 1607, build 14393, 1 GB de RAM, tela 480×800), com
código-fonte comentado em pt-BR para quem acessar o projeto entender o que
está acontecendo.

Por ser **UWP**, a mesma fonte também pode compilar para o Windows comum
(Windows 10/11) em x64, x86 ou ARM64 e instalar por sideload com
certificado. O pacote tratado neste README é o **ARM para Lumia**; não há
promessa de release desktop pronta. Live Tile no Windows 10/11 tem papel
diferente do Windows Phone.

## Recursos

- Contas IMAP/POP3/SMTP somente com TLS, somente senha ou senha de
  aplicativo, sem OAuth nesta versão.
- Ordem obrigatória de sincronização: **baixar completo → gravar espelho
  criptografado → reler e conferir → publicar na tela**.
- Escopo configurável e opção **“Máximo do provedor no aparelho”**, em
  lotes retomáveis, mais recentes primeiro, com progresso, pausa e parada
  explícita por espaço, sem apagar conta nem mensagens.
- Isolamento por caixa/conta, identidade canônica, duplicatas antigas
  fundidas e adicionar conta existente abrindo a existente.
- Registro separado de contas, journal transacional cifrado, guarda de
  leitura e salvamento coalescido para sobreviver a tela apagada, troca de
  app, suspensão e morte do processo pelo Windows, dentro do permitido
  pelo sistema.
- Leitura offline do escopo baixado, rascunhos, favoritas, categorias e
  spam somente locais, classificador/rede neural local como sugestão,
  Live Tile média/larga e toast após sincronizar.
- Imagens remotas desligadas por padrão, com pergunta de permissão por
  mensagem/remetente; imagem embutida `cid:` sem rede.
- HTML sanitizado **sem script**: script de e-mail é sempre removido,
  mesmo com aviso, porque o sistema é antigo e o risco não compensa.

## Privacidade

Sem conta própria, sem telemetria, sem servidor do projeto e sem enviar
conteúdo para classificação externa. Senha fica só no PasswordVault do
Windows. Espelho, registro de contas, journal, cache de imagens permitidas
e pesos da rede neural ficam no armazenamento local cifrado pelo Windows.
Categorias/spam não reorganizam o provedor. Diagnóstico registra etapas e
números, sem senha e sem conteúdo de e-mail.

## O que mudou na 0.3.1

- Leitura/releitura nunca falha por arquivo já existente: trava órfã de
  processo morto, quarentena repetida e destino ocupado são recuperáveis.
- Conta é recuperada de registro, reserva, temporários e quarentena
  válidos e volta a sincronizar ao abrir, sem readicionar do zero. Se só
  houver credencial no cofre, salvar o mesmo e-mail/provedor reaproveita
  a credencial guardada, sem duplicar.
- Conta, progresso, lote baixado e preferências são gravados no
  armazenamento local cifrado com flush antes de publicar na tela e no
  checkpoint de suspensão/troca de app. RAM é só cópia de trabalho.
- HTML no tema escuro com cartão de contraste mínimo: sem texto branco
  sobre branco nem preto sobre preto, script sempre removido.

## O que mudou na 0.3.0

- **Máximo do provedor no aparelho:** Ajustes ganhou "Máximo do
  provedor" e escopo numérico separado para caixa de entrada e pastas
  secundárias (10 a 100000). No máximo, baixa todas as mensagens que
  o provedor expõe nas pastas selecionáveis, mais recentes primeiro,
  em lotes retomáveis com progresso X/Y e botão Pausar. "Todos os
  e-mails"/All Mail do Gmail continua pulado por duplicar as outras
  pastas. Segundo plano continua leve (20 por execução) e retoma.
- **Armazenamento honesto:** diagnóstico estima tamanho no servidor;
  limite do espelho usa espaço livre detectável com reserva de 25%.
  Se faltar espaço, para explícito sem apagar conta/mensagens e
  retoma depois. Não é infinito: provedor, tempo, bateria e espaço
  do Lumia limitam.
- **Imagens só com permissão:** desligadas por padrão. Ao abrir HTML
  com imagem remota, pergunta nesta mensagem, sempre deste remetente
  ou nunca; preferência revogável em Ajustes. Download sem cookies,
  teto de 30 imagens/2 MB, cache dentro do espelho cifrado. Imagem
  embutida cid: aparece sem rede.
- **HTML sem script:** sanitização remove script, iframe, objeto,
  formulário, SVG/MathML, eventos on*, style com url(), links
  perigosos e srcset; WebView com JavaScript desligado, CSP sem rede
  e navegação interceptada. Fallback é o texto puro.

## O que mudou na 0.2.9

- **Conta que sumia ao apagar a tela sincronizando:** a 0.2.7 falhou no
  aparelho real e uma 0.2.8 de terceiros foi auditada antes de entrar.
  Entraram, corrigidos: a guarda de leitura (não gravar por cima de
  cópia que existe e não pôde ser lida), o clone do registro só com
  contas/lápides e a ideia de coalescer o checkpoint. Foram recusados:
  a guarda que recusava mesmo havendo cópia válida, o salvamento
  pendente que nunca limpava (Suspending sem EnteredBackground não
  salvava e salvamento antigo bloqueava estado novo) e a remoção da
  recarga/fusão antes de decidir "sem conta" no segundo plano.
- **Guarda de leitura antes de qualquer gravação:** espelho e registro
  de contas são verificados antes de gravar qualquer arquivo, inclusive
  o journal. Recusa só quando existe evidência gravada e nenhuma cópia
  válida (principal/reserva/temporário) pode ser fundida; nesse caso
  nada é sobrescrito e o diagnóstico manda fechar/abrir sem
  desinstalar. Havendo cópia válida, ela é fundida e a evidência
  ilegível vai para quarentena (renomeada `.ilegivel-...`), não para o
  lixo. Journal ilegível sem cópia válida é rotacionado para
  quarentena do mesmo jeito, nunca apagado em silêncio.
- **Checkpoint coalescido:** apagar a tela gera EnteredBackground e
  depois Suspending; os dois compartilham um único salvamento.
  Suspending sozinho salva e espera com prazo curto. Estado que suja
  durante um salvamento gera no máximo um salvamento seguinte.
- **Menos regravações por lote:** lote adaptativo por
  quantidade/bytes/tempo (até 15 mensagens, 5 em segundo plano, tetos
  de bytes e de tempo) em vez de 5/2 regravando e relendo o espelho
  inteiro; registro de contas só regrava quando conta/lápide muda;
  journal com eventos agrupados (2 gravações por salvamento, não 3);
  confirmação relê só o principal gravado, com fallback para a
  releitura completa fundindo tudo. A ordem não muda: baixar completo,
  gravar cifrado, reler/conferir, só então publicar.
- **Não declare corrigido no Lumia sem reteste:** os testes desta
  versão são sintéticos (armazenamento simulado, processo morto
  simulado, contagem de gravações). Atualizar por cima preserva conta,
  senha no cofre, mensagens e rascunhos.

## O que mudou na 0.2.7

- **Conta sobrevive a processo morto:** relato real com foto: tela
  desligou sincronizando, o sistema matou a atividade em segundo
  plano e a abertura mostrou "nenhuma conta". Causa estrutural: a
  conta so existia dentro do espelho grande, leitura ilegivel virava
  estado vazio indistinguivel de "nunca houve conta" e temporarios
  eram apagados antes da troca. Agora contas e lapides tambem moram
  num **registro separado pequeno, cifrado e atomico**, gravado antes
  do espelho grande em todo salvamento; abertura funde registro +
  principal + reserva + temporarios. Temporario nunca e apagado antes
  da troca confirmada.
- **Leitura incompleta nunca vira "nenhuma conta":** copia vazia,
  corrompida ou ilegivel e credencial no cofre sem metadados geram
  diagnostico de recuperacao e aviso para nao adicionar de novo.
  Estado vazio so quando nao ha conta em nenhuma copia valida nem
  credencial correspondente.
- **Journal transacional cifrado:** conta criada/editada/excluida,
  sincronizacao iniciada/concluida/falhou/cancelada, lote baixado/
  gravado/relido/publicado, salvamento, suspensao, retomada, segundo
  plano, falha e recuperacao ficam registrados sem senha, sem
  endereco e sem conteudo de e-mail. Retencao de 300 entradas,
  compactacao preservando operacao incompleta, cadeia de hash.
  Operacao interrompida aparece no diagnostico e faltantes retomam
  sem duplicar.
- **Continua ao trocar de app:** sincronizacao pede
  `ExtendedExecutionSession` (API UWP desde 10240, sem capacidade
  restrita) para seguir ao trocar de app/apagar a tela; checkpoint
  em `EnteredBackground`, progresso republicado ao voltar e tarefa
  em segundo plano com deferral/cancelamento limpo. Limite honesto:
  o Windows pode negar ou revogar a execucao estendida (bateria,
  memoria, politica); nesse caso para limpo no lote, preserva conta
  e confirmado, registra a etapa e retoma faltantes depois. Nao e
  execucao infinita nem push instantaneo.
- **Flush antes da troca:** arquivo temporario e gravado por stream
  com `FlushAsync` antes de fechar/renomear; o UWP 14393 nao expoe
  fsync de arquivo, entao esse e o checkpoint mais forte disponivel.
- **Nao publique releases 0.2.2.0-0.2.6.0 como correcao completa.**
  Monte e teste a 0.3.1.0; atualizar por cima preserva conta, senha
  no cofre, mensagens e rascunhos, inclusive duplicata antiga.

## O que mudou na 0.2.6

- **Conta nao some ao apagar a tela:** ate a 0.2.5, se a tela apagasse
  durante a sincronizacao, a retomada era ignorada enquanto
  sincronizava e a tela podia ficar sem a conta ja gravada no espelho.
  Agora a conta continua visivel na retomada e o espelho e relido,
  fundido e republicado assim que a sincronizacao termina, antes de
  qualquer salvamento novo. Falha de leitura tambem nao vira mais
  "nenhuma conta": o app tenta recuperar do espelho e, se nao
  confirmar, manda nao adicionar de novo ainda.
- **Adicionar a mesma conta nao duplica:** cada caixa tem identidade
  canonica (protocolo, servidor, porta e usuario normalizados; caixa
  alta/baixa, espacos e usuario sem dominio nao criam conta nova, e o
  mesmo e-mail via IMAP/POP3 e a mesma caixa). Antes de criar, o app
  rele o espelho; se a conta ja existe, mostra "Conta ja configurada"
  e abre a existente para editar, sem duplicar e sem erro de cofre.
  Se a releitura falhar, nada e criado as cegas.
- **Duplicatas antigas fundem:** contas duplicadas da mesma caixa ja
  gravadas viram uma so na abertura/fusao, remapeando pastas,
  mensagens e rascunhos, deduplicando o repetido e migrando a senha
  do cofre da duplicata para a sobrevivente se ela nao tiver senha.
- **Isolamento por caixa:** trava de sincronizacao, progresso, erro,
  diagnostico e publicacao sao por conta. A mesma caixa nunca
  sincroniza duas vezes ao mesmo tempo (manual x segundo plano), uma
  caixa lenta/com falha nao bloqueia nem contamina as outras, e lote
  de uma conta so publica as entidades dela; as outras ficam
  intocadas. O espelho continua unico e criptografado, com fusao por
  entidade, sem migracao arriscada de arquivos.
- **Invariante dura:** conta configurada nunca some por
  sincronizacao, tela apagada, suspensao, segundo plano, falha,
  recuperacao ou salvamento concorrente. Fatia/lote sem a conta e
  recusado. So exclusao explicita confirmada remove, com lapide do
  id, da chave canonica e do e-mail: copia antiga de duplicata nao
  ressuscita a conta. Readicionar depois da exclusao continua
  possivel.
- **Nao publique releases 0.2.2.0-0.2.5.0 como correcao completa.**
  Monte e teste a 0.3.1.0; atualizar por cima preserva conta, senha
  no cofre, mensagens e rascunhos, inclusive se houver duplicata
  antiga da mesma caixa.

## O que mudou na 0.2.5

- **Nao para mais em 2 mensagens:** ate a 0.2.4 a leitura de protocolo
  era byte a byte (lenta no Lumia e no limite curto do segundo plano),
  o download ia da mensagem mais antiga do escopo para a mais nova e
  uma falha de leitura numa mensagem encerrava a pasta inteira, com as
  pastas seguintes tentando na sessao morta. Relato real no Gmail:
  "nao passa de dois email baixados".
- **Leitura em buffer:** linha e literal IMAP/POP3 saem de blocos de
  16 KB, com contagem exata do literal; conteudo que parece resposta
  ("* 999 FETCH", "CX9 OK") nao e confundido com protocolo.
- **Mais recentes primeiro** no IMAP e no POP3: mensagem antiga
  problematica nao segura as novas atras dela.
- **Reconecta e continua:** se a sessao cair ou dessincronizar no meio
  de uma mensagem, o lote ja baixado e gravado criptografado, relido e
  publicado primeiro; depois reconecta, reabre a pasta, tenta a mesma
  mensagem uma vez e, se ela falhar de novo, segue para as demais
  (ate 3 reconexoes por pasta). Falha individual registra UID, etapa e
  resposta, fica pendente explicita e nao para as seguintes. Queda ao
  abrir/planejar a pasta reconecta e tenta a pasta de novo.
- Progresso mostra "baixando mensagem X de Y do escopo", reconexao e
  os numeros de sempre; diagnostico registra reconexoes por pasta.
- **Nao publique releases 0.2.2.0-0.2.4.0 como sincronizacao
  completa.** Monte e teste a 0.3.1.0; atualizar por cima preserva
  conta, senha no cofre, mensagens e rascunhos.

## O que mudou na 0.2.4

- **Ordem certa, sem excecao:** primeiro baixa as mensagens completas do
  servidor, grava tudo no espelho local criptografado, rele o espelho e
  confere; so depois lista, contadores, categorias e Recentes mostram o
  lote, a partir do estado relido. Lote que falha ao gravar/reler nao e
  publicado, nao marca sincronizado e volta como faltante na proxima
  sincronizacao, sem duplicar.
- **Por que nao sincronizava de verdade:** ate a 0.2.3 a sincronizacao
  baixava so cabecalhos (corpo so ao abrir a mensagem), mutava a tela
  antes de gravar e avancava o maior UID mesmo sem corpo e mesmo se a
  gravacao falhasse. A proxima sincronizacao pulava o que nunca tinha
  baixado; com mais mensagens novas que o teto, as do meio tambem eram
  puladas para sempre. Agora a retomada e por presenca completa no
  espelho: o que falta no escopo baixa de novo, o que ja esta completo
  nao baixa outra vez.
- **Escopo configurado:** caixa de entrada primeiro, com as mensagens
  recentes completas do teto em Ajustes (padrao 50, de 10 a 200); pastas
  secundarias ate 20 recentes cada, sem travar a entrada; segundo plano
  so caixa de entrada, ate 20. "Todos os e-mails" do Gmail e pulado por
  duplicar as outras pastas. Fora do escopo nao e baixado nem apagado.
- **Mensagem completa local:** cabecalho, corpo texto, HTML sanitizado,
  previa e metadados de anexos ficam no espelho criptografado antes de
  aparecer como sincronizada; leitura offline funciona. Anexo ate 5 MB
  (e ate 5 MB de anexos por mensagem) fica local; acima disso fica o
  metadado com a parte do servidor e baixa sob demanda ao tocar, com
  limite de 10 MB neste aparelho, gravando no espelho antes de salvar.
  Mensagem IMAP acima de 10 MB baixa cabecalho + partes de texto sem
  baixar anexo grande; POP3 acima de 16 MB fica pendente explicita,
  porque POP3 nao baixa so o texto. Espelho estimado acima de 128 MB
  para e avisa, sem apagar nada em silencio.
- **Progresso e diagnostico honestos:** etapa, pasta, escopo/total no
  servidor, baixadas completas, gravadas criptografadas, relidas,
  ja completas, novas, ja existentes, pendentes e falhas. Horario de
  "sincronizou" so avanca com a caixa de entrada completa no escopo,
  gravada e relida. Diagnostico mostra servidor alcancado, login, pastas
  selecionadas/completas/pendentes e visiveis/completas/pendentes no
  espelho; nunca "tudo certo" sem baixar e gravar.
- **Cifra sem queda para texto claro:** se a cifra local do Windows
  falhar ou nao conferir na ida-e-volta, nada e gravado sem cifra e o
  espelho anterior fica intacto.
- **Nao publique releases 0.2.2.0/0.2.3.0 montadas antes desta correcao
  como se sincronizassem completo.** Monte e teste a 0.3.1.0; atualizar
  por cima com `-Atualizar` preserva conta, senha no cofre, mensagens,
  rascunhos e completa os cabecalhos antigos dentro do escopo.

## O que mudou na 0.2.3

- **Conta configurada nao some mais:** ate a 0.2.2, instancias divergentes
  de estado (tela, sincronizacao manual, segundo plano, suspensao e
  reabertura) podiam salvar um retrato velho por cima de um novo. A leitura
  escolhia a primeira copia valida e ignorava reserva/temporario mais
  completos, e uma releitura podia liberar o salvamento seguinte a
  sobrescrever a conta recem-configurada. Agora toda leitura e todo
  salvamento fundem principal, reserva, temporarios e memoria por entidade
  e revisao: conta, pasta, mensagem e rascunho que existem em qualquer
  copia valida voltam, e conflito vira fusao, nao perda.
- **Exclusao so explicita:** excluir conta pede confirmacao e grava uma
  lapide com revisao, para a conta excluida nao ressuscitar da reserva e
  nenhuma outra rota apagar conta.
- **Sincronizacao sem competicao:** segundo plano coalesce com
  sincronizacao em andamento, toque manual espera a vez, falha nao apaga
  conta/pasta/mensagem, pastas fundem por uniao e a marca de sincronizado
  nunca regride. Salvar conta so confirma depois de gravar e conferir que
  a conta esta no espelho.
- **Nao publique a release 0.2.2.0 montada antes desta correcao.**

## O que mudou na 0.2.2

- **Contadores, Recentes e conta consistentes:** ate a 0.2.1 o contador da
  tela inicial contava so mensagens nao lidas (sem dizer), e a mensagem
  enviada pelo app morava numa pasta sem item na tela, aparecendo so dentro
  da categoria. Resultado: tela dizendo 0 com mensagem dentro e conta
  "nunca sincronizou". Agora lista, contador, Recentes, conta e categoria
  usam a mesma fonte de verdade: contador e o total visivel daquele filtro
  e as nao lidas vao no detalhe. Enviados locais ganham pasta navegavel e
  a copia local funde com a copia do servidor quando ela sincroniza, sem
  duplicar. Estado ja gravado no aparelho e reparado na abertura, sem
  apagar conta, mensagem real nem rascunho.
- **Sincronizacao nao some em silencio:** toque manual durante uma
  sincronizacao automatica enfileira e roda de novo; caixa de entrada tem
  prazo e prioridade, pastas secundarias do Gmail sao adiadas em vez de
  segurar a marca de sincronizado; grava por conta e so marca
  "sincronizou" se a caixa de entrada realmente sincronizou e gravou.
- **Diagnostico honesto de ponta a ponta:** total da caixa de entrada,
  faixa/UIDs consultados, cabecalhos baixados, importadas, ja existentes,
  falhas, visiveis em Recentes/caixa de entrada e horario marcado, com
  conferencia relendo o espelho gravado. O diagnostico de conexao nao diz
  mais "tudo certo" sem sincronizar: ele prova conexao/autenticacao e manda
  conferir o resultado da sincronizacao. O botao de sincronizar mostra
  novas, total visivel em Recentes e horario. Durante a sincronizacao, uma
  linha de progresso visivel em todas as telas mostra etapa, pasta,
  cabecalhos baixados/total, novas, ja existentes, falhas e salvamento,
  virando resumo final ao terminar; em segundo plano o resumo fica no
  diagnostico da proxima abertura.

## O que mudou na 0.2.1

- **Correção urgente do salvamento (acesso negado 0x80070005 no Lumia):**
  até a 0.2.0 cada salvamento usava o mesmo arquivo temporário, sem trava,
  e trocava o espelho com substituição sobre arquivo existente. Tela,
  rascunho automático, suspensão do app e segundo plano disputando o
  salvamento colidiam e o Windows respondia acesso negado; a conta nunca
  marcava como sincronizada. Agora há trava entre tela/sincronização/
  segundo plano, temporário único conferido, troca só por renomear para
  destino ausente, cópia de reserva com o estado anterior bom, nova
  tentativa curta para arquivo em uso e recusa de sobrescrever espelho
  atualizado por outra sincronização. Se gravar falhar, as mensagens
  importadas continuam visíveis na sessão, a conta **não** é marcada como
  sincronizada e o erro mostra etapa, arquivo lógico e próxima ação, sem
  conteúdo nem senha. Atualize por cima (`-Atualizar`), sem desinstalar:
  conta, senha de aplicativo no cofre e espelho ficam.

## O que mudou na 0.2.0

- **Recebimento refeito:** caixa de entrada primeiro, cabeçalhos em lotes,
  importação parcial (uma pasta lenta do Gmail não esconde mais o que já
  baixou), diagnóstico com contagens por etapa e primeira falha exata.
- **Sem demonstração:** mensagens fictícias removidas, inclusive as já
  gravadas pela 0.1.x. Conta real, mensagens reais e rascunhos ficam.
- **Rede neural local:** MLP esparso 384→48→8 categorias +
  probabilidade de spam, treinado no aparelho com dados sintéticos e com as
  suas correções. Categoria/spam são apenas sugestão local no espelho,
  não proteção contra golpe; nada sai do Lumia.
- **Segundo plano leve:** tarefa no mesmo processo, intervalo de 15/30/60/120
  minutos com internet, mensagens completas recentes da caixa de entrada
  em lotes confirmados, toast e Live Tile. O Windows decide o horário
  exato; não é push instantâneo.
- **Ícone oficial novo**, enviado por Gabriel (`docs/icone-original.jpg` é o
  original sem alteração). Nas variantes do app, o envelope e o coração foram
  centralizados e o texto “Email” foi retirado para legibilidade em tamanho
  pequeno.

## Código-fonte, binários e sideload

- Repositório: <https://github.com/devv-gabriel/correio-x>
- Binários prontos: <https://github.com/devv-gabriel/correio-x/releases>
  (quando publicados por Gabriel; se não houver release, compile do código-fonte)
- Clone:

```powershell
git clone https://github.com/devv-gabriel/correio-x.git
cd correio-x
```

Quem só quer usar baixa o ZIP ARM da Release, confere o SHA-256, ativa modo de
desenvolvedor/descoberta no Windows 10 Mobile, confia manualmente no `.cer`
público da Release e instala `.appx` + dependências ARM por USB/Wi-Fi/Device
Portal. Não é assinatura de loja nem instalação com um toque garantida.
Atualizar por cima preserva dados; desinstalar apaga dados locais.

Para publicar binários: compile Release ARM, exporte somente o `.cer` público,
monte `CorreioX-vVERSAO-ARM.zip` com `.appx`, `Dependencies\ARM`, `.cer`,
`SHA256SUMS` e notas, teste o ZIP extraído, crie tag/Release apontando para o
commit exato e baixe de volta para conferir o hash. Nunca publique `.pfx`, senha
do certificado, segredos ou dados. Guia completo no site em
`publicar-binarios.html`.

## Compilar e instalar

Na raiz `correiox-lumia`, em pasta curta fora do OneDrive, com Build Tools
2022 (workload Universal) e Windows 10 SDK 19041:

Um comando por vez, esperando o prompt voltar:

```powershell
powershell -ExecutionPolicy Bypass -File .\ferramentas\compilar.ps1
```

```powershell
powershell -ExecutionPolicy Bypass -File .\ferramentas\instalar-no-lumia.ps1 -Atualizar
```

Wi-Fi: acrescente `-Ip IP_DO_LUMIA -Pin CODIGO` ao comando de instalar,
digitando o código só no PC. Atualizar por cima preserva conta, senha no
cofre, mensagens e rascunhos; não desinstale antes. Confira o SHA-256 do
ZIP antes de compilar.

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
  spam. 18.864 pesos, persistidos no estado cifrado.
- Treino inicial sintético equilibrado no primeiro uso; correções de
  categoria e marcações spam/não spam treinam online.
- A tela de leitura mostra categoria, confiança e motivos aproximados.
- O teste interno é **otimista e limitado**: conjunto sintético gerado
  no próprio aparelho, com redação parecida com a do treino. Ele serve
  para detectar regressão grosseira, não mede acerto em caixa real e
  não deve ser citado como métrica de qualidade. Categoria e spam são
  apenas sugestão local; não são proteção contra golpe e não substituem
  conferir remetente e links.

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
- Dentro do escopo configurado, corpo completo fica local; fora do
  escopo e anexo grande sao sob demanda, nos limites declarados acima.
  HTML e sanitizado e sem script.
