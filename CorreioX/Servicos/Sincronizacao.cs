// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Sincronizacao compartilhada entre tela e tarefa em segundo plano.
// Ordem obrigatoria (0.2.4): baixar mensagens completas -> gravar no
// espelho local criptografado -> reler e conferir -> so entao publicar
// lista/contadores/categorias/Recentes a partir do espelho relido.
// Segundo plano: tarefa no mesmo processo (piso 14393), TimeTrigger com
// minimo de 15 minutos do sistema e condicao de internet. O Windows decide
// quando executa; nao e push instantaneo nem garantia de horario.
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
        public string Diagnostico = "";
        // Falso quando algum lote nao foi gravado/relido: esse lote nao
        // foi publicado e a conta nao e marcada como sincronizada.
        public bool Persistiu = true;
        public bool CaixaEntradaCompleta;
    }

    public static class Sincronizacao
    {
        public const string NomeTarefa = "CorreioX.Sincronizacao";
        private static readonly SemaphoreSlim Trava = new SemaphoreSlim(1, 1);

        public static async Task<ResultadoImportacao> SincronizarTodasAsync(
            Estado estado, Persistencia persistencia, bool segundoPlano,
            CancellationToken? cancelamento,
            Action<ProgressoSincronizacao> progresso = null)
        {
            ResultadoImportacao importacao = new ResultadoImportacao();
            // Manual e segundo plano nunca competem: segundo plano coalesce
            // com a sincronizacao em andamento; toque manual espera a vez.
            if (segundoPlano)
            {
                if (!Trava.Wait(0))
                {
                    importacao.Diagnostico =
                        "Segundo plano coalescido com sincronizacao em andamento; " +
                        "nenhum estado foi tocado.";
                    return importacao;
                }
            }
            else
            {
                bool entrou;
                try
                {
                    entrou = cancelamento.HasValue
                        ? await Trava.WaitAsync(TimeSpan.FromSeconds(120),
                              cancelamento.Value)
                        : await Trava.WaitAsync(TimeSpan.FromSeconds(120));
                }
                catch (OperationCanceledException)
                {
                    importacao.Avisos.Add("Sincronizacao cancelada antes de comecar; " +
                        "conta e espelho intactos.");
                    return importacao;
                }
                if (!entrou)
                {
                    importacao.Avisos.Add("Outra sincronizacao nao terminou em 2 minutos; " +
                        "toque em sincronizar de novo.");
                    return importacao;
                }
            }
            try
            {
                // Estado velho em memoria funde com o disco antes de tocar
                // em qualquer conta: conta configurada depois da leitura
                // deste contexto entra na sincronizacao, nao some dela.
                await persistencia.RecarregarMesclandoAsync(estado);
            }
            catch (Exception excecaoRecarga)
            {
                Trava.Release();
                importacao.Persistiu = false;
                importacao.Avisos.Add("Nao consegui reler o espelho antes de sincronizar: " +
                    ConexaoSegura.Descrever(excecaoRecarga) +
                    " Conta e mensagens foram mantidas; toque em sincronizar de novo.");
                return importacao;
            }
            Consistencia.Reparar(estado);
            try
            {
                List<string> diagnosticos = new List<string>();
                HashSet<string> completasAntes = new HashSet<string>(
                    estado.Mensagens.Where(m => m.CorpoBaixado)
                        .Select(m => OrdemSincronizacao.Chave(m)));
                foreach (Conta conta in estado.Contas.ToList())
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
                    string segredo = persistencia.LerSegredo(conta.Id);
                    if (string.IsNullOrEmpty(segredo))
                    {
                        importacao.Avisos.Add(conta.Email +
                            ": sem senha no cofre do Windows. " +
                            "Abra Ajustes > conta e salve a senha de " +
                            "aplicativo de novo.");
                        diagnosticos.Add(conta.Email +
                            " - servidor nao alcancado: sem senha no cofre; " +
                            "baixadas 0; gravadas 0; relidas 0; pendentes " +
                            "desconhecidas; " +
                            Consistencia.ResumoVisivel(estado, conta) + ".");
                        continue;
                    }

                    // Confirmador transacional: a rede entrega o lote
                    // baixado; aqui ele e gravado criptografado, relido,
                    // conferido e so entao publicado no estado da tela.
                    ConfirmarLoteAsync confirmarLote = async lote =>
                    {
                        ResultadoConfirmacaoLote confirmacao =
                            await OrdemSincronizacao.ConfirmarAsync(
                                estado, lote,
                                c => persistencia.SalvarAsync(c),
                                () => persistencia.CarregarAsync());
                        return confirmacao;
                    };

                    ResultadoSincronizacao resultado = null;
                    string falhaConta = "";
                    try
                    {
                        if (conta.ProtocoloRecebimento == "pop3")
                        {
                            HashSet<string> completas =
                                OrdemSincronizacao.CompletasLocais(
                                    estado, conta.Id, "INBOX");
                            resultado = await Protocolos.SincronizarPop3Async(
                                conta, segredo, estado.Ajustes.TetoPorPasta,
                                completas, segundoPlano, cancelamento,
                                confirmarLote, progresso);
                        }
                        else
                        {
                            Dictionary<string, HashSet<string>> completas =
                                new Dictionary<string, HashSet<string>>(
                                    StringComparer.OrdinalIgnoreCase);
                            foreach (Pasta pasta in estado.Pastas
                                         .Where(p => p.ContaId == conta.Id))
                                completas[pasta.NomeServidor] =
                                    OrdemSincronizacao.CompletasLocais(
                                        estado, conta.Id, pasta.NomeServidor);
                            if (!completas.ContainsKey("INBOX"))
                                completas["INBOX"] =
                                    OrdemSincronizacao.CompletasLocais(
                                        estado, conta.Id, "INBOX");
                            Dictionary<string, long> validades =
                                new Dictionary<string, long>(
                                    StringComparer.OrdinalIgnoreCase);
                            foreach (Pasta pasta in estado.Pastas
                                         .Where(p => p.ContaId == conta.Id))
                                validades[pasta.NomeServidor] =
                                    pasta.UidValidade;
                            resultado = await Protocolos.SincronizarImapAsync(
                                conta, segredo, estado.Ajustes.TetoPorPasta,
                                completas, validades, segundoPlano,
                                cancelamento, confirmarLote, progresso);
                        }
                    }
                    catch (ErroPersistencia erroPersistencia)
                    {
                        // Lote baixado nao gravou/relêu: nao foi
                        // publicado, nao avanca nada e volta como
                        // faltante. Lotes anteriores confirmados ficam.
                        importacao.Persistiu = false;
                        falhaConta = erroPersistencia.Message +
                            " O lote nao foi publicado na tela; toque em " +
                            "sincronizar de novo para retomar sem duplicar.";
                        importacao.Avisos.Add(conta.Email + ": " + falhaConta);
                    }
                    catch (ErroRede erro)
                    {
                        falhaConta = "parou na etapa " + erro.Etapa + ": " +
                                     erro.Message;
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
                        importacao.BaixadasCompletas +=
                            resultado.BaixadasCompletas;
                        importacao.Gravadas += resultado.Gravadas;
                        importacao.Relidas += resultado.Relidas;
                        importacao.Pendentes += resultado.Pendentes;
                        importacao.Falhas += resultado.Falhas;
                        if (resultado.CaixaEntradaCompleta)
                            importacao.CaixaEntradaCompleta = true;
                        if (!string.IsNullOrEmpty(resultado.PrimeiraFalha))
                            importacao.Avisos.Add(conta.Email +
                                ": sincronizacao parcial. " +
                                resultado.PrimeiraFalha);
                    }
                    else
                    {
                        importacao.Falhas++;
                    }

                    // Marca de sincronizado, ultimo erro e diagnostico
                    // tambem seguem a ordem: candidato -> gravar
                    // criptografado -> reler -> publicar. Horario so
                    // avanca com a caixa de entrada completa no escopo.
                    Conta contaAtual = estado.Contas
                        .FirstOrDefault(c => c.Id == conta.Id) ?? conta;
                    Estado candidato = FusaoEstado.Clonar(estado);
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
                                contaCandidata.UltimaSincronizacaoUtc =
                                    marcaEsperada;
                                contaCandidata.UltimoErro =
                                    resultado.PrimeiraFalha ?? "";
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
                        }
                    }
                    diagnosticos.Add(conta.Email + " - " + resumoConta +
                        "; " + Consistencia.ResumoVisivel(estado, contaAtual) +
                        ".");
                    candidato.DiagnosticoUltimaSincronizacao =
                        DateTime.Now.ToString("dd/MM/yyyy HH:mm") + "\n" +
                        string.Join("\n", diagnosticos.ToArray());
                    try
                    {
                        await OrdemSincronizacao.PublicarCandidatoAsync(
                            estado, candidato,
                            c => persistencia.SalvarAsync(c),
                            () => persistencia.CarregarAsync(),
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

                importacao.Diagnostico =
                    string.Join("\n", diagnosticos.ToArray());
                // Mais recente nova publicada (para toast), a partir do
                // espelho ja relido/publicado.
                importacao.MaisRecenteNova = estado.Mensagens
                    .Where(m => m.CorpoBaixado &&
                        !completasAntes.Contains(
                            OrdemSincronizacao.Chave(m)))
                    .OrderByDescending(m => m.DataUtc)
                    .FirstOrDefault();
                if (importacao.Novas > 0 && estado.Ajustes.Notificacoes)
                    Notificacoes.AvisarNovas(importacao.Novas,
                        importacao.MaisRecenteNova);
                List<Mensagem> naoLidas = estado.Mensagens
                    .Where(m => !m.Lida && m.CorpoBaixado)
                    .OrderByDescending(m => m.DataUtc).ToList();
                Notificacoes.AtualizarBloco(naoLidas.Count,
                    naoLidas.Count > 0 ? naoLidas[0] : null);
                return importacao;
            }
            finally
            {
                Trava.Release();
            }
        }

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

        public static async Task ExecutarSegundoPlanoAsync(CancellationToken cancelamento)
        {
            Persistencia persistencia = new Persistencia();
            Estado estado = await persistencia.CarregarAsync();
            estado.GarantirListas();
            LimparDemonstracao(estado);
            // Conta pode ter sido configurada enquanto este contexto lia:
            // reler fundindo antes de decidir que nao ha conta.
            await persistencia.RecarregarMesclandoAsync(estado);
            LimparDemonstracao(estado);
            if (!estado.Ajustes.SincronizacaoSegundoPlano || estado.Contas.Count == 0)
                return;
            using (CancellationTokenSource limite =
                   CancellationTokenSource.CreateLinkedTokenSource(cancelamento))
            {
                limite.CancelAfter(TimeSpan.FromSeconds(25));
                await SincronizarTodasAsync(estado, persistencia, true, limite.Token);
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
