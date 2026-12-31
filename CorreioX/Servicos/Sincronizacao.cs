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
            CancellationToken? cancelamento)
        {
            ResultadoImportacao importacao = new ResultadoImportacao();
            if (!await Trava.WaitAsync(0))
            {
                importacao.Avisos.Add("Ja ha uma sincronizacao em andamento; esta foi ignorada.");
                return importacao;
            }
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
                        ResultadoSincronizacao resultado =
                            conta.ProtocoloRecebimento == "pop3"
                                ? await Protocolos.SincronizarPop3Async(conta, segredo, teto)
                                : await Protocolos.SincronizarImapAsync(conta, segredo, teto,
                                    conhecidas, segundoPlano, cancelamento);

                        // Pastas: preserva MaiorUid/UIDVALIDITY conhecidos.
                        foreach (Pasta novaPasta in resultado.Pastas)
                        {
                            Pasta antiga;
                            if (conhecidas.TryGetValue(novaPasta.NomeServidor, out antiga) &&
                                antiga.UidValidade == novaPasta.UidValidade &&
                                antiga.MaiorUid > novaPasta.MaiorUid)
                                novaPasta.MaiorUid = antiga.MaiorUid;
                        }
                        if (!segundoPlano)
                        {
                            estado.Pastas.RemoveAll(p => p.ContaId == conta.Id);
                            estado.Pastas.AddRange(resultado.Pastas);
                        }
                        else
                        {
                            foreach (Pasta novaPasta in resultado.Pastas)
                            {
                                estado.Pastas.RemoveAll(p => p.ContaId == conta.Id &&
                                    p.NomeServidor == novaPasta.NomeServidor);
                                estado.Pastas.Add(novaPasta);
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
                                if (string.IsNullOrEmpty(existente.IdMensagem))
                                    existente.IdMensagem = nova.IdMensagem;
                            }
                        }
                        resultado.Importadas = novasConta;
                        resultado.JaExistentes = existentesConta;
                        importacao.JaExistentes += existentesConta;
                        diagnosticos.Add(conta.Email + " - " + resultado.ResumoDiagnostico());
                        if (!string.IsNullOrEmpty(resultado.PrimeiraFalha))
                            importacao.Avisos.Add(conta.Email + ": sincronizacao parcial. " +
                                resultado.PrimeiraFalha);
                        conta.UltimaSincronizacaoUtc = DateTime.UtcNow;
                        conta.UltimoErro = resultado.PrimeiraFalha ?? "";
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
                            estado.Mensagens.Remove(velha);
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
            int removidas = estado.Mensagens.RemoveAll(m => m.Demonstracao ||
                m.ContaId == "demonstracao");
            estado.Ajustes.MostrarDemonstracao = false;
            return removidas;
        }
    }
}
