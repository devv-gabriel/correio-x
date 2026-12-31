# Roteiro de teste do CorreioX 0.2.4 no Lumia

## Antes

- [ ] Conferir o SHA-256 do ZIP.
- [ ] Compilar: `powershell -ExecutionPolicy Bypass -File .\ferramentas\compilar.ps1`
- [ ] Instalar/atualizar: `powershell -ExecutionPolicy Bypass -File .\ferramentas\instalar-no-lumia.ps1 -Atualizar`

## Regressao 0.2.4 (baixar, gravar criptografado, reler, so depois ver)

- [ ] Atualizar por cima com `-Atualizar`, sem desinstalar; conta ja
      configurada continua na tela inicial e em Ajustes.
- [ ] Sincronizar mostra progresso com etapa, pasta, escopo/total no
      servidor, baixadas completas, gravadas criptografadas, relidas,
      ja completas, novas, ja existentes, pendentes e falhas.
- [ ] Lista/contadores/Recentes so crescem quando o lote termina de
      gravar e reler (progresso "Lote gravado, relido e publicado").
- [ ] Ao terminar sem pendentes, conta mostra "sincronizou dd/MM HH:mm";
      com pendentes/falha, nao finge sincronizado e o diagnostico diz
      onde parou.
- [ ] Abrir mensagem do escopo em modo aviao: corpo texto/HTML e previa
      aparecem sem rede (baixou completo antes).
- [ ] Fechar/reabrir mantem mensagens completas e contadores; sincronizar
      de novo nao duplica e baixa 0 se o escopo ja estava completo.
- [ ] Interromper no meio (modo aviao durante a sincronizacao): lotes ja
      publicados ficam, o resto aparece como pendente e a proxima
      sincronizacao retoma sem duplicar e sem pular mensagem.
- [ ] Cabecalho antigo da 0.2.3 dentro do escopo ganha corpo na
      sincronizacao, preservando favorita/categoria corrigida.
- [ ] Anexo ate 5 MB abre/salva offline; anexo maior mostra metadado,
      baixa ao tocar (limite 10 MB), grava no espelho e so entao salva.
- [ ] Segundo plano com app fechado baixa completas recentes da caixa de
      entrada; ao reabrir, conta nao some e nada duplica.
- [ ] Diagnostico em Ajustes bate com a tela: servidor, login, pastas,
      escopo, baixadas, gravadas, relidas, pendentes, visiveis,
      completas e pendentes de corpo.

## Regressao 0.2.3 (conta configurada sumindo)

- [ ] Atualizar por cima com `-Atualizar`, sem desinstalar; conta ja
      configurada continua na tela inicial e em Ajustes.
- [ ] Sincronizar manualmente, suspender/retomar e fechar/reabrir: conta,
      Recentes, contadores e horario continuam batendo.
- [ ] Deixar o segundo plano rodar e reabrir: conta nao some, mensagens
      nao duplicam e rascunho em edicao nao se perde.
- [ ] Falhar a sincronizacao (sem rede) nao apaga conta, pasta nem
      mensagem; proxima sincronizacao recupera.
- [ ] Excluir conta pede confirmacao; cancelar mantem a conta.

## Regressao 0.2.2 (diagnostico certo, e-mail nao carregava)

- [ ] Atualizar por cima com `-Atualizar`, sem desinstalar.
- [ ] A mensagem de teste que aparecia so na categoria Entregas agora conta
      em Recentes e aparece em Enviados (neste aparelho), sem duplicar.
- [ ] Contador de Recentes/categoria/conta e o total visivel; nao lidas
      aparecem no detalhe da conta.
- [ ] Tocar em sincronizar mostra linha de progresso com etapa, pasta,
      cabecalhos baixados/total, novas, ja existentes, falhas e
      salvamento, sem travar a tela; ao terminar vira resumo com novas,
      total visivel em Recentes e horario; conta passa a
      "sincronizou dd/MM HH:mm".
- [ ] Diagnostico em Ajustes: faixa consultada, cabecalhos, importadas,
      ja existentes, visiveis e conferencia no espelho gravado batem com
      a tela inicial.
- [ ] Fechar e reabrir mantem mensagens e horario; sincronizar de novo
      nao duplica e marca horario novo mesmo sem novidades.

## Regressão 0.2.1 (acesso negado ao salvar)

- [ ] Atualizar por cima da 0.2.0 com `-Atualizar`, sem desinstalar.
- [ ] Conta Gmail e senha de aplicativo continuam salvas.
- [ ] Sincronizar termina sem "acesso negado" e o indicador para.
- [ ] Conta passa a mostrar "sincronizou dd/MM HH:mm" e as mensagens
      recentes aparecem em Recentes e na caixa de entrada.
- [ ] Fechar e reabrir: mensagens continuam lá (gravou de verdade).
- [ ] Sincronizar de novo não duplica mensagens.

## Primeira abertura após atualizar da 0.1.x

- [ ] Nenhuma mensagem de demonstração aparece.
- [ ] Conta real, mensagens reais e rascunhos continuam lá.
- [ ] Ícone novo (envelope neon com coração) na lista de apps e no tile.
- [ ] Estado vazio claro se ainda não houver conta/mensagem.

## Gmail (senha de aplicativo)

- [ ] Enviar e-mail funciona.
- [ ] Sincronizar mostra diagnostico com contagens: servidor, login,
      pastas, total no servidor, escopo, baixadas completas, gravadas,
      relidas, pendentes, falhas e primeira falha (se houver).
- [ ] Mensagens recentes da caixa de entrada aparecem em Recentes e na pasta.
- [ ] Mensagem do escopo ja abre com corpo local; responder e encaminhar funcionam.
- [ ] Segunda sincronização importa só o que é novo (sem duplicar).

## Classificação local

- [ ] Leitura mostra categoria, confiança da rede neural e motivos.
- [ ] Corrigir categoria ensina a rede; marcar spam/não spam também.
- [ ] Spam/categorias não mexem em nada no provedor.

## Segundo plano

- [ ] Ajustes: ligar/desligar e intervalo 15/30/60/120 minutos.
- [ ] Com o app fechado e internet, após o intervalo, toast/Live Tile podem
      avisar mensagem nova (o Windows decide o horário; não é push).
- [ ] Ao reabrir, o espelho já está atualizado, sem perder rascunho em edição.

## Provedores

- [ ] Outlook/Microsoft mostra aviso de incompatibilidade só com senha,
      sem pedir senha à toa.
- [ ] Yahoo/iCloud mostram dica de senha de aplicativo correta.
- [ ] Diagnostico de conta prova login, selecao da caixa de entrada e
      escopo, sem mostrar conteudo nem senha; ele nao prova sincronizacao.

## Se algo falhar

Anote a etapa e a primeira falha exata do diagnóstico (sem senha e sem
conteúdo de e-mail). É isso que permite corrigir sem chute.
