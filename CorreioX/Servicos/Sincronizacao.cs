// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Sincronizacao compartilhada entre tela e tarefa em segundo plano.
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
        public Mensagem MaisRecenteNova;
        public List<string> Avisos = new List<string>();
        public string Diagnostico = "";
        // Falso quando importou mas nao conseguiu gravar o espelho:
        // as mensagens ficam visiveis na sessao, mas a conta NAO e
        // marcada como sincronizada.
        public bool Persistiu = true;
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
                importacao.Avisos.Add("Nao consegui reler o espelho antes de sincronizar: " +
                    ConexaoSegura.Descrever(excecaoRecarga) +
                    " Conta e mensagens foram mantidas; toque em sincronizar de novo.");
                return importacao;
            }
            Consistencia.Reparar(estado);
            try
            {
                List<string> diagnosticos = new List<string>();
                // Retrato para desfazer a marca de sincronizado se a
                // gravacao do espelho falhar no fim.
                Dictionary<string, DateTime> sincronizacaoAnterior =
                    new Dictionary<string, DateTime>();
                Dictionary<string, string> erroAnterior =
                    new Dictionary<string, string>();
                foreach (Conta conta in estado.Contas)
                {
                    sincronizacaoAnterior[conta.Id] = conta.UltimaSincronizacaoUtc;
                    erroAnterior[conta.Id] = conta.UltimoErro ?? "";
                }
                DateTime atualizadoAnterior = estado.AtualizadoUtc;
                foreach (Conta conta in estado.Contas.ToList())
                {
                    if (cancelamento.HasValue && cancelamento.Value.IsCancellationRequested)
                    {
                        importacao.Avisos.Add("Limite de tempo atingido; mantive o que ja baixou.");
                        break;
                    }
                    string segredo = persistencia.LerSegredo(conta.Id);
                    if (string.IsNullOrEmpty(segredo))
                    {
                        importacao.Avisos.Add(conta.Email + ": sem senha no cofre do Windows. " +
                            "Abra Ajustes > conta e salve a senha de aplicativo de novo.");
                        continue;
                    }
                    try
                    {
                        Dictionary<string, Pasta> conhecidas =
                            new Dictionary<string, Pasta>(StringComparer.OrdinalIgnoreCase);
                        foreach (Pasta p in estado.Pastas.Where(p => p.ContaId == conta.Id))
                            conhecidas[p.NomeServidor] = p;

                        int teto = segundoPlano
                            ? Math.Min(20, estado.Ajustes.TetoPorPasta)
                            : estado.Ajustes.TetoPorPasta;
                        ProgressoSincronizacao ultimoProg = null;
                        Action<ProgressoSincronizacao> repassar = prog =>
                        {
                            ultimoProg = prog;
                            if (progresso != null) progresso(prog);
                        };
                        ResultadoSincronizacao resultado =
                            conta.ProtocoloRecebimento == "pop3"
                                ? await Protocolos.SincronizarPop3Async(conta, segredo, teto, repassar)
                                : await Protocolos.SincronizarImapAsync(conta, segredo, teto,
                                    conhecidas, segundoPlano, cancelamento, repassar);

                        // Pastas: preserva MaiorUid/UIDVALIDITY conhecidos.
                        foreach (Pasta novaPasta in resultado.Pastas)
                        {
                            Pasta antiga;
                            if (conhecidas.TryGetValue(novaPasta.NomeServidor, out antiga) &&
                                antiga.UidValidade == novaPasta.UidValidade &&
                                antiga.MaiorUid > novaPasta.MaiorUid)
                                novaPasta.MaiorUid = antiga.MaiorUid;
                        }
                        // Pastas fundem por uniao: falha/parcialidade nunca
                        // apaga pasta conhecida. So exclusao explicita da
                        // conta remove pastas.
                        foreach (Pasta novaPasta in resultado.Pastas)
                        {
                            novaPasta.Revisao = estado.Revisao + 1;
                            Pasta existentePasta = estado.Pastas.FirstOrDefault(p =>
                                p.ContaId == conta.Id &&
                                string.Equals(p.NomeServidor, novaPasta.NomeServidor,
                                    StringComparison.OrdinalIgnoreCase));
                            if (existentePasta == null)
                                estado.Pastas.Add(novaPasta);
                            else
                            {
                                existentePasta.NomeExibicao = novaPasta.NomeExibicao;
                                existentePasta.TotalServidor = novaPasta.TotalServidor;
                                if (existentePasta.UidValidade == novaPasta.UidValidade)
                                    existentePasta.MaiorUid = Math.Max(
                                        existentePasta.MaiorUid, novaPasta.MaiorUid);
                                else
                                {
                                    existentePasta.UidValidade = novaPasta.UidValidade;
                                    existentePasta.MaiorUid = novaPasta.MaiorUid;
                                }
                                existentePasta.Revisao = novaPasta.Revisao;
                            }
                        }

                        int novasConta = 0, existentesConta = 0;
                        foreach (Mensagem nova in resultado.Mensagens)
                        {
                            Mensagem existente = estado.Mensagens.FirstOrDefault(m =>
                                m.ContaId == nova.ContaId &&
                                m.PastaServidor == nova.PastaServidor &&
                                m.IdServidor == nova.IdServidor &&
                                nova.IdServidor.Length > 0);
                            if (existente == null)
                            {
                                Classificador.Aplicar(nova, estado);
                                nova.Revisao = estado.Revisao + 1;
                                nova.AtualizadoLocalUtc = DateTime.UtcNow;
                                estado.Mensagens.Add(nova);
                                novasConta++;
                                importacao.Novas++;
                                if (importacao.MaisRecenteNova == null ||
                                    nova.DataUtc > importacao.MaisRecenteNova.DataUtc)
                                    importacao.MaisRecenteNova = nova;
                            }
                            else
                            {
                                existentesConta++;
                                existente.Lida = nova.Lida;
                                existente.Assunto = nova.Assunto;
                                existente.Remetente = nova.Remetente;
                                existente.RemetenteEmail = nova.RemetenteEmail;
                                existente.DataUtc = nova.DataUtc;
                                existente.PastaServidor = nova.PastaServidor;
                                existente.Revisao = estado.Revisao + 1;
                                existente.AtualizadoLocalUtc = DateTime.UtcNow;
                                if (string.IsNullOrEmpty(existente.IdMensagem))
                                    existente.IdMensagem = nova.IdMensagem;
                                if (string.IsNullOrEmpty(existente.Categoria))
                                    Classificador.Aplicar(existente, estado);
                            }
                        }
                        resultado.Importadas = novasConta;
                        resultado.JaExistentes = existentesConta;
                        if (ultimoProg != null)
                        {
                            ultimoProg.Etapa = "Importando para o espelho";
                            ultimoProg.Importadas = novasConta;
                            ultimoProg.JaExistentes = existentesConta;
                            ultimoProg.Falhas = resultado.FalhasParsing;
                            if (progresso != null) progresso(ultimoProg);
                        }
                        importacao.JaExistentes += existentesConta;
                        Consistencia.Reparar(estado);
                        diagnosticos.Add(conta.Email + " - " + resultado.ResumoDiagnostico() +
                            "; " + Consistencia.ResumoVisivel(estado, conta));
                        if (!string.IsNullOrEmpty(resultado.PrimeiraFalha))
                            importacao.Avisos.Add(conta.Email + ": sincronizacao parcial. " +
                                resultado.PrimeiraFalha);
                        if (resultado.CaixaEntradaOk)
                        {
                            conta.UltimaSincronizacaoUtc = DateTime.UtcNow;
                            conta.Revisao = estado.Revisao + 1;
                            conta.AtualizadoUtc = DateTime.UtcNow;
                            conta.UltimoErro = resultado.PrimeiraFalha ?? "";
                        }
                        else
                        {
                            conta.UltimoErro = string.IsNullOrEmpty(resultado.PrimeiraFalha)
                                ? "Caixa de entrada nao foi sincronizada."
                                : resultado.PrimeiraFalha;
                            importacao.Avisos.Add(conta.Email +
                                ": caixa de entrada nao sincronizou. " + conta.UltimoErro);
                        }
                        // Grava ja por conta: pasta/conta seguinte lenta nao
                        // pode segurar a marca nem as mensagens desta conta.
                        estado.AtualizadoUtc = DateTime.UtcNow;
                        if (ultimoProg != null)
                        {
                            ultimoProg.Etapa = "Salvando espelho local";
                            if (progresso != null) progresso(ultimoProg);
                        }
                        await persistencia.SalvarAsync(estado);
                        if (ultimoProg != null)
                        {
                            ultimoProg.Etapa = "Espelho salvo";
                            if (progresso != null) progresso(ultimoProg);
                        }
                    }
                    catch (ErroRede erro)
                    {
                        conta.UltimoErro = erro.Message;
                        importacao.Avisos.Add(conta.Email + " parou na etapa " +
                            erro.Etapa + ": " + erro.Message);
                        diagnosticos.Add(conta.Email + " - falhou na etapa " + erro.Etapa +
                            ": " + erro.Message);
                    }
                    catch (Exception excecao)
                    {
                        conta.UltimoErro = ConexaoSegura.Descrever(excecao);
                        importacao.Avisos.Add(conta.Email + ": " + conta.UltimoErro);
                        diagnosticos.Add(conta.Email + " - falhou: " + conta.UltimoErro);
                    }
                }
                importacao.Diagnostico = string.Join("\n", diagnosticos.ToArray());
                estado.DiagnosticoUltimaSincronizacao =
                    DateTime.Now.ToString("dd/MM/yyyy HH:mm") + "\n" + importacao.Diagnostico;

                foreach (Conta conta in estado.Contas)
                {
                    List<Mensagem> daConta = estado.Mensagens
                        .Where(m => m.ContaId == conta.Id && !m.Favorita)
                        .OrderByDescending(m => m.DataUtc).ToList();
                    if (daConta.Count > 1000)
                        foreach (Mensagem velha in daConta.Skip(1000))
                        {
                            FusaoEstado.RegistrarExclusao(
                                estado.MensagensExcluidas,
                                FusaoEstado.ChaveMensagem(velha),
                                estado.Revisao + 1);
                            estado.Mensagens.Remove(velha);
                        }
                }
                estado.AtualizadoUtc = DateTime.UtcNow;
                try
                {
                    await persistencia.SalvarAsync(estado);
                }
                catch (Exception excecaoSalvar)
                {
                    // Importou, mas nao gravou: mensagens continuam
                    // visiveis nesta sessao e a proxima sincronizacao
                    // baixa de novo o que faltar, porque a marca de
                    // sincronizado volta ao valor anterior.
                    importacao.Persistiu = false;
                    foreach (Conta conta in estado.Contas)
                    {
                        DateTime anterior;
                        if (sincronizacaoAnterior.TryGetValue(conta.Id, out anterior))
                            conta.UltimaSincronizacaoUtc = anterior;
                        string erroAntes;
                        if (erroAnterior.TryGetValue(conta.Id, out erroAntes))
                            conta.UltimoErro = erroAntes;
                    }
                    estado.AtualizadoUtc = atualizadoAnterior;
                    string detalhe = excecaoSalvar is ErroPersistencia
                        ? excecaoSalvar.Message
                        : "Nao consegui salvar o espelho local: " +
                          ConexaoSegura.Descrever(excecaoSalvar);
                    importacao.Avisos.Add(detalhe +
                        " As mensagens importadas continuam visiveis nesta sessao, " +
                        "mas a conta nao foi marcada como sincronizada.");
                    importacao.Diagnostico += "\nGravacao do espelho: FALHOU. " + detalhe;
                    return importacao;
                }

                // Conferencia ponta a ponta: reler do disco e comparar com
                // o que a tela vai mostrar. Diagnostico certo = numeros batem.
                try
                {
                    Estado relido = await persistencia.CarregarAsync();
                    relido.GarantirListas();
                    Consistencia.Reparar(relido);
                    foreach (Conta conta in estado.Contas)
                    {
                        Conta contaRelida = relido.Contas.FirstOrDefault(c => c.Id == conta.Id);
                        string resumo = Consistencia.ResumoVisivel(relido, contaRelida);
                        importacao.Diagnostico += "\nConferencia no espelho gravado (" +
                            conta.Email + "): " + resumo + ".";
                        int recentesTela = Consistencia.TotalVisivel(estado, "recentes", "", "");
                        int recentesDisco = Consistencia.TotalVisivel(relido, "recentes", "", "");
                        if (relido.Contas.Count < estado.Contas.Count)
                            importacao.Avisos.Add(
                                "Conferencia: conta ausente no espelho gravado; " +
                                "a fusao da proxima abertura a recupera das copias.");
                        if (recentesTela != recentesDisco ||
                            (contaRelida != null &&
                             contaRelida.UltimaSincronizacaoUtc < conta.UltimaSincronizacaoUtc))
                            importacao.Avisos.Add(conta.Email +
                                ": espelho gravado nao confere com a tela (Recentes tela " +
                                recentesTela + ", disco " + recentesDisco +
                                "). Toque em sincronizar de novo.");
                    }
                    estado.DiagnosticoUltimaSincronizacao =
                        DateTime.Now.ToString("dd/MM/yyyy HH:mm") + "\n" + importacao.Diagnostico;
                    await persistencia.SalvarAsync(estado);
                }
                catch (Exception excecaoConferencia)
                {
                    importacao.Avisos.Add("Nao consegui conferir o espelho gravado: " +
                        ConexaoSegura.Descrever(excecaoConferencia));
                }
                if (importacao.Novas > 0 && estado.Ajustes.Notificacoes)
                    Notificacoes.AvisarNovas(importacao.Novas, importacao.MaisRecenteNova);
                List<Mensagem> naoLidas = estado.Mensagens.Where(m => !m.Lida)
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
