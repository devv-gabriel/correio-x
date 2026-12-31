// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: sincronização compartilhada entre tela e tarefa em segundo plano,
// isolada por caixa.
// Entradas: Estado, Persistência, modo segundo plano, token de cancelamento
// e retorno de progresso.
// Saídas: ResultadoImportacao com novas, baixadas, gravadas, relidas,
// pendentes, falhas por conta e diagnóstico.
// Invariantes: baixar completo, gravar cifrado, reler/conferir e só então
// publicar; falha de uma caixa não apaga nem bloqueia outra.
// Limites: segundo plano é TimeTrigger no mesmo processo, mínimo de 15
// minutos e internet; o Windows decide o horário exato.
// Falhas: cancelamento/revogação para no checkpoint do lote; conta não é
// marcada sincronizada se algum lote não persistiu.
//
// Sincronização compartilhada entre tela e tarefa em segundo plano.
// Isolamento por caixa (0.2.6): trava, progresso, erro e publicação
// por conta; falha de uma caixa não apaga nem bloqueia outra.
// Ordem obrigatória (0.2.4): baixar mensagens completas -> gravar no
// espelho local criptografado -> reler e conferir -> só então publicar
// lista/contadores/categorias/Recentes a partir do espelho relido.
// Segundo plano: tarefa no mesmo processo (piso 14393), TimeTrigger com
// mínimo de 15 minutos do sistema e condição de internet. O Windows decide
// quando executa; não é push instantâneo nem garantia de horário.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Background;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public sealed class ResultadoImportacao
    {
        public int Novas;
        public int JaExistentes;
        public int BaixadasCompletas;
        public int Gravadas;
        public int Relidas;
        public int Pendentes;
        public int Falhas;
        public Mensagem MaisRecenteNova;
        public List<string> Avisos = new List<string>();
        // Isolamento por caixa: resumo e falha de cada conta separados.
        public List<string> ResumosPorConta = new List<string>();
        public List<string> FalhasPorConta = new List<string>();
        public string Diagnostico = "";
        // Falso quando algum lote não foi gravado/relido: esse lote não
        // foi publicado e a conta não é marcada como sincronizada.
        public bool Persistiu = true;
        public bool CaixaEntradaCompleta;
    }

    public static class Sincronizacao
    {
        public const string NomeTarefa = "CorreioX.Sincronizacao";

        // Todas as contas com isolamento: funde memória com disco antes, trava
        // por caixa, progresso por conta e falha de uma não bloqueia as outras.
        public static async Task<ResultadoImportacao> SincronizarTodasAsync(
            Estado estado, Persistencia persistencia, bool segundoPlano,
            CancellationToken? cancelamento,
            Action<ProgressoSincronizacao> progresso = null)
        {
            ResultadoImportacao importacao = new ResultadoImportacao();
            try
            {
                // Estado velho em memória funde com o disco antes de tocar
                // em qualquer conta: conta configurada depois da leitura
                // deste contexto entra na sincronização, não some dela.
                await persistencia.RecarregarMesclandoAsync(estado);
            }
            catch (Exception excecaoRecarga)
            {
                importacao.Persistiu = false;
                importacao.Avisos.Add("Nao consegui reler o espelho antes de sincronizar: " +
                    ConexaoSegura.Descrever(excecaoRecarga) +
                    " Conta e mensagens foram mantidas; toque em sincronizar de novo.");
                return importacao;
            }

            List<string> diagnosticos = new List<string>();
            List<string> contaIds = await IsolamentoConta.ComEstadoAsync(() =>
            {
                Consistencia.Reparar(estado);
                return estado.Contas.Select(c => c.Id).ToList();
            });
            HashSet<string> completasAntes = await IsolamentoConta.ComEstadoAsync(() =>
                new HashSet<string>(estado.Mensagens.Where(m => m.CorpoBaixado)
                    .Select(m => OrdemSincronizacao.Chave(m))));

            foreach (string contaId in contaIds)
            {
                if (cancelamento.HasValue &&
                    cancelamento.Value.IsCancellationRequested)
                {
                    importacao.Avisos.Add(
                        "Limite de tempo atingido; lotes ja gravados " +
                        "e relidos ficaram no espelho e o restante " +
                        "retoma na proxima sincronizacao.");
                    break;
                }
                Conta referencia = await IsolamentoConta.ComEstadoAsync(() =>
                    estado.Contas.FirstOrDefault(c => c.Id == contaId));
                if (referencia == null) continue;

                // Isolamento por caixa: manual e segundo plano da MESMA
                // conta nunca competem; outra caixa não fica bloqueada.
                SemaphoreSlim travaCaixa = IsolamentoConta.TravaDaCaixa(referencia);
                bool entrou;
                if (segundoPlano)
                {
                    entrou = travaCaixa.Wait(0);
                    if (!entrou)
                    {
                        importacao.Avisos.Add(referencia.Email +
                            ": segundo plano coalescido com sincronizacao " +
                            "desta caixa em andamento; as outras caixas " +
                            "nao foram tocadas.");
                        diagnosticos.Add(referencia.Email +
                            " - segundo plano coalescido; baixadas 0; " +
                            "gravadas 0; relidas 0.");
                        continue;
                    }
                }
                else
                {
                    try
                    {
                        entrou = cancelamento.HasValue
                            ? await travaCaixa.WaitAsync(
                                  TimeSpan.FromSeconds(120), cancelamento.Value)
                            : await travaCaixa.WaitAsync(TimeSpan.FromSeconds(120));
                    }
                    catch (OperationCanceledException)
                    {
                        importacao.Avisos.Add(referencia.Email +
                            ": sincronizacao cancelada antes de comecar; " +
                            "conta e espelho intactos.");
                        continue;
                    }
                    if (!entrou)
                    {
                        importacao.Avisos.Add(referencia.Email +
                            ": outra sincronizacao desta caixa nao terminou " +
                            "em 2 minutos; toque em sincronizar de novo.");
                        continue;
                    }
                }

                try
                {
                    await SincronizarContaAsync(estado, persistencia, contaId,
                        segundoPlano, cancelamento, progresso,
                        importacao, diagnosticos);
                }
                finally
                {
                    travaCaixa.Release();
                }
            }

            importacao.Diagnostico = string.Join("\n", diagnosticos.ToArray());
            // Mais recente nova publicada (para toast), a partir do
            // espelho já relido/publicado.
            var retratoFinal = await IsolamentoConta.ComEstadoAsync(() =>
            {
                Mensagem maisRecente = estado.Mensagens
                    .Where(m => m.CorpoBaixado &&
                        !completasAntes.Contains(OrdemSincronizacao.Chave(m)))
                    .OrderByDescending(m => m.DataUtc)
                    .FirstOrDefault();
                List<Mensagem> naoLidas = estado.Mensagens
                    .Where(m => !m.Lida && m.CorpoBaixado)
                    .OrderByDescending(m => m.DataUtc).ToList();
                return new
                {
                    MaisRecente = maisRecente,
                    NaoLidas = naoLidas,
                    Notificacoes = estado.Ajustes.Notificacoes
                };
            });
            importacao.MaisRecenteNova = retratoFinal.MaisRecente;
            if (importacao.Novas > 0 && retratoFinal.Notificacoes)
                Notificacoes.AvisarNovas(importacao.Novas,
                    importacao.MaisRecenteNova);
            Notificacoes.AtualizarBloco(retratoFinal.NaoLidas.Count,
                retratoFinal.NaoLidas.Count > 0 ? retratoFinal.NaoLidas[0] : null);
            return importacao;
        }

        // Uma conta por vez na sua fatia: rede trabalha na cópia isolada e o
        // publicado só muda quando o lote volta gravado, relido e conferido.
        private static async Task SincronizarContaAsync(
            Estado estado, Persistencia persistencia, string contaId,
            bool segundoPlano, CancellationToken? cancelamento,
            Action<ProgressoSincronizacao> progresso,
            ResultadoImportacao importacao, List<string> diagnosticos)
        {
            // Retrato isolado da conta: rede trabalha na cópia; o estado
            // publicado só muda na publicação da fatia confirmada.
            var retrato = await IsolamentoConta.ComEstadoAsync(() =>
            {
                Conta atual = estado.Contas.FirstOrDefault(c => c.Id == contaId);
                if (atual == null || IdentidadeConta.FoiExcluida(estado, atual))
                    return null;
                Estado fatia = IsolamentoConta.ExtrairFatia(estado, contaId);
                return new
                {
                    Conta = fatia.Contas[0],
                    Fatia = fatia,
                    Teto = estado.Ajustes.TetoPorPasta,
                    TetoSecundarias = estado.Ajustes.TetoPastasSecundarias,
                    Maximo = estado.Ajustes.EscopoMaximoProvedor
                };
            });
            if (retrato == null)
            {
                diagnosticos.Add("Conta " + contaId +
                    " - nao esta mais configurada; nada foi sincronizado " +
                    "nem ressuscitado.");
                return;
            }
            Conta conta = retrato.Conta;
            string segredo = persistencia.LerSegredo(conta.Id);
            if (string.IsNullOrEmpty(segredo))
            {
                importacao.Avisos.Add(conta.Email +
                    ": sem senha no cofre do Windows. " +
                    "Abra Ajustes > conta e salve a senha de " +
                    "aplicativo de novo.");
                string resumo = await IsolamentoConta.ComEstadoAsync(() =>
                    Consistencia.ResumoVisivel(estado,
                        estado.Contas.FirstOrDefault(c => c.Id == contaId)));
                diagnosticos.Add(conta.Email +
                    " - servidor nao alcancado: sem senha no cofre; " +
                    "baixadas 0; gravadas 0; relidas 0; pendentes " +
                    "desconhecidas; " + resumo + ".");
                importacao.FalhasPorConta.Add(conta.Email + ": sem senha no cofre");
                return;
            }

            Action<ProgressoSincronizacao> progressoConta = prog =>
            {
                prog.ContaId = conta.Id;
                prog.ContaEmail = conta.Email;
                if (progresso != null) progresso(prog);
            };

            // Confirmador transacional isolado: a rede entrega o lote
            // baixado; aqui ele e gravado criptografado, relido,
            // conferido e só então publicado na fatia desta conta.
            long espacoLivre = await persistencia.EspacoLivreAsync();
            long limiteEspelho = LimitesSincronizacao.LimiteEspelho(
                retrato.Maximo,
                OrdemSincronizacao.EstimativaBytes(estado), espacoLivre);
            ConfirmarLoteAsync confirmarLote = async lote =>
            {
                if (lote.ContaId != conta.Id)
                    throw new InvalidOperationException(
                        "lote de outra conta em sincronizacao isolada");
                string operacaoLote = Guid.NewGuid().ToString("N");
                await persistencia.RegistrarEventoAsync("lote-baixado",
                    operacaoLote, conta.Id,
                    "mensagens=" + lote.Mensagens.Count,
                    estado.Revisao);
                // Reler leve (0.2.9): só o principal gravado, com
                // fallback para a releitura completa fundindo tudo se o
                // principal não conferir. A ordem baixar, gravar
                // cifrado, reler/conferir, publicar é a mesma.
                ResultadoConfirmacaoLote confirmado =
                    await OrdemSincronizacao.ConfirmarAsync(
                        estado, lote,
                        c => persistencia.SalvarAsync(c),
                        () => persistencia.RelerParaConfirmacaoAsync(),
                        limiteEspelho);
                await persistencia.RegistrarEventosAsync(new[]
                {
                    new EntradaJournal { Tipo = "lote-gravado",
                        OperacaoId = operacaoLote, ContaId = conta.Id,
                        Detalhe = "gravadas=" + confirmado.Gravadas,
                        RevisaoEstado = estado.Revisao },
                    new EntradaJournal { Tipo = "lote-relido",
                        OperacaoId = operacaoLote, ContaId = conta.Id,
                        Detalhe = "relidas=" + confirmado.Relidas,
                        RevisaoEstado = estado.Revisao },
                    new EntradaJournal { Tipo = "lote-publicado",
                        OperacaoId = operacaoLote, ContaId = conta.Id,
                        Detalhe = "novas=" + confirmado.Novas +
                            "; ja-existentes=" + confirmado.JaExistentes,
                        RevisaoEstado = estado.Revisao }
                });
                return confirmado;
            };

            ResultadoSincronizacao resultado = null;
            string falhaConta = "";
            try
            {
                if (conta.ProtocoloRecebimento == "pop3")
                {
                    HashSet<string> completas =
                        OrdemSincronizacao.CompletasLocais(
                            retrato.Fatia, conta.Id, "INBOX");
                    resultado = await Protocolos.SincronizarPop3Async(
                        conta, segredo, retrato.Teto, retrato.Maximo,
                        completas, segundoPlano, cancelamento,
                        confirmarLote, progressoConta);
                }
                else
                {
                    Dictionary<string, HashSet<string>> completas =
                        new Dictionary<string, HashSet<string>>(
                            StringComparer.OrdinalIgnoreCase);
                    foreach (Pasta pasta in retrato.Fatia.Pastas)
                        completas[pasta.NomeServidor] =
                            OrdemSincronizacao.CompletasLocais(
                                retrato.Fatia, conta.Id, pasta.NomeServidor);
                    if (!completas.ContainsKey("INBOX"))
                        completas["INBOX"] =
                            OrdemSincronizacao.CompletasLocais(
                                retrato.Fatia, conta.Id, "INBOX");
                    Dictionary<string, long> validades =
                        new Dictionary<string, long>(
                            StringComparer.OrdinalIgnoreCase);
                    foreach (Pasta pasta in retrato.Fatia.Pastas)
                        validades[pasta.NomeServidor] = pasta.UidValidade;
                    resultado = await Protocolos.SincronizarImapAsync(
                        conta, segredo, retrato.Teto,
                        retrato.TetoSecundarias, retrato.Maximo,
                        completas, validades, segundoPlano,
                        cancelamento, confirmarLote, progressoConta);
                }
            }
            catch (ErroPersistencia erroPersistencia)
            {
                importacao.Persistiu = false;
                falhaConta = erroPersistencia.Message +
                    " O lote nao foi publicado na tela; toque em " +
                    "sincronizar de novo para retomar sem duplicar.";
                importacao.Avisos.Add(conta.Email + ": " + falhaConta);
            }
            catch (ErroRede erro)
            {
                falhaConta = "parou na etapa " + erro.Etapa + ": " + erro.Message;
                importacao.Avisos.Add(conta.Email + " " + falhaConta);
            }
            catch (Exception excecao)
            {
                falhaConta = ConexaoSegura.Descrever(excecao);
                importacao.Avisos.Add(conta.Email + ": " + falhaConta);
            }

            if (resultado != null)
            {
                importacao.Novas += resultado.Importadas;
                importacao.JaExistentes += resultado.JaExistentes;
                importacao.BaixadasCompletas += resultado.BaixadasCompletas;
                importacao.Gravadas += resultado.Gravadas;
                importacao.Relidas += resultado.Relidas;
                importacao.Pendentes += resultado.Pendentes;
                importacao.Falhas += resultado.Falhas;
                if (resultado.CaixaEntradaCompleta)
                    importacao.CaixaEntradaCompleta = true;
                if (!string.IsNullOrEmpty(resultado.PrimeiraFalha))
                {
                    importacao.Avisos.Add(conta.Email +
                        ": sincronizacao parcial. " + resultado.PrimeiraFalha);
                    importacao.FalhasPorConta.Add(conta.Email + ": " +
                        resultado.PrimeiraFalha);
                }
            }
            else
            {
                importacao.Falhas++;
                importacao.FalhasPorConta.Add(conta.Email + ": " + falhaConta);
            }

            // Marca de sincronizado, último erro e diagnóstico também
            // seguem a ordem, na fatia isolada desta conta.
            Estado candidato = await IsolamentoConta.ComEstadoAsync(() =>
                FusaoEstado.Clonar(estado));
            Conta contaCandidata = candidato.Contas
                .FirstOrDefault(c => c.Id == conta.Id);
            DateTime marcaEsperada = DateTime.MinValue;
            string resumoConta;
            if (resultado != null)
            {
                resumoConta = resultado.ResumoDiagnostico();
                if (contaCandidata != null)
                {
                    if (resultado.CaixaEntradaCompleta)
                    {
                        marcaEsperada = DateTime.UtcNow;
                        contaCandidata.UltimaSincronizacaoUtc = marcaEsperada;
                        contaCandidata.UltimoErro = resultado.PrimeiraFalha ?? "";
                    }
                    else
                    {
                        contaCandidata.UltimoErro =
                            string.IsNullOrEmpty(resultado.PrimeiraFalha)
                                ? "Caixa de entrada incompleta no escopo: " +
                                  resultado.Pendentes +
                                  " pendente(s). Sincronize de novo para retomar."
                                : resultado.PrimeiraFalha;
                    }
                    contaCandidata.Revisao = candidato.Revisao + 1;
                    contaCandidata.AtualizadoUtc = DateTime.UtcNow;
                    IdentidadeConta.AtualizarChave(contaCandidata);
                }
            }
            else
            {
                resumoConta = "Servidor/login nao confirmados; " +
                    "baixadas completas 0 neste trecho; gravadas 0; " +
                    "relidas 0; falha: " + falhaConta;
                if (contaCandidata != null)
                {
                    contaCandidata.UltimoErro = falhaConta;
                    contaCandidata.Revisao = candidato.Revisao + 1;
                    contaCandidata.AtualizadoUtc = DateTime.UtcNow;
                    IdentidadeConta.AtualizarChave(contaCandidata);
                }
            }
            string resumoVisivel = await IsolamentoConta.ComEstadoAsync(() =>
                Consistencia.ResumoVisivel(estado,
                    estado.Contas.FirstOrDefault(c => c.Id == contaId)));
            diagnosticos.Add(conta.Email + " - " + resumoConta +
                "; " + resumoVisivel + ".");
            importacao.ResumosPorConta.Add(conta.Email + " - " + resumoConta);
            candidato.DiagnosticoUltimaSincronizacao =
                DateTime.Now.ToString("dd/MM/yyyy HH:mm") + "\n" +
                string.Join("\n", diagnosticos.ToArray());
            try
            {
                await OrdemSincronizacao.PublicarCandidatoAsync(
                    estado, candidato,
                    c => persistencia.SalvarAsync(c),
                    () => persistencia.RelerParaConfirmacaoAsync(),
                    conta.Id, marcaEsperada);
            }
            catch (Exception excecaoPublicar)
            {
                importacao.Persistiu = false;
                importacao.Avisos.Add(conta.Email +
                    ": nao consegui gravar/reler a marca da " +
                    "sincronizacao (" +
                    ConexaoSegura.Descrever(excecaoPublicar) +
                    "). Lotes ja confirmados continuam no espelho; " +
                    "a conta nao foi marcada como sincronizada " +
                    "nesta tentativa.");
            }
        }

        // Registro da tarefa: remove a anterior, respeita ajuste e permissão,
        // TimeTrigger com mínimo do sistema e condição de internet disponível.
        public static async Task<string> RegistrarTarefaAsync(Estado estado)
        {
            try
            {
                foreach (KeyValuePair<Guid, IBackgroundTaskRegistration> par in
                         BackgroundTaskRegistration.AllTasks)
                {
                    if (par.Value.Name == NomeTarefa)
                        par.Value.Unregister(true);
                }
                if (!estado.Ajustes.SincronizacaoSegundoPlano)
                    return "Sincronizacao em segundo plano desligada.";
                BackgroundAccessStatus acesso =
                    await BackgroundExecutionManager.RequestAccessAsync();
                if (acesso == BackgroundAccessStatus.DeniedByUser ||
                    acesso == BackgroundAccessStatus.DeniedBySystemPolicy)
                    return "O Windows negou tarefas em segundo plano para o CorreioX " +
                           "(" + acesso + "). A sincronizacao manual continua funcionando.";

                int intervalo = estado.Ajustes.IntervaloSegundoPlanoMinutos;
                if (intervalo < 15) intervalo = 15;
                BackgroundTaskBuilder construtor = new BackgroundTaskBuilder();
                construtor.Name = NomeTarefa;
                // Sem TaskEntryPoint: tarefa no mesmo processo (14393+),
                // tratada em App.OnBackgroundActivated.
                construtor.SetTrigger(new TimeTrigger((uint)intervalo, false));
                construtor.AddCondition(new SystemCondition(
                    SystemConditionType.InternetAvailable));
                construtor.IsNetworkRequested = true;
                construtor.Register();
                return "Segundo plano registrado: a cada " + intervalo +
                       " minutos no minimo, com internet. O Windows decide o horario exato.";
            }
            catch (Exception excecao)
            {
                return "Nao consegui registrar o segundo plano: " +
                       ConexaoSegura.Descrever(excecao) +
                       " A sincronizacao manual continua funcionando.";
            }
        }

        // Segundo plano com limite curto próprio: carrega fundindo, limpa
        // demonstração antiga e sincroniza; cancelamento para no checkpoint.
        public static async Task ExecutarSegundoPlanoAsync(CancellationToken cancelamento)
        {
            Persistencia persistencia = new Persistencia();
            string operacao = Guid.NewGuid().ToString("N");
            try
            {
                await persistencia.RegistrarEventoAsync(
                    "segundo-plano-iniciado", operacao, "", "", 0);
            }
            catch (Exception) { }
            Estado estado = await persistencia.CarregarAsync();
            estado.GarantirListas();
            LimparDemonstracao(estado);
            // Conta pode ter sido configurada enquanto este contexto lia:
            // reler fundindo antes de decidir que não há conta. A
            // recarga/fusão é mantida (a 0.2.8 a removeu: regressão
            // recusada); a otimização é só não reler tudo de novo quando
            // já há conta, porque SincronizarTodasAsync recarrega
            // fundindo antes de tocar em qualquer caixa.
            if (estado.Contas.Count == 0 &&
                estado.Ajustes.SincronizacaoSegundoPlano)
            {
                await persistencia.RecarregarMesclandoAsync(estado);
                LimparDemonstracao(estado);
            }
            if (!estado.Ajustes.SincronizacaoSegundoPlano || estado.Contas.Count == 0)
            {
                try
                {
                    await persistencia.RegistrarEventoAsync(
                        "segundo-plano-concluido", operacao, "",
                        "sem-conta-ou-desligado", estado.Revisao);
                }
                catch (Exception) { }
                return;
            }
            try
            {
                using (CancellationTokenSource limite =
                       CancellationTokenSource.CreateLinkedTokenSource(cancelamento))
                {
                    limite.CancelAfter(TimeSpan.FromSeconds(25));
                    await SincronizarTodasAsync(estado, persistencia, true, limite.Token);
                }
                await persistencia.RegistrarEventoAsync(
                    cancelamento.IsCancellationRequested
                        ? "segundo-plano-cancelado"
                        : "segundo-plano-concluido",
                    operacao, "", "contas=" + estado.Contas.Count,
                    estado.Revisao);
            }
            catch (Exception excecao)
            {
                try
                {
                    await persistencia.RegistrarEventoAsync(
                        "segundo-plano-cancelado", operacao, "",
                        "falha=" + excecao.GetType().Name,
                        estado.Revisao);
                }
                catch (Exception) { }
                throw;
            }
        }

        public static int LimparDemonstracao(Estado estado)
        {
            List<Mensagem> demonstracao = estado.Mensagens
                .Where(m => m.Demonstracao || m.ContaId == "demonstracao").ToList();
            foreach (Mensagem m in demonstracao)
            {
                FusaoEstado.RegistrarExclusao(estado.MensagensExcluidas,
                    FusaoEstado.ChaveMensagem(m), estado.Revisao + 1);
                FusaoEstado.RegistrarExclusao(estado.MensagensExcluidas,
                    m.IdLocal, estado.Revisao + 1);
                estado.Mensagens.Remove(m);
            }
            estado.Ajustes.MostrarDemonstracao = false;
            return demonstracao.Count;
        }
    }
}
