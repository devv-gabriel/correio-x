// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: gravação atômica do arquivo local sem depender de API do Windows,
// testável com armazenamento simulado.
// Entradas: bytes já cifrados, nomes lógicos
// (principal/reserva/temporário/trava) e assinatura esperada.
// Saídas: candidatos lidos para fusão, nova assinatura do principal e
// ErroPersistencia com etapa e próxima ação.
// Invariantes: em nenhum instante o único espelho válido some; renomear só
// para destino ausente, sem ReplaceExisting.
// Limites: trava de processo mais trava de arquivo com batimento; temporário
// único por salvamento, conferido após gravar.
// Falhas (0.3.1): "arquivo ja existe" (0x800700B7) nunca derruba leitura
// nem salvar conta: trava ocupada/orfa, quarentena repetida e destino de
// renomeacao existente sao recuperaveis, com nomes unicos e preservacao.
// acesso negado/arquivo em uso tem nova tentativa curta; conflito de
// assinatura recusa em vez de sobrescrever mudança alheia. Cópia ilegível
// indicada pela guarda de leitura vai para quarentena (renomeada), nunca
// apagada em silêncio; journal ilegível pode ser rotacionado assim antes
// da troca, preservando a evidência (0.2.9).
//
// Gravação atômica do espelho local, sem depender de API do Windows:
// a lógica fica separada para ser testada com armazenamento simulado
// (acesso negado transitório, salvamentos concorrentes, falha no meio
// da troca, temporário órfão e recuperação da reserva).
//
// Correção da 0.2.1: até a 0.2.0 cada salvamento usava o MESMO nome
// temporário, sem nenhuma trava, e trocava o arquivo com
// RenameAsync/CopyAsync ReplaceExisting sobre destino existente.
// Salvamentos concorrentes (tela, rascunho automático, suspensão do
// app e tarefa em segundo plano) colidiam no mesmo temporário e na
// mesma reserva, e o Windows 10 Mobile respondia acesso negado
// (0x80070005). Agora:
//  - trava de processo + trava de arquivo com prazo (exclusão mútua
//    entre tela, sincronização manual e segundo plano);
//  - temporário único por salvamento, conferido após gravar;
//  - troca somente por renomear para destino AUSENTE (sem
//    ReplaceExisting), com a reserva guardando o estado anterior bom;
//  - nova tentativa curta com espera crescente para acesso
//    negado/arquivo em uso;
//  - em nenhum instante o único espelho válido some: antes da troca
//    vale o principal, durante a troca vale a reserva (e o
//    temporário novo), depois vale o principal novo;
//  - se o arquivo mudou desde a leitura desta instância, o
//    salvamento é recusado em vez de sobrescrever mudança alheia.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CorreioX.Servicos
{
    /// <summary>Operações mínimas de arquivo na pasta local do app.</summary>
    public interface IArmazenamentoLocal
    {
        /// <summary>Bytes do arquivo, ou null se não existe.</summary>
        Task<byte[]> LerAsync(string nome);
        /// <summary>Cria arquivo novo (falha se já existir) e grava.</summary>
        Task GravarNovoAsync(string nome, byte[] dados);
        /// <summary>Renomeia para destino que NAO existe.</summary>
        Task RenomearAsync(string origem, string destino);
        /// <summary>Apaga se existir; ausência não é erro.</summary>
        Task ApagarAsync(string nome);
        Task<bool> ExisteAsync(string nome);
        Task<DateTime?> ModificadoUtcAsync(string nome);
        Task<List<string>> ListarAsync(string prefixo);
    }

    /// <summary>Erro de persistência com etapa e próxima ação, sem segredo.</summary>
    public sealed class ErroPersistencia : Exception
    {
        public string Etapa { get; private set; }
        public string ArquivoLogico { get; private set; }

        public ErroPersistencia(string etapa, string arquivoLogico, string motivo,
            string proximaAcao, Exception interna)
            : base("Nao consegui salvar o espelho local (etapa " + etapa +
                   ", arquivo " + arquivoLogico + "): " + motivo + " " + proximaAcao,
                   interna)
        {
            Etapa = etapa;
            ArquivoLogico = arquivoLogico;
        }
    }

    /// <summary>
    /// Opções de preservação decididas pela guarda de leitura (0.2.9).
    /// produzirDados roda dentro da trava e pode preencher estes campos
    /// depois de classificar as cópias existentes; o gravador só os lê
    /// depois que produzirDados devolve os bytes, antes de qualquer
    /// etapa destrutiva (apagar reserva, limpar temporários, trocar).
    /// </summary>
    public sealed class OpcoesGravacao
    {
        // Nomes existentes ilegíveis: renomear para quarentena
        // (nome + ".ilegivel-...") em vez de apagar. Vale para reserva e
        // temporários; principal ilegível já é preservado ao virar reserva.
        public HashSet<string> PreservarIlegiveis = new HashSet<string>();
        // Listagem de temporários falhou na guarda: não limpar nenhum
        // temporário nesta gravação (um deles pode ser evidência).
        public bool PreservarTemporarios;
        // Rotacionar antes da troca (journal ilegível sem cópia válida):
        // estes arquivos existentes são renomeados para quarentena e o
        // novo principal nasce limpo, sem apagar a evidência.
        public List<string> RotacionarAntes = new List<string>();
    }

    public static class GravadorEstado
    {
        public const string NomePrincipal = "correiox-estado.bin";
        public const string NomeReserva = "correiox-estado.reserva";
        public const string PrefixoTemporario = "correiox-estado.tmp-";
        public const string NomeTrava = "correiox-estado.trava";

        // Ajustáveis nos testes sintéticos; valores reais são curtos.
        public static int EsperaMaximaTravaMs = 30000;
        public static int IntervaloBatimentoMs = 10000;
        public static int TravaOrfaSegundos = 30;
        public static Func<int, Task> Esperar = ms => Task.Delay(ms);

        private static readonly SemaphoreSlim TravaProcesso = new SemaphoreSlim(1, 1);
        private static readonly int[] EsperasRetryMs = { 100, 250, 500, 1000, 2000 };

        // Assinatura barata (tamanho mais hash) só para detectar troca do
        // arquivo entre leitura e salvamento; não é prova criptográfica.
        /// <summary>Assinatura barata para detectar mudança do arquivo.</summary>
        public static string Assinatura(byte[] dados)
        {
            if (dados == null) return "";
            ulong hash = 14695981039346656037UL;
            foreach (byte b in dados)
            {
                hash ^= b;
                hash *= 1099511628211UL;
            }
            return dados.Length + ":" + hash.ToString("x16");
        }

        public sealed class CandidatoEstado
        {
            public string Nome;
            public byte[] Dados;
            // Preenchido quando o arquivo existe mas não pode ser lido:
            // leitura falha nunca pode virar "arquivo ausente/estado vazio".
            public string ErroLeitura;
        }

        /// <summary>
        /// Lê TODOS os candidatos (principal, reserva e temporários) sob a
        /// trava, para o chamador fundir as cópias em vez de escolher a
        /// primeira válida e descartar conta que só existe em outra cópia.
        /// </summary>
        public static Task<List<CandidatoEstado>> CarregarCandidatosAsync(
            IArmazenamentoLocal armazenamento)
        {
            return CarregarCandidatosAsync(armazenamento, NomePrincipal,
                NomeReserva, PrefixoTemporario, NomeTrava);
        }

        public static async Task<List<CandidatoEstado>> CarregarCandidatosAsync(
            IArmazenamentoLocal armazenamento, string nomePrincipal,
            string nomeReserva, string prefixoTemporario, string nomeTrava)
        {
            await TravaProcesso.WaitAsync();
            try
            {
                return await ComTravaLeituraAsync(armazenamento, nomeTrava, async () =>
                {
                    List<string> nomes = new List<string> { nomePrincipal, nomeReserva };
                    try
                    {
                        // Recuperacao (0.3.1): quarentena tambem e copia
                        // candidata. Conta que so sobrou num arquivo
                        // ".ilegivel-..." valido volta para a tela e
                        // volta a sincronizar, sem readicionar do zero.
                        List<string> temporarios =
                            await armazenamento.ListarAsync(prefixoTemporario);
                        temporarios.AddRange(await armazenamento.ListarAsync(
                            nomePrincipal + ".ilegivel-"));
                        temporarios.AddRange(await armazenamento.ListarAsync(
                            nomeReserva + ".ilegivel-"));
                        temporarios.Sort(StringComparer.OrdinalIgnoreCase);
                        nomes.AddRange(temporarios);
                    }
                    catch (Exception excecaoListar)
                    {
                        // Sem listar temporários a leitura está incompleta;
                        // o chamador precisa saber, não publicar vazio.
                        List<CandidatoEstado> incompleto =
                            new List<CandidatoEstado>();
                        incompleto.Add(new CandidatoEstado
                        {
                            Nome = prefixoTemporario + "*",
                            ErroLeitura = Descrever(excecaoListar)
                        });
                        foreach (string nome in nomes)
                            incompleto.Add(await LerCandidatoAsync(
                                armazenamento, nome));
                        return incompleto;
                    }
                    List<CandidatoEstado> candidatos = new List<CandidatoEstado>();
                    foreach (string nome in nomes)
                    {
                        CandidatoEstado candidato =
                            await LerCandidatoAsync(armazenamento, nome);
                        if (candidato != null) candidatos.Add(candidato);
                    }
                    return candidatos;
                });
            }
            finally { TravaProcesso.Release(); }
        }

        /// <summary>
        /// Lê um único arquivo sob as mesmas travas do salvamento
        /// (confirmação leve 0.2.9: reler só o principal gravado, sem
        /// ler reserva/temporários/registro/journal). Devolve candidato
        /// com ErroLeitura se existir e não puder ser lido, ou null se
        /// estiver ausente; quem chama decide o fallback completo.
        /// </summary>
        public static async Task<CandidatoEstado> LerArquivoAsync(
            IArmazenamentoLocal armazenamento, string nome, string nomeTrava)
        {
            await TravaProcesso.WaitAsync();
            try
            {
                return await ComTravaLeituraAsync(armazenamento, nomeTrava,
                    () => LerCandidatoAsync(armazenamento, nome));
            }
            finally { TravaProcesso.Release(); }
        }

        private static async Task<CandidatoEstado> LerCandidatoAsync(
            IArmazenamentoLocal armazenamento, string nome)
        {
            try
            {
                byte[] dados = await armazenamento.LerAsync(nome);
                if (dados == null) return null; // realmente ausente
                if (dados.Length == 0)
                    return new CandidatoEstado
                    {
                        Nome = nome, Dados = dados,
                        ErroLeitura = "arquivo vazio"
                    };
                return new CandidatoEstado { Nome = nome, Dados = dados };
            }
            catch (Exception excecao)
            {
                return new CandidatoEstado
                {
                    Nome = nome, ErroLeitura = Descrever(excecao)
                };
            }
        }

        /// <summary>
        /// Carrega o primeiro candidato que o chamador aceitar
        /// (principal, reserva, temporários do mais novo ao mais velho).
        /// Devolve o nome lógico usado, ou null se nenhum serviu.
        /// </summary>
        public static async Task<string> CarregarAsync(IArmazenamentoLocal armazenamento,
            Func<byte[], Task<bool>> aceitar)
        {
            await TravaProcesso.WaitAsync();
            try
            {
                return await ComTravaLeituraAsync(armazenamento, NomeTrava, async () =>
                {
                    List<string> candidatos = new List<string> { NomePrincipal, NomeReserva };
                    List<string> temporarios = await armazenamento.ListarAsync(PrefixoTemporario);
                    List<KeyValuePair<DateTime, string>> ordenados =
                        new List<KeyValuePair<DateTime, string>>();
                    foreach (string nome in temporarios)
                    {
                        DateTime? modificado = await armazenamento.ModificadoUtcAsync(nome);
                        ordenados.Add(new KeyValuePair<DateTime, string>(
                            modificado ?? DateTime.MinValue, nome));
                    }
                    ordenados.Sort((a, b) => b.Key.CompareTo(a.Key));
                    foreach (KeyValuePair<DateTime, string> par in ordenados)
                        candidatos.Add(par.Value);

                    foreach (string nome in candidatos)
                    {
                        byte[] dados;
                        try { dados = await armazenamento.LerAsync(nome); }
                        catch (Exception) { continue; }
                        if (dados == null || dados.Length == 0) continue;
                        if (await aceitar(dados)) return nome;
                    }
                    return null;
                });
            }
            finally { TravaProcesso.Release(); }
        }

        /// <summary>
        /// Salva com exclusão mútua e troca atômica compatível com o
        /// Windows 10 Mobile. produzirDados roda dentro da trava, para
        /// serializar um retrato coerente do estado. assinaturaEsperada
        /// é a assinatura do principal quando esta instância leu/salvou
        /// por último ("" = não existia, null = não conferir).
        /// Devolve a assinatura do novo principal.
        /// </summary>
        public static Task<string> SalvarAsync(IArmazenamentoLocal armazenamento,
            Func<Task<byte[]>> produzirDados, string assinaturaEsperada)
        {
            return SalvarAsync(armazenamento, produzirDados, assinaturaEsperada,
                NomePrincipal, NomeReserva, PrefixoTemporario, NomeTrava);
        }

        public static Task<string> SalvarAsync(IArmazenamentoLocal armazenamento,
            Func<Task<byte[]>> produzirDados, string assinaturaEsperada,
            string nomePrincipal, string nomeReserva,
            string prefixoTemporario, string nomeTrava)
        {
            return SalvarAsync(armazenamento, produzirDados, assinaturaEsperada,
                nomePrincipal, nomeReserva, prefixoTemporario, nomeTrava, null);
        }

        public static async Task<string> SalvarAsync(IArmazenamentoLocal armazenamento,
            Func<Task<byte[]>> produzirDados, string assinaturaEsperada,
            string nomePrincipal, string nomeReserva,
            string prefixoTemporario, string nomeTrava, OpcoesGravacao opcoes)
        {
            await TravaProcesso.WaitAsync();
            try
            {
                return await ComTravaArquivoAsync(armazenamento, nomeTrava, async () =>
                {
                    // Conflito: outra instância (segundo plano) gravou
                    // depois da nossa leitura. Recusar e melhor que
                    // sobrescrever a mudança dela com estado velho.
                    if (assinaturaEsperada != null)
                    {
                        byte[] atual = await LerComRetryAsync(armazenamento, nomePrincipal);
                        if (Assinatura(atual) != assinaturaEsperada)
                            throw new ErroPersistencia("conflito", nomePrincipal,
                                "o espelho foi atualizado por outra sincronizacao " +
                                "enquanto esta trabalhava.",
                                "Toque em sincronizar de novo; nada foi sobrescrito.", null);
                    }

                    byte[] dados = await produzirDados();
                    if (dados == null || dados.Length == 0)
                        throw new ErroPersistencia("serializacao", nomePrincipal,
                            "o estado serializado veio vazio.",
                            "Feche e abra o app e tente sincronizar de novo.", null);

                    // Rotação preservando evidência (journal ilegível sem
                    // cópia válida): renomear para quarentena antes de
                    // qualquer troca; nada é apagado em silêncio.
                    if (opcoes != null)
                    {
                        foreach (string nomeRotacionar in opcoes.RotacionarAntes)
                            await QuarentenarAsync(armazenamento, nomeRotacionar);
                    }

                    // Nunca apagar temporários antes da troca: se o
                    // processo morrer aqui, um temporário pode ser a
                    // única cópia válida (conta só nele). Limpeza só
                    // depois que o novo principal estiver confirmado.
                    string temporario = null;
                    try
                    {
                        // Nome unico por tentativa: colisao de temporario
                        // nao pode derrubar salvar conta/sincronizar.
                        for (int tentativa = 0; tentativa < 5; tentativa++)
                        {
                            temporario = prefixoTemporario +
                                Guid.NewGuid().ToString("N") + ".bin";
                            try
                            {
                                await armazenamento.GravarNovoAsync(
                                    temporario, dados);
                                break;
                            }
                            catch (Exception excecao)
                            {
                                if (!EhConflito(excecao) || tentativa == 4)
                                    throw;
                            }
                        }
                        byte[] conferido = await LerComRetryAsync(armazenamento, temporario);
                        if (Assinatura(conferido) != Assinatura(dados))
                            throw new ErroPersistencia("conferencia", temporario,
                                "o temporario gravado nao confere com o estado.",
                                "O espelho anterior continua intacto; " +
                                "toque em sincronizar de novo.", null);

                        bool tinhaPrincipal = await armazenamento.ExisteAsync(nomePrincipal);
                        if (tinhaPrincipal)
                        {
                            // Reserva passa a ser o principal atual (bom).
                            // Renomear só para destino ausente: nada de
                            // ReplaceExisting sobre arquivo existente.
                            if (opcoes != null &&
                                opcoes.PreservarIlegiveis.Contains(nomeReserva))
                            {
                                // Reserva ilegível é evidência: quarentena,
                                // não lixo. A cópia válida fundida já está
                                // nos bytes novos.
                                await QuarentenarAsync(armazenamento, nomeReserva);
                            }
                            else
                            {
                                await ComRetryAsync("preparar-reserva", nomeReserva,
                                    () => armazenamento.ApagarAsync(nomeReserva));
                            }
                            await RenomearPreservandoDestinoAsync(
                                armazenamento, nomePrincipal, nomeReserva,
                                prefixoTemporario);
                        }
                        try
                        {
                            await RenomearPreservandoDestinoAsync(
                                armazenamento, temporario, nomePrincipal,
                                prefixoTemporario);
                        }
                        catch (Exception excecaoTroca)
                        {
                            // Volta o estado anterior para o principal.
                            // Se nem isso der, a reserva continua válida
                            // e a próxima abertura recupera dela.
                            bool restaurou = false;
                            if (tinhaPrincipal)
                            {
                                try
                                {
                                    await RenomearPreservandoDestinoAsync(
                                        armazenamento, nomeReserva,
                                        nomePrincipal, prefixoTemporario);
                                    restaurou = true;
                                }
                                catch (Exception) { }
                            }
                            throw new ErroPersistencia("troca", nomePrincipal,
                                Descrever(excecaoTroca),
                                restaurou
                                    ? "O espelho anterior foi restaurado; " +
                                      "toque em sincronizar de novo."
                                    : "A copia de reserva continua valida e sera " +
                                      "recuperada na proxima abertura; " +
                                      "toque em sincronizar de novo.",
                                excecaoTroca);
                        }
                        string assinaturaNova = Assinatura(dados);
                        await LimparTemporariosAsync(armazenamento,
                            prefixoTemporario, opcoes);
                        return assinaturaNova;
                    }
                    finally
                    {
                        try { await armazenamento.ApagarAsync(temporario); }
                        catch (Exception) { /* orfao e limpo no proximo salvamento */ }
                    }
                });
            }
            finally { TravaProcesso.Release(); }
        }

        // ---------- trava de arquivo (outro contexto/processo) ----------

        // Trava de arquivo com batimento: dono vivo renova o sinal; trava velha
        // sem batimento é órfã de processo morto e pode ser removida com prazo.
        // Leitura com trava tolerante (0.3.1): se a trava ja existe
        // (outro salvamento ou orfa de processo morto), le o retrato
        // atomico sem falhar com "arquivo ja existe".
        private static Task<T> ComTravaLeituraAsync<T>(
            IArmazenamentoLocal armazenamento, string nomeTrava,
            Func<Task<T>> trabalho)
        {
            return ComTravaArquivoAsync(armazenamento, nomeTrava, trabalho,
                true);
        }

        private static async Task<T> ComTravaArquivoAsync<T>(
            IArmazenamentoLocal armazenamento, string nomeTrava,
            Func<Task<T>> trabalho, bool leitura = false)
        {
            string token = Guid.NewGuid().ToString("N");
            DateTime limite = DateTime.UtcNow.AddMilliseconds(EsperaMaximaTravaMs);
            int espera = 100;
            while (true)
            {
                try
                {
                    await armazenamento.GravarNovoAsync(nomeTrava,
                        System.Text.Encoding.UTF8.GetBytes(token));
                    break;
                }
                catch (Exception excecao)
                {
                    if (!EhConflito(excecao) && !EhAcessoNegado(excecao)) throw;
                    // Leitura/releitura nunca falha por trava ja
                    // existente (0.3.1, foto do Lumia: 0x800700B7 ao
                    // salvar conta): a troca e atomica por renomeacao,
                    // entao ler o retrato principal/reserva/temporarios/
                    // quarentena sem a trava de arquivo e seguro e a
                    // fusao descarta copia incompleta. Quem grava
                    // continua exigindo a trava.
                    if (leitura) return await trabalho();
                    // Trava órfã de app morto no meio do salvamento:
                    // velha demais, pode remover e tentar de novo.
                    DateTime? modificado = null;
                    try { modificado = await armazenamento.ModificadoUtcAsync(nomeTrava); }
                    catch (Exception) { }
                    // Batimento do dono: salvamento legítimo longo não é
                    // trava órfã só porque o arquivo da trava envelheceu.
                    DateTime? ultimoBatimento = await UltimoBatimentoAsync(armazenamento, nomeTrava);
                    DateTime? sinalDeVida = ultimoBatimento.HasValue &&
                        (!modificado.HasValue || ultimoBatimento.Value > modificado.Value)
                        ? ultimoBatimento : modificado;
                    if (sinalDeVida.HasValue &&
                        (DateTime.UtcNow - sinalDeVida.Value).TotalSeconds > TravaOrfaSegundos)
                    {
                        try { await armazenamento.ApagarAsync(nomeTrava); }
                        catch (Exception) { }
                        continue;
                    }
                    if (DateTime.UtcNow >= limite)
                        throw new ErroPersistencia("trava", nomeTrava,
                            "outro salvamento esta em andamento ha tempo demais.",
                            "Aguarde alguns segundos e toque em sincronizar de novo.",
                            excecao);
                    await Esperar(espera);
                    if (espera < 1000) espera *= 2;
                }
            }
            CancellationTokenSource pararBatimento = new CancellationTokenSource();
            Task batimento = BaterCoracaoAsync(armazenamento, nomeTrava, token,
                pararBatimento.Token);
            try
            {
                return await trabalho();
            }
            finally
            {
                pararBatimento.Cancel();
                try { await batimento; } catch (Exception) { }
                pararBatimento.Dispose();
                await LimparBatimentosAsync(armazenamento, nomeTrava, token);
                // Só remove a própria trava.
                try
                {
                    byte[] conteudo = await armazenamento.LerAsync(nomeTrava);
                    if (conteudo != null &&
                        System.Text.Encoding.UTF8.GetString(conteudo, 0, conteudo.Length) == token)
                        await armazenamento.ApagarAsync(nomeTrava);
                }
                catch (Exception) { /* vira orfa e expira sozinha */ }
            }
        }

        private static string PrefixoBatimento(string nomeTrava, string token)
        {
            return nomeTrava + ".batimento-" + token + "-";
        }

        private static async Task BaterCoracaoAsync(
            IArmazenamentoLocal armazenamento, string nomeTrava, string token,
            CancellationToken cancelamento)
        {
            int sequencia = 0;
            while (!cancelamento.IsCancellationRequested)
            {
                try { await Task.Delay(IntervaloBatimentoMs, cancelamento); }
                catch (Exception) { return; }
                try
                {
                    sequencia++;
                    await armazenamento.GravarNovoAsync(
                        PrefixoBatimento(nomeTrava, token) + sequencia + ".bin",
                        System.Text.Encoding.UTF8.GetBytes(token));
                }
                catch (Exception) { /* batimento nunca derruba o salvamento */ }
            }
        }

        private static async Task<DateTime?> UltimoBatimentoAsync(
            IArmazenamentoLocal armazenamento, string nomeTrava)
        {
            DateTime? ultimo = null;
            try
            {
                foreach (string nome in await armazenamento.ListarAsync(
                             nomeTrava + ".batimento-"))
                {
                    DateTime? modificado =
                        await armazenamento.ModificadoUtcAsync(nome);
                    if (modificado.HasValue &&
                        (!ultimo.HasValue || modificado.Value > ultimo.Value))
                        ultimo = modificado;
                }
            }
            catch (Exception) { }
            return ultimo;
        }

        private static async Task LimparBatimentosAsync(
            IArmazenamentoLocal armazenamento, string nomeTrava, string token)
        {
            try
            {
                foreach (string nome in await armazenamento.ListarAsync(
                             PrefixoBatimento(nomeTrava, token)))
                {
                    try { await armazenamento.ApagarAsync(nome); }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        // ---------- retry e utilidades ----------

        private static async Task ComRetryAsync(string etapa, string arquivo,
            Func<Task> operacao)
        {
            Exception ultima = null;
            for (int tentativa = 0; tentativa <= EsperasRetryMs.Length; tentativa++)
            {
                try { await operacao(); return; }
                catch (Exception excecao)
                {
                    ultima = excecao;
                    if (!EhAcessoNegado(excecao) || tentativa == EsperasRetryMs.Length)
                        break;
                    await Esperar(EsperasRetryMs[tentativa]);
                }
            }
            throw new ErroPersistencia(etapa, arquivo, Descrever(ultima),
                "Toque em sincronizar de novo; se repetir, feche e abra o app " +
                "(nao desinstale: a conta e o espelho ficam).", ultima);
        }

        private static async Task<byte[]> LerComRetryAsync(
            IArmazenamentoLocal armazenamento, string nome)
        {
            Exception ultima = null;
            for (int tentativa = 0; tentativa <= EsperasRetryMs.Length; tentativa++)
            {
                try { return await armazenamento.LerAsync(nome); }
                catch (Exception excecao)
                {
                    ultima = excecao;
                    if (!EhAcessoNegado(excecao) || tentativa == EsperasRetryMs.Length)
                        break;
                    await Esperar(EsperasRetryMs[tentativa]);
                }
            }
            throw new ErroPersistencia("leitura", nome, Descrever(ultima),
                "Toque em sincronizar de novo.", ultima);
        }

        // Limpeza só depois do principal novo confirmado: antes disso, um
        // temporário pode ser a única cópia válida de uma conta recém-gravada.
        // Quarentena: renomeia a evidência ilegível para fora dos nomes
        // fixos/prefixo temporário. Se nem renomear der, o arquivo fica
        // onde está (nunca apagar como plano B silencioso) e a troca
        // seguinte falha de forma explícita em vez de destruir evidência.
        // Renomeia para destino fixo sem falhar se ele ja existir:
        // o destino antigo e preservado como temporario fundivel
        // (principal/reserva/temporarios/quarentena sao relidos na
        // recuperacao), nunca apagado nem sobrescrito.
        private static async Task RenomearPreservandoDestinoAsync(
            IArmazenamentoLocal armazenamento, string origem,
            string destino, string prefixoTemporario)
        {
            for (int tentativa = 0; tentativa < 5; tentativa++)
            {
                if (!await armazenamento.ExisteAsync(origem)) return;
                if (await armazenamento.ExisteAsync(destino))
                {
                    string preservado = prefixoTemporario +
                        "preservado-" + Guid.NewGuid().ToString("N") +
                        ".bin";
                    try
                    {
                        await armazenamento.RenomearAsync(destino,
                            preservado);
                    }
                    catch (Exception excecao)
                    {
                        if (!EhConflito(excecao) &&
                            !EhAcessoNegado(excecao)) throw;
                        await Esperar(100 * (tentativa + 1));
                        continue;
                    }
                }
                try
                {
                    await armazenamento.RenomearAsync(origem, destino);
                    return;
                }
                catch (Exception excecao)
                {
                    if (!EhConflito(excecao) &&
                        !EhAcessoNegado(excecao)) throw;
                    await Esperar(100 * (tentativa + 1));
                }
            }
            if (!await armazenamento.ExisteAsync(origem)) return;
            throw new ErroPersistencia("troca", destino,
                "o destino local continuava ocupado.",
                "Toque em Salvar conta de novo; nada foi apagado.", null);
        }

        private static async Task QuarentenarAsync(
            IArmazenamentoLocal armazenamento, string nome)
        {
            // Idempotente e repetivel (0.3.1): origem ausente ja esta
            // quarentenada; destino ocupado gera outro nome unico,
            // nunca apaga a copia anterior nem falha por ja existir.
            for (int tentativa = 0; tentativa < 5; tentativa++)
            {
                if (!await armazenamento.ExisteAsync(nome)) return;
                string destino = GuardaLeitura.NomeQuarentena(nome,
                    DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" +
                    Guid.NewGuid().ToString("N"));
                try
                {
                    await armazenamento.RenomearAsync(nome, destino);
                    return;
                }
                catch (Exception excecao)
                {
                    if (!EhConflito(excecao) &&
                        !EhAcessoNegado(excecao)) throw;
                    await Esperar(100 * (tentativa + 1));
                }
            }
            if (!await armazenamento.ExisteAsync(nome)) return;
            throw new ErroPersistencia("quarentena", nome,
                "nao consegui preservar a copia ilegivel agora.",
                "Toque em Salvar conta de novo; nada foi apagado.", null);
        }

        private static async Task LimparTemporariosAsync(
            IArmazenamentoLocal armazenamento, string prefixoTemporario,
            OpcoesGravacao opcoes)
        {
            // Listagem falhou na guarda: temporário não visto pode ser
            // evidência; limpeza espera a próxima gravação íntegra.
            if (opcoes != null && opcoes.PreservarTemporarios) return;
            try
            {
                foreach (string nome in await armazenamento.ListarAsync(prefixoTemporario))
                {
                    try
                    {
                        if (opcoes != null &&
                            opcoes.PreservarIlegiveis.Contains(nome))
                            await QuarentenarAsync(armazenamento, nome);
                        else
                            await armazenamento.ApagarAsync(nome);
                    }
                    catch (Exception) { }
                }
                if (prefixoTemporario == PrefixoTemporario)
                {
                    // Temporário fixo das versões até 0.2.0.
                    try { await armazenamento.ApagarAsync("correiox-estado.tmp"); }
                    catch (Exception) { }
                }
            }
            catch (Exception) { /* limpeza nunca bloqueia o salvamento */ }
        }

        private static bool EhAcessoNegado(Exception excecao)
        {
            if (excecao is UnauthorizedAccessException) return true;
            int hr = excecao.HResult;
            // 0x80070005 acesso negado, 0x80070020 arquivo em uso,
            // 0x800704C8 operação cancelada pelo usuário/sistema.
            return hr == unchecked((int)0x80070005) ||
                   hr == unchecked((int)0x80070020) ||
                   hr == unchecked((int)0x800704C8);
        }

        private static bool EhConflito(Exception excecao)
        {
            // Arquivo já existe (trava ocupada): 0x80070050 / 0x800700B7.
            int hr = excecao.HResult;
            // WinRT/.NET Native nem sempre entrega IOException: na foto
            // do Lumia veio excecao generica com 0x800700B7 e a trava
            // ocupada/orfa derrubava a releitura. O codigo e a mensagem
            // bastam, qualquer que seja o tipo.
            return hr == unchecked((int)0x80070050) ||
                   hr == unchecked((int)0x800700B7) ||
                   excecao.Message.IndexOf("already exists",
                       StringComparison.OrdinalIgnoreCase) >= 0 ||
                   excecao.Message.IndexOf("ja existe",
                       StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string Descrever(Exception excecao)
        {
            if (excecao == null) return "erro desconhecido.";
            ErroPersistencia erro = excecao as ErroPersistencia;
            if (erro != null && erro.InnerException != null)
                excecao = erro.InnerException;
            if (EhConflito(excecao))
                return "um arquivo local ja existia e foi tratado " +
                       "como recuperavel.";
            if (EhAcessoNegado(excecao))
                return "o armazenamento local estava ocupado ou " +
                       "sem permissao naquele instante.";
            return "falha local inesperada ao acessar o espelho.";
        }
    }
}
