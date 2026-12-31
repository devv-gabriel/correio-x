// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: rede somente com TLS para IMAP, POP3 e SMTP, com progresso,
// diagnóstico e lote confirmado por quem chama.
// Entradas: conta, segredo vindo do cofre, escopo por pasta e confirmador
// transacional da sincronização.
// Saídas: ResultadoSincronizacao com pastas, contagens, registro sem senha e
// erros com etapa e próximo passo.
// Invariantes: TLS implícito ou STARTTLS exigido, sem downgrade e sem
// aceitar certificado inválido; senha só depois do TLS.
// Limites: Gmail e afins usam senha de aplicativo; OAuth2 não é usado, então
// provedor que exige OAuth2 recusa o login.
// Falhas: queda/dessincronização reconecta e retoma por presença; lote já
// confirmado fica, o resto volta como faltante.
//
// Rede somente com TLS: implícito ou STARTTLS exigido, sem downgrade e sem
// aceitar certificado inválido (validação padrão do Windows, nunca ignorada).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Networking;
using Windows.Networking.Sockets;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    /// <summary>Conexão de texto sobre StreamSocket com TLS obrigatório.</summary>
    public sealed class ConexaoSegura : IDisposable
    {
        private StreamSocket _soquete;
        private Stream _entrada;
        private Stream _saida;
        private LeitorFluxoSeguro _leitor;
        public List<string> Registro { get; private set; }

        public ConexaoSegura() { Registro = new List<string>(); }

        // Conexão com limite de tempo e TLS implícito quando a porta pede;
        // sem TLS implícito, quem chama exige STARTTLS antes de qualquer senha.
        public async Task ConectarAsync(string servidor, int porta, bool tlsImplicito)
        {
            if (string.IsNullOrWhiteSpace(servidor))
                throw new ErroRede("configuracao", "Servidor vazio. Preencha o endereco do servidor e tente de novo.");
            if (porta <= 0 || porta > 65535)
                throw new ErroRede("configuracao", "Porta invalida: " + porta + ". Use 993/995/465 (TLS) ou 143/587 com STARTTLS.");
            _soquete = new StreamSocket();
            _soquete.Control.KeepAlive = true;
            Registro.Add("Conectando em " + servidor + ":" + porta +
                (tlsImplicito ? " com TLS implicito" : " (STARTTLS sera exigido)") + "...");
            try
            {
                using (CancellationTokenSource limite = new CancellationTokenSource(30000))
                {
                    if (tlsImplicito)
                    {
                        await _soquete.ConnectAsync(new HostName(servidor), porta.ToString(),
                            SocketProtectionLevel.Tls12).AsTask(limite.Token);
                    }
                    else
                    {
                        await _soquete.ConnectAsync(new HostName(servidor), porta.ToString())
                            .AsTask(limite.Token);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw new ErroRede("rede", "Tempo esgotado conectando em " + servidor + ":" + porta +
                    ". Confira internet, servidor e porta; redes de operadora as vezes bloqueiam portas de e-mail.");
            }
            catch (Exception excecao)
            {
                if (tlsImplicito && PareceErroCertificado(excecao))
                    throw new ErroRede("tls", "O certificado TLS de " + servidor + ":" + porta +
                        " foi recusado pelo Windows (" + Descrever(excecao) +
                        "). Nao aceito certificado invalido; confira servidor, porta, data/hora do aparelho e se o provedor ainda aceita o TLS antigo do Lumia.");
                throw new ErroRede("rede", "Nao consegui conectar em " + servidor + ":" + porta +
                    " (" + Descrever(excecao) + "). Confira internet, servidor, porta e se o TLS esta certo para essa porta.");
            }
            AbrirFluxos();
            Registro.Add(tlsImplicito ? "TLS estabelecido e certificado aceito pelo Windows."
                                       : "Conexao aberta; TLS ainda sera exigido via STARTTLS.");
        }

        // STARTTLS: sobe o TLS sobre a conexão já aberta e reabre os fluxos;
        // certificado inválido falha aqui, nunca é aceito em silêncio.
        public async Task IniciarTlsAsync(string servidor)
        {
            Registro.Add("Exigindo STARTTLS...");
            try
            {
                using (CancellationTokenSource limite = new CancellationTokenSource(30000))
                {
                    await _soquete.UpgradeToSslAsync(SocketProtectionLevel.Tls12,
                        new HostName(servidor)).AsTask(limite.Token);
                }
            }
            catch (Exception excecao)
            {
                string detalhe = PareceErroCertificado(excecao)
                    ? "O certificado apresentado no STARTTLS foi recusado pelo Windows"
                    : "O STARTTLS falhou";
                throw new ErroRede("tls", detalhe + " (" + Descrever(excecao) +
                    "). Sem TLS eu nao envio senha e nao aceito certificado invalido; confira servidor/porta, data/hora do aparelho ou use a porta TLS implicita.");
            }
            AbrirFluxos();
            Registro.Add("STARTTLS estabelecido e certificado aceito pelo Windows.");
        }

        private void AbrirFluxos()
        {
            _entrada = _soquete.InputStream.AsStreamForRead();
            _saida = _soquete.OutputStream.AsStreamForWrite();
            // Leitura em buffer (LeituraImap.cs): linha e literal saem
            // de blocos de 16 KB, sem byte a byte no Lumia.
            _leitor = new LeitorFluxoSeguro(_entrada);
        }

        public static string Descrever(Exception excecao)
        {
            if (excecao == null) return "erro desconhecido";
            string mensagem = excecao.Message;
            if (string.IsNullOrWhiteSpace(mensagem)) mensagem = excecao.GetType().Name;
            return mensagem + " [0x" + excecao.HResult.ToString("X8") + "]";
        }

        public static bool PareceErroCertificado(Exception excecao)
        {
            string texto = ((excecao == null ? "" : excecao.Message) + " " +
                (excecao == null ? "" : excecao.GetType().Name)).ToLowerInvariant();
            return texto.Contains("certificat") || texto.Contains("ssl") ||
                   texto.Contains("tls") || texto.Contains("0x800b010") ||
                   texto.Contains("0x80072f8f") || texto.Contains("0x80090325");
        }

        public async Task EscreverLinhaAsync(string linha)
        {
            byte[] bytes = Mime.BytesLatinos(linha + "\r\n");
            try
            {
                using (CancellationTokenSource limite = new CancellationTokenSource(30000))
                    await _saida.WriteAsync(bytes, 0, bytes.Length, limite.Token);
                await _saida.FlushAsync();
            }
            catch (Exception excecao)
            {
                throw new ErroRede("envio", "Falha ao enviar comando ao servidor (" +
                    Descrever(excecao) + "). A conexao pode ter caido; tente sincronizar de novo.");
            }
        }

        public Task<string> LerLinhaAsync()
        {
            return _leitor.LerLinhaAsync();
        }

        public Task<byte[]> LerExatoAsync(int quantidade)
        {
            return _leitor.LerExatoAsync(quantidade);
        }

        public LeitorFluxoSeguro Leitor { get { return _leitor; } }

        public void Dispose()
        {
            try { if (_entrada != null) _entrada.Dispose(); } catch (Exception) { }
            try { if (_saida != null) _saida.Dispose(); } catch (Exception) { }
            try { if (_soquete != null) _soquete.Dispose(); } catch (Exception) { }
        }
    }

    /// <summary>Linha de progresso com números reais da sincronização.</summary>
    public sealed class ProgressoSincronizacao
    {
        // Isolamento por caixa: progresso sempre diz de qual conta e.
        public string ContaId = "";
        public string ContaEmail = "";
        public string Etapa = "";
        public string Pasta = "";
        public int TotalServidor;
        public int Escopo;
        public int ABaixar;
        public int Baixados;
        public int Gravadas;
        public int Relidas;
        public int Importadas;
        public int JaExistentes;
        public int JaCompletas;
        public int Pendentes;
        public int Falhas;
        // Verdadeiro quando um lote acabou de ser publicado a partir do
        // espelho relido: a tela pode atualizar lista/contadores.
        public bool Publicar;

        public string Texto()
        {
            string texto = Etapa;
            if (!string.IsNullOrEmpty(ContaEmail))
                texto = ContaEmail + " - " + texto;
            if (!string.IsNullOrEmpty(Pasta)) texto += " - " + Pasta;
            texto += ": baixadas " + Baixados + "/" + ABaixar +
                     "; gravadas no espelho " + Gravadas +
                     "; relidas " + Relidas;
            if (TotalServidor > 0)
                texto += "; escopo " + Escopo + " de " + TotalServidor +
                         " no servidor";
            texto += "; ja completas " + JaCompletas +
                     "; novas " + Importadas +
                     "; ja existentes " + JaExistentes +
                     "; pendentes " + Pendentes +
                     "; falhas " + Falhas + ".";
            return texto;
        }
    }

    public sealed class ResultadoSincronizacao
    {
        public List<Pasta> Pastas = new List<Pasta>();
        public List<string> Registro = new List<string>();
        public int PastasEncontradas;
        public int PastasSelecionadas;
        public int PastasCompletas;
        public int PastasPendentes;
        public string PastaSelecionada = "";
        public int TotalServidor;
        public int EscopoCaixaEntrada;
        public int BaixadasCompletas;
        public int Gravadas;
        public int Relidas;
        public int Importadas;
        public int JaExistentes;
        public int JaCompletas;
        public int Pendentes;
        public int Falhas;
        public string PrimeiraFalha = "";
        public string FaixaConsultada = "";
        public bool ServidorAlcancado;
        public bool LoginOk;
        public bool CaixaEntradaOk;
        public bool CaixaEntradaCompleta;

        public string ResumoDiagnostico()
        {
            return "Servidor alcancado: " + (ServidorAlcancado ? "sim" : "nao") +
                "; login: " + (LoginOk ? "aceito" : "nao confirmado") +
                "; pastas encontradas: " + PastasEncontradas +
                "; pastas selecionadas: " + PastasSelecionadas +
                "; pastas completas no escopo: " + PastasCompletas +
                "; pastas pendentes: " + PastasPendentes +
                "; pasta principal: " + (string.IsNullOrEmpty(PastaSelecionada) ? "(nenhuma)" : PastaSelecionada) +
                "; total no servidor: " + TotalServidor +
                "; escopo da caixa de entrada: " + EscopoCaixaEntrada +
                "; faixa consultada: " + (string.IsNullOrEmpty(FaixaConsultada) ? "(nenhuma)" : FaixaConsultada) +
                "; ja completas no espelho: " + JaCompletas +
                "; baixadas completas: " + BaixadasCompletas +
                "; gravadas criptografadas: " + Gravadas +
                "; relidas e conferidas: " + Relidas +
                "; importadas novas: " + Importadas +
                "; ja existentes completadas: " + JaExistentes +
                "; pendentes: " + Pendentes +
                "; falhas: " + Falhas +
                "; caixa de entrada completa no escopo: " +
                    (CaixaEntradaCompleta ? "sim" : "nao") +
                (string.IsNullOrEmpty(PrimeiraFalha) ? "" : "; primeira falha: " + PrimeiraFalha);
        }
    }

    /// <summary>
    /// Confirmação transacional de um lote baixado: gravar criptografado,
    /// reler, conferir e só então publicar. Quem implementa é a
    /// Sincronização; a rede nunca publica direto na tela.
    /// </summary>
    public delegate Task<ResultadoConfirmacaoLote> ConfirmarLoteAsync(
        LoteSincronizacao lote);

    public static class Protocolos
    {
        private static string Citar(string valor)
        {
            return "\"" + (valor ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }


        // ---------------- IMAP ----------------

        private sealed class SessaoImap : IDisposable
        {
            public ConexaoSegura Conexao = new ConexaoSegura();
            private int _contador;
            public string Capacidades = "";

            // Abertura IMAP: saudação, CAPABILITY/STARTTLS se preciso e LOGIN só
            // depois do TLS; recusa de senha vira dica de senha de aplicativo.
            public async Task AbrirAsync(Conta conta, string segredo)
            {
                await Conexao.ConectarAsync(conta.ServidorRecebimento, conta.PortaRecebimento,
                    conta.TlsImplicitoRecebimento);
                string saudacao = await Conexao.LerLinhaAsync();
                if (!saudacao.StartsWith("* OK"))
                    throw new ErroRede("imap", "O servidor nao respondeu como IMAP: " + Resumir(saudacao));
                if (!conta.TlsImplicitoRecebimento)
                {
                    await ComandoAsync("STARTTLS");
                    await Conexao.IniciarTlsAsync(conta.ServidorRecebimento);
                }
                List<string> capacidades = await ComandoAsync("CAPABILITY");
                Capacidades = string.Join(" ", capacidades.ToArray()).ToUpperInvariant();

                {
                    List<string> resposta = await ComandoAsync("LOGIN " + Citar(conta.Usuario) +
                        " " + Citar(segredo));
                    ConferirOk(UltimaTag, resposta, DicaSenhaRecusada(conta, string.Join(" ", resposta.ToArray())),
                        "autenticacao");
                }
                Conexao.Registro.Add("Login IMAP aceito.");
            }

            public string UltimaTag { get; private set; }
            private string ProximaTag()
            {
                UltimaTag = "CX" + (++_contador).ToString();
                return UltimaTag;
            }

            public async Task<List<string>> ComandoAsync(string comando)
            {
                string tag = ProximaTag();
                await Conexao.EscreverLinhaAsync(tag + " " + comando);
                return await LerAteTagAsync(tag, false);
            }

            public Task<List<string>> LerAteTagAsync(string tag, bool aceitarContinuacao)
            {
                return LeituraImap.LerAteTagAsync(Conexao.Leitor, tag,
                    aceitarContinuacao,
                    () => Conexao.EscreverLinhaAsync(""));
            }

            public void ConferirOk(string tag, List<string> linhas, string dica)
            {
                ConferirOk(tag, linhas, dica, "imap");
            }

            public void ConferirOk(string tag, List<string> linhas, string dica, string etapa)
            {
                foreach (string linha in linhas)
                {
                    if (linha.StartsWith(tag + " OK")) return;
                    if (linha.StartsWith(tag + " NO") || linha.StartsWith(tag + " BAD"))
                        throw new ErroRede(etapa, dica + " Servidor: " + Resumir(linha));
                }
                throw new ErroRede(etapa, dica);
            }

            /// <summary>
            /// Refaz a sessão depois de queda/dessincronização e, se
            /// pedido, reseleciona a pasta. Até a 0.2.4 uma falha de
            /// leitura encerrava a pasta inteira (ex.: parava em 2
            /// mensagens) e as pastas seguintes tentavam na sessão morta.
            /// </summary>
            public async Task ReconectarAsync(Conta conta, string segredo,
                string pastaServidor)
            {
                try { Conexao.Dispose(); } catch (Exception) { }
                Conexao = new ConexaoSegura();
                _contador = 0;
                Capacidades = "";
                await AbrirAsync(conta, segredo);
                if (!string.IsNullOrEmpty(pastaServidor))
                {
                    List<string> selecao = await ComandoAsync(
                        "SELECT " + Citar(pastaServidor));
                    ConferirOk(UltimaTag, selecao,
                        "Nao consegui reabrir a pasta apos reconectar.");
                }
            }

            public async Task FecharAsync()
            {
                try { await ComandoAsync("LOGOUT"); } catch (Exception) { }
                Conexao.Dispose();
            }

            public void Dispose() { Conexao.Dispose(); }
        }

        private static string DicaSenhaRecusada(Conta conta, string respostaServidor)
        {
            string resposta = (respostaServidor ?? "").ToLowerInvariant();
            bool pedeSenhaAplicativo = resposta.Contains("application-specific") ||
                resposta.Contains("app password") || resposta.Contains("senha de aplicativo") ||
                resposta.Contains("invalid credentials") || resposta.Contains("authenticationfailed") ||
                resposta.Contains("authentication failed") || resposta.Contains("login failed");
            string dica = Presets.DicaSenha(conta.Provedor);
            if (pedeSenhaAplicativo)
                return "Senha recusada: o provedor provavelmente exige senha de aplicativo revogavel, e a senha principal nao serve aqui. " + dica;
            return "Senha recusada. Confira usuario e senha; se voce digitou a senha principal, gere uma senha de aplicativo revogavel. " + dica;
        }

        private static string ProximoPasso(ErroRede erro)
        {
            switch (erro.Etapa)
            {
                case "autenticacao":
                    return "Proximo passo: gere uma senha de aplicativo revogavel no provedor, digite so no aparelho e diagnostique de novo. Nao envie a senha no chat.";
                case "tls":
                    return "Proximo passo: confira servidor/porta TLS e data/hora do Lumia. Nao troque para porta sem TLS; certificado invalido continua recusado.";
                case "rede":
                    return "Proximo passo: confira internet/Wi-Fi, servidor e porta; redes de operadora as vezes bloqueiam portas de e-mail. Tente outra rede.";
                case "configuracao":
                    return "Proximo passo: corrija servidor/porta usando um preset do provedor e diagnostique de novo.";
                default:
                    return "Proximo passo: corrija o item acima e toque em Diagnosticar de novo. Nao envie a senha no chat.";
            }
        }

        private static string Resumir(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return "(resposta vazia)";
            string limpo = texto.Replace("\r", " ").Replace("\n", " ");
            return limpo.Length > 220 ? limpo.Substring(0, 220) + "..." : limpo;
        }

        // IMAP por pasta, entrada primeiro: planeja escopo, baixa completas as
        // faltantes em lotes e só avança após gravar, reler e publicar cada lote.
        /// <summary>
        /// Ordem da 0.2.4: caixa de entrada primeiro; para cada pasta,
        /// planeja o escopo (mensagens recentes configuradas), baixa
        /// COMPLETAS as que faltam no espelho em lotes pequenos e só
        /// avança depois que o lote foi gravado criptografado, relido
        /// e publicado pelo confirmador. Falha no meio mantém os lotes
        /// já confirmados e o restante volta como faltante na próxima
        /// sincronização (retomada por presença completa, sem cursor
        /// que pula mensagem e sem duplicar).
        /// </summary>
        public static async Task<ResultadoSincronizacao> SincronizarImapAsync(
            Conta conta, string segredo, int tetoPorPasta,
            int tetoSecundarias, bool maximoProvedor,
            IDictionary<string, HashSet<string>> completasPorPasta,
            IDictionary<string, long> validadePorPasta,
            bool somenteCaixaEntrada, CancellationToken? cancelamento,
            ConfirmarLoteAsync confirmarLote,
            Action<ProgressoSincronizacao> progresso = null)
        {
            ResultadoSincronizacao resultado = new ResultadoSincronizacao();
            ProgressoSincronizacao prog = new ProgressoSincronizacao
                { Etapa = "Conectando e autenticando" };
            if (progresso != null) progresso(prog);
            using (SessaoImap sessao = new SessaoImap())
            {
                await sessao.AbrirAsync(conta, segredo);
                resultado.ServidorAlcancado = true;
                resultado.LoginOk = true;
                List<string> lista = await sessao.ComandoAsync("LIST \"\" \"*\"");
                sessao.ConferirOk(sessao.UltimaTag, lista,
                    "Nao consegui listar as pastas.");
                foreach (string linha in lista)
                {
                    if (!AnaliseImap.PastaSelecionavel(linha)) continue;
                    string nome = AnaliseImap.ExtrairNomePasta(linha);
                    if (string.IsNullOrEmpty(nome)) continue;
                    if (resultado.Pastas.Exists(p => p.NomeServidor == nome))
                        continue;
                    // "Todos os e-mails"/All Mail do Gmail duplica as
                    // outras pastas: baixar duplicaria corpo e espelho.
                    if (AnaliseImap.PrioridadePasta(nome) == 9)
                    {
                        resultado.Registro.Add(nome +
                            ": pulada por duplicar as outras pastas (Gmail).");
                        continue;
                    }
                    resultado.Pastas.Add(new Pasta
                    {
                        ContaId = conta.Id,
                        NomeServidor = nome,
                        NomeExibicao = AnaliseImap.NomeAmigavelPasta(nome)
                    });
                }
                resultado.PastasEncontradas = resultado.Pastas.Count;
                if (!resultado.Pastas.Exists(p => p.NomeServidor == "INBOX"))
                    resultado.Pastas.Insert(0, new Pasta
                    {
                        ContaId = conta.Id, NomeServidor = "INBOX",
                        NomeExibicao = "Caixa de entrada"
                    });
                resultado.Pastas.Sort((a, b) =>
                {
                    int prioridade = AnaliseImap.PrioridadePasta(a.NomeServidor)
                        .CompareTo(AnaliseImap.PrioridadePasta(b.NomeServidor));
                    return prioridade != 0 ? prioridade
                        : string.Compare(a.NomeServidor, b.NomeServidor,
                            StringComparison.OrdinalIgnoreCase);
                });
                if (somenteCaixaEntrada)
                    resultado.Pastas.RemoveAll(p => p.NomeServidor != "INBOX");
                else if (!maximoProvedor && resultado.Pastas.Count > 100)
                {
                    resultado.Registro.Add("Pastas alem de 100 ficaram " +
                        "para depois; caixa de entrada nao foi travada.");
                    resultado.Pastas.RemoveRange(100,
                        resultado.Pastas.Count - 100);
                }

                foreach (Pasta pasta in resultado.Pastas)
                {
                    if (cancelamento.HasValue &&
                        cancelamento.Value.IsCancellationRequested)
                    {
                        RegistrarFalha(resultado,
                            "Limite de tempo atingido antes de " +
                            pasta.NomeExibicao +
                            "; lotes ja confirmados ficaram no espelho e " +
                            "o restante retoma na proxima sincronizacao.");
                        resultado.PastasPendentes++;
                        continue;
                    }
                    bool caixa = pasta.NomeServidor == "INBOX";
                    long escopo = LimitesSincronizacao.EscopoPasta(
                        caixa, somenteCaixaEntrada, tetoPorPasta,
                        tetoSecundarias, maximoProvedor);
                    HashSet<string> completas = null;
                    if (completasPorPasta != null)
                        completasPorPasta.TryGetValue(pasta.NomeServidor,
                            out completas);
                    long validadeConhecida = 0;
                    if (validadePorPasta != null)
                        validadePorPasta.TryGetValue(pasta.NomeServidor,
                            out validadeConhecida);
                    pasta.UidValidade = validadeConhecida;
                    try
                    {
                        int baixadasAntes = resultado.BaixadasCompletas;
                        bool completa;
                        try
                        {
                            completa = await SincronizarPastaImapAsync(
                                sessao, conta, segredo, pasta, escopo,
                                completas, resultado, cancelamento,
                                confirmarLote, progresso, prog,
                                somenteCaixaEntrada);
                        }
                        catch (ErroRede erroPasta)
                        {
                            // Queda ao abrir/planejar a pasta, antes de
                            // baixar: reconecta e tenta a pasta uma vez,
                            // em vez de seguir nas outras na sessão morta.
                            if (resultado.BaixadasCompletas != baixadasAntes ||
                                (erroPasta.Etapa != "leitura" &&
                                 erroPasta.Etapa != "rede" &&
                                 erroPasta.Etapa != "envio"))
                                throw;
                            RegistrarFalha(resultado, pasta.NomeExibicao +
                                " caiu na etapa " + erroPasta.Etapa +
                                " antes de baixar; reconectando e " +
                                "tentando a pasta de novo.");
                            await sessao.ReconectarAsync(conta, segredo, null);
                            completa = await SincronizarPastaImapAsync(
                                sessao, conta, segredo, pasta, escopo,
                                completas, resultado, cancelamento,
                                confirmarLote, progresso, prog,
                                somenteCaixaEntrada);
                        }
                        resultado.PastasSelecionadas++;
                        if (completa) resultado.PastasCompletas++;
                        else resultado.PastasPendentes++;
                        if (caixa)
                        {
                            resultado.CaixaEntradaCompleta = completa;
                            resultado.CaixaEntradaOk = completa;
                        }
                    }
                    catch (ErroPersistencia)
                    {
                        // Gravação/conferência falhou: para aqui. Lotes
                        // anteriores já publicados ficam; este lote não
                        // foi publicado e volta como faltante.
                        throw;
                    }
                    catch (ErroRede erro)
                    {
                        resultado.PastasPendentes++;
                        RegistrarFalha(resultado,
                            pasta.NomeExibicao + " parou na etapa " +
                            erro.Etapa + ": " + erro.Message);
                        if (caixa && erro.Etapa == "autenticacao") throw;
                    }
                    catch (Exception excecao)
                    {
                        resultado.PastasPendentes++;
                        RegistrarFalha(resultado, pasta.NomeExibicao +
                            ": " + ConexaoSegura.Descrever(excecao));
                    }
                }
                resultado.Registro.Add(resultado.ResumoDiagnostico());
                resultado.Registro.AddRange(sessao.Conexao.Registro);
                await sessao.FecharAsync();
            }
            return resultado;
        }

        private static void RegistrarFalha(ResultadoSincronizacao resultado,
            string falha)
        {
            if (string.IsNullOrEmpty(resultado.PrimeiraFalha))
                resultado.PrimeiraFalha = Resumir(falha);
            resultado.Registro.Add(falha);
        }

        private static async Task<bool> SincronizarPastaImapAsync(
            SessaoImap sessao, Conta conta, string segredo, Pasta pasta,
            long escopo,
            HashSet<string> completasLocais,
            ResultadoSincronizacao resultado,
            CancellationToken? cancelamento,
            ConfirmarLoteAsync confirmarLote,
            Action<ProgressoSincronizacao> progresso,
            ProgressoSincronizacao prog, bool segundoPlano)
        {
            prog.Etapa = "Abrindo pasta"; prog.Pasta = pasta.NomeExibicao;
            prog.Publicar = false;
            if (progresso != null) progresso(prog);
            List<string> selecao = await sessao.ComandoAsync(
                "SELECT " + Citar(pasta.NomeServidor));
            sessao.ConferirOk(sessao.UltimaTag, selecao,
                "Nao consegui abrir a pasta " + pasta.NomeExibicao + ".");
            InfoSelecaoImap info = AnaliseImap.AnalisarSelecao(selecao);
            pasta.TotalServidor = info.Total;
            if (pasta.UidValidade != 0 && info.UidValidade != 0 &&
                pasta.UidValidade != info.UidValidade)
            {
                // UIDVALIDITY mudou: UID antigo não prova nada. Baixa o
                // escopo de novo e funde por UID, sem duplicar.
                completasLocais = new HashSet<string>();
                resultado.Registro.Add(pasta.NomeExibicao +
                    ": UIDVALIDITY mudou; escopo sera baixado de novo.");
                pasta.MaiorUid = 0;
            }
            pasta.UidValidade = info.UidValidade;
            pasta.EscopoConfigurado = escopo > int.MaxValue
                ? int.MaxValue : (int)escopo;
            bool caixa = pasta.NomeServidor == "INBOX";
            if (caixa)
            {
                resultado.PastaSelecionada = pasta.NomeServidor;
                resultado.TotalServidor = info.Total;
                resultado.EscopoCaixaEntrada =
                    (int)Math.Min(escopo, info.Total);
            }

            // Escopo: sequências mais recentes. FETCH só de UID/tamanho
            // em lotes, sem UID SEARCH ALL gigante do Gmail.
            List<ItemEscopoImap> itens = new List<ItemEscopoImap>();
            long seqInicio = escopo >= info.Total ? 1
                : Math.Max(1, info.Total - escopo + 1);
            if (info.Total > 0)
            {
                for (long inicio = seqInicio; inicio <= info.Total;
                     inicio += 20)
                {
                    long fim = Math.Min(info.Total, inicio + 19);
                    List<string> resposta = await sessao.ComandoAsync(
                        "FETCH " + inicio + ":" + fim +
                        " (UID FLAGS RFC822.SIZE)");
                    sessao.ConferirOk(sessao.UltimaTag, resposta,
                        "Nao consegui planejar o escopo de " +
                        pasta.NomeExibicao + ".");
                    itens.AddRange(AnaliseImap.AnalisarFetchEscopo(resposta));
                }
            }
            itens.Sort((a, b) => a.Uid.CompareTo(b.Uid));
            List<string> idsEscopo = new List<string>();
            foreach (ItemEscopoImap item in itens)
                idsEscopo.Add(item.Uid.ToString());
            List<string> faltantes = OrdemSincronizacao.Faltantes(
                idsEscopo, completasLocais);
            HashSet<string> conjuntoFaltantes =
                new HashSet<string>(faltantes);
            int jaCompletas = idsEscopo.Count - faltantes.Count;
            long bytesEstimados = 0;
            foreach (ItemEscopoImap item in itens)
                if (conjuntoFaltantes.Contains(item.Uid.ToString()))
                    bytesEstimados += Math.Max(1024, item.Tamanho);
            resultado.Registro.Add(pasta.NomeExibicao + ": escopo " +
                idsEscopo.Count + "/" + info.Total +
                "; faltantes " + faltantes.Count +
                "; tamanho estimado no servidor " +
                (bytesEstimados / (1024 * 1024)) + " MB.");
            pasta.TotalEscopoServidor = idsEscopo.Count;
            pasta.CompletasLocaisEscopo = jaCompletas;
            pasta.PendentesEscopo = faltantes.Count;
            pasta.UltimaConferenciaUtc = DateTime.UtcNow;
            if (itens.Count > 0)
                pasta.MaiorUid = Math.Max(pasta.MaiorUid,
                    itens[itens.Count - 1].Uid);
            if (caixa)
            {
                resultado.FaixaConsultada = info.Total == 0
                    ? "INBOX vazia"
                    : "sequencias " + seqInicio + "-" + info.Total +
                      " de " + info.Total + " (escopo " +
                      idsEscopo.Count + " recente(s))";
                resultado.JaCompletas += jaCompletas;
            }

            prog.Etapa = faltantes.Count == 0
                ? "Escopo ja completo no espelho"
                : "Baixando mensagens completas";
            prog.Pasta = pasta.NomeExibicao;
            prog.TotalServidor = info.Total;
            prog.Escopo = idsEscopo.Count;
            prog.ABaixar = faltantes.Count;
            prog.Baixados = 0; prog.Gravadas = 0; prog.Relidas = 0;
            prog.JaCompletas = jaCompletas;
            prog.Pendentes = faltantes.Count;
            prog.Falhas = resultado.Falhas;
            prog.Publicar = false;
            if (progresso != null) progresso(prog);

            int confirmadasPasta = 0;
            int falhasPasta = 0;
            List<Mensagem> lote = new List<Mensagem>();
            long bytesLote = 0;
            // Relógio do lote adaptativo (0.2.9): lote baixado não fica
            // segurado sem confirmar além do limite de tempo.
            DateTime inicioLote = DateTime.UtcNow;

            Func<Task> confirmar = async () =>
            {
                if (lote.Count == 0) return;
                prog.Etapa = "Gravando lote no espelho criptografado";
                prog.Publicar = false;
                if (progresso != null) progresso(prog);
                pasta.CompletasLocaisEscopo =
                    jaCompletas + confirmadasPasta + lote.Count;
                pasta.PendentesEscopo = Math.Max(0,
                    faltantes.Count - confirmadasPasta - lote.Count);
                pasta.UltimaConferenciaUtc = DateTime.UtcNow;
                ResultadoConfirmacaoLote confirmacao =
                    await confirmarLote(new LoteSincronizacao
                    {
                        ContaId = conta.Id,
                        Pasta = pasta,
                        Mensagens = new List<Mensagem>(lote)
                    });
                confirmadasPasta += lote.Count;
                resultado.BaixadasCompletas += lote.Count;
                resultado.Gravadas += confirmacao.Gravadas;
                resultado.Relidas += confirmacao.Relidas;
                resultado.Importadas += confirmacao.Novas;
                resultado.JaExistentes += confirmacao.JaExistentes;
                prog.Etapa = "Lote gravado, relido e publicado";
                prog.Baixados = confirmadasPasta;
                prog.Gravadas = confirmadasPasta;
                prog.Relidas = confirmadasPasta;
                prog.Importadas = resultado.Importadas;
                prog.JaExistentes = resultado.JaExistentes;
                prog.Pendentes = Math.Max(0,
                    faltantes.Count - confirmadasPasta);
                prog.Publicar = true;
                if (progresso != null) progresso(prog);
                prog.Publicar = false;
                lote.Clear();
                bytesLote = 0;
                inicioLote = DateTime.UtcNow;
            };

            List<ItemEscopoImap> paraBaixar =
                OrdemSincronizacao.OrdenarParaDownload(
                    itens.Where(item => conjuntoFaltantes.Contains(
                        item.Uid.ToString())));
            int reconexoesPasta = 0;
            bool pararPasta = false;
            for (int indice = 0; indice < paraBaixar.Count && !pararPasta;
                 indice++)
            {
                ItemEscopoImap item = paraBaixar[indice];
                string id = item.Uid.ToString();
                if (cancelamento.HasValue &&
                    cancelamento.Value.IsCancellationRequested)
                {
                    RegistrarFalha(resultado, pasta.NomeExibicao +
                        ": limite de tempo atingido; " +
                        (faltantes.Count - confirmadasPasta - lote.Count) +
                        " mensagem(ns) do escopo ficaram pendentes e " +
                        "retomam na proxima sincronizacao.");
                    break;
                }
                int tentativas = 0;
                while (true)
                {
                    tentativas++;
                    prog.Etapa = "Baixando mensagem " +
                        (confirmadasPasta + lote.Count + 1) + " de " +
                        faltantes.Count + " do escopo";
                    prog.Baixados = confirmadasPasta + lote.Count;
                    prog.Pendentes = Math.Max(0, faltantes.Count -
                        confirmadasPasta - lote.Count);
                    prog.Falhas = resultado.Falhas;
                    prog.Publicar = false;
                    if (progresso != null) progresso(prog);
                    try
                    {
                        Mensagem mensagem = await BaixarCompletaImapAsync(
                            sessao, conta, pasta, item);
                        if (mensagem == null || !mensagem.CorpoBaixado)
                        {
                            falhasPasta++;
                            resultado.Falhas++;
                            RegistrarFalha(resultado, pasta.NomeExibicao +
                                ": mensagem UID " + id +
                                " nao foi interpretada como completa; " +
                                "ficou pendente e as demais continuam.");
                            break;
                        }
                        lote.Add(mensagem);
                        bytesLote += Math.Max(1024, item.Tamanho);
                        prog.Etapa = "Baixando mensagens completas";
                        prog.Baixados = confirmadasPasta + lote.Count;
                        prog.Pendentes = Math.Max(0, faltantes.Count -
                            confirmadasPasta - lote.Count);
                        prog.Falhas = resultado.Falhas;
                        prog.Publicar = false;
                        if (progresso != null) progresso(prog);
                        // Lote adaptativo (0.2.9): quantidade/bytes/tempo
                        // decidem, em vez de 5 (2 em segundo plano)
                        // regravando o espelho inteiro a cada lote. Em
                        // segundo plano o teto é menor e o tempo mais
                        // curto: se o Windows encerrar a tarefa, o já
                        // confirmado está gravado e publicado.
                        if (LimitesSincronizacao.DeveConfirmarLote(
                                segundoPlano, lote.Count, bytesLote,
                                (DateTime.UtcNow - inicioLote).TotalSeconds))
                            await confirmar();
                        break;
                    }
                    catch (ErroPersistencia)
                    {
                        throw;
                    }
                    catch (Exception excecao)
                    {
                        ErroRede erro = excecao as ErroRede;
                        DecisaoAposFalha decisao =
                            OrdemSincronizacao.DecidirAposFalha(
                                erro, tentativas, reconexoesPasta);
                        bool falhaFinal =
                            decisao != DecisaoAposFalha.ReconectarERetentar;
                        if (falhaFinal)
                        {
                            falhasPasta++;
                            resultado.Falhas++;
                        }
                        RegistrarFalha(resultado, pasta.NomeExibicao +
                            ": mensagem UID " + id + " falhou" +
                            (erro == null ? "" : " na etapa " + erro.Etapa) +
                            ": " + (erro == null
                                ? ConexaoSegura.Descrever(excecao)
                                : erro.Message) +
                            (decisao == DecisaoAposFalha.ContinuarProxima
                                ? " Ficou pendente; as demais continuam."
                                : decisao == DecisaoAposFalha.ReconectarERetentar
                                ? " Vou reconectar e tentar esta mensagem de novo."
                                : decisao == DecisaoAposFalha.ReconectarEContinuar
                                ? " Ficou pendente; vou reconectar e seguir nas demais."
                                : " Reconexoes esgotadas nesta pasta; " +
                                  "as pendentes retomam na proxima sincronizacao."));
                        prog.Etapa = "Falha numa mensagem; seguindo";
                        prog.Baixados = confirmadasPasta + lote.Count;
                        prog.Pendentes = Math.Max(0, faltantes.Count -
                            confirmadasPasta - lote.Count);
                        prog.Falhas = resultado.Falhas;
                        prog.Publicar = false;
                        if (progresso != null) progresso(prog);
                        if (decisao == DecisaoAposFalha.ContinuarProxima)
                            break;
                        if (decisao == DecisaoAposFalha.PararExplicito)
                        {
                            pararPasta = true;
                            break;
                        }
                        // Publica primeiro o lote já baixado (ex.: as 2
                        // mensagens) e só depois refaz a sessão: nada
                        // baixado fica escondido atrás da reconexão.
                        await confirmar();
                        reconexoesPasta++;
                        prog.Etapa = "Reconectando e reabrindo a pasta";
                        prog.Publicar = false;
                        if (progresso != null) progresso(prog);
                        try
                        {
                            await sessao.ReconectarAsync(conta, segredo,
                                pasta.NomeServidor);
                        }
                        catch (Exception excecaoReconectar)
                        {
                            if (!falhaFinal)
                            {
                                falhasPasta++;
                                resultado.Falhas++;
                            }
                            RegistrarFalha(resultado, pasta.NomeExibicao +
                                ": reconectar falhou (" +
                                ConexaoSegura.Descrever(excecaoReconectar) +
                                "); pendentes retomam na proxima " +
                                "sincronizacao, sem duplicar.");
                            pararPasta = true;
                            break;
                        }
                        if (decisao == DecisaoAposFalha.ReconectarERetentar)
                            continue;
                        break;
                    }
                }
            }
            await confirmar();

            int pendentes = Math.Max(0,
                faltantes.Count - confirmadasPasta);
            pasta.CompletasLocaisEscopo = jaCompletas + confirmadasPasta;
            pasta.PendentesEscopo = pendentes;
            pasta.UltimaConferenciaUtc = DateTime.UtcNow;
            resultado.Pendentes += pendentes;

            // Conferência final da pasta também passa pela ordem:
            // gravar, reler e só então publicar metadados/contadores.
            prog.Etapa = "Conferindo pasta no espelho";
            prog.Pendentes = pendentes;
            prog.Publicar = false;
            if (progresso != null) progresso(prog);
            await confirmarLote(new LoteSincronizacao
            {
                ContaId = conta.Id,
                Pasta = pasta,
                Mensagens = new List<Mensagem>(),
                ConferenciaPasta = true
            });
            prog.Etapa = pendentes == 0
                ? "Pasta completa no espelho"
                : "Pasta com pendencias no espelho";
            prog.Publicar = true;
            if (progresso != null) progresso(prog);
            prog.Publicar = false;

            resultado.Registro.Add(pasta.NomeExibicao + ": " + info.Total +
                " no servidor; escopo " + idsEscopo.Count +
                "; ja completas " + jaCompletas +
                "; baixadas/gravadas/relidas " + confirmadasPasta +
                "; pendentes " + pendentes +
                "; falhas " + falhasPasta +
                "; reconexoes " + reconexoesPasta + ".");
            return pendentes == 0 && falhasPasta == 0;
        }

        private static async Task<Mensagem> BaixarCompletaImapAsync(
            SessaoImap sessao, Conta conta, Pasta pasta, ItemEscopoImap item)
        {
            if (item.Tamanho > 0 &&
                item.Tamanho <= LimitesSincronizacao.MensagemCompletaImap)
            {
                List<string> resposta = await sessao.ComandoAsync(
                    "UID FETCH " + item.Uid +
                    " (UID FLAGS INTERNALDATE RFC822.SIZE BODYSTRUCTURE " +
                    "BODY.PEEK[])");
                sessao.ConferirOk(sessao.UltimaTag, resposta,
                    "Servidor recusou baixar a mensagem completa UID " +
                    item.Uid + ".");
                Mensagem completa = AnaliseImap.AnalisarFetchCompleta(
                    resposta, conta, pasta);
                if (completa != null)
                {
                    completa.TamanhoServidor = item.Tamanho;
                    completa.Lida = item.Lida || completa.Lida;
                }
                return completa;
            }

            // Grande (ou tamanho desconhecido): cabeçalho + estrutura,
            // depois só as partes de texto. Anexo vira metadado com
            // parte do servidor para baixar sob demanda.
            List<string> cabecalho = await sessao.ComandoAsync(
                "UID FETCH " + item.Uid +
                " (UID FLAGS INTERNALDATE RFC822.SIZE BODYSTRUCTURE " +
                "BODY.PEEK[HEADER.FIELDS (FROM TO CC SUBJECT DATE " +
                "MESSAGE-ID CONTENT-TYPE REPLY-TO LIST-UNSUBSCRIBE " +
                "AUTHENTICATION-RESULTS RETURN-PATH X-MAILER PRECEDENCE)])");
            sessao.ConferirOk(sessao.UltimaTag, cabecalho,
                "Servidor recusou o cabecalho da mensagem UID " + item.Uid + ".");
            List<ParteImap> partes;
            Mensagem mensagem = AnaliseImap.AnalisarFetchCabecalhoEstrutura(
                cabecalho, conta, pasta, out partes);
            if (mensagem == null) return null;
            mensagem.TamanhoServidor = item.Tamanho;
            mensagem.Lida = item.Lida || mensagem.Lida;

            bool achouTexto = false;
            foreach (ParteImap parte in partes)
            {
                if (!parte.EhTexto) continue;
                if (parte.Tamanho > LimitesSincronizacao.CaracteresCorpo)
                    throw new ErroRede("tamanho",
                        "parte de texto da mensagem UID " + item.Uid +
                        " passa do limite deste aparelho; ficou pendente.");
                List<string> respostaParte = await sessao.ComandoAsync(
                    "UID FETCH " + item.Uid + " (BODY.PEEK[" +
                    parte.Numero + "])");
                sessao.ConferirOk(sessao.UltimaTag, respostaParte,
                    "Servidor recusou a parte de texto da mensagem UID " +
                    item.Uid + ".");
                string bruto = AnaliseImap.ExtrairLiteralFetch(respostaParte);
                string texto = AnaliseImap.DecodificarParteTexto(bruto, parte);
                if (parte.Subtipo == "html")
                {
                    if (string.IsNullOrEmpty(mensagem.CorpoHtml))
                        mensagem.CorpoHtml = AnaliseImap.Limitar(
                            Mime.SanitizarHtml(texto, true));
                }
                else if (string.IsNullOrEmpty(mensagem.CorpoTexto))
                {
                    mensagem.CorpoTexto = AnaliseImap.Limitar(texto.Trim());
                }
                achouTexto = true;
            }
            if (!achouTexto &&
                !partes.Any(parte => parte.EhAnexo))
                throw new ErroRede("parsing",
                    "mensagem UID " + item.Uid +
                    " nao tem parte de texto baixavel; ficou pendente " +
                    "em vez de aparecer como sincronizada sem corpo.");
            if (string.IsNullOrEmpty(mensagem.CorpoTexto) &&
                !string.IsNullOrEmpty(mensagem.CorpoHtml))
                mensagem.CorpoTexto = AnaliseImap.Limitar(
                    Mime.HtmlParaTexto(mensagem.CorpoHtml));
            string previa = mensagem.CorpoTexto
                .Replace("\r", " ").Replace("\n", " ").Trim();
            mensagem.Previa = previa.Length > 140
                ? previa.Substring(0, 140) : previa;
            mensagem.CorpoBaixado = true;
            return mensagem;
        }

        private static string ObterCab(Dictionary<string, string> cabecalhos, string nome)
        {
            string valor;
            return cabecalhos.TryGetValue(nome, out valor) ? valor : "";
        }

        public static string ExtrairNomePasta(string linhaList)
        {
            return AnaliseImap.ExtrairNomePasta(linhaList);
        }

        public static string NomeAmigavelPasta(string nomeServidor)
        {
            return AnaliseImap.NomeAmigavelPasta(nomeServidor);
        }

        /// <summary>
        /// Baixa a mensagem completa sob demanda e devolve uma cópia
        /// nova: quem chama grava criptografado, relê e só então mostra.
        /// </summary>
        public static async Task<Mensagem> BaixarCompletaImapAsync(
            Conta conta, string segredo, Mensagem mensagem)
        {
            using (SessaoImap sessao = new SessaoImap())
            {
                await sessao.AbrirAsync(conta, segredo);
                List<string> selecao = await sessao.ComandoAsync(
                    "SELECT " + Citar(mensagem.PastaServidor));
                sessao.ConferirOk(sessao.UltimaTag, selecao,
                    "Nao consegui abrir a pasta da mensagem.");
                long uid;
                if (!long.TryParse(mensagem.IdServidor, out uid))
                    throw new ErroRede("imap",
                        "Mensagem sem UID do servidor; sincronize de novo.");
                Pasta pasta = new Pasta
                {
                    ContaId = conta.Id,
                    NomeServidor = mensagem.PastaServidor,
                    NomeExibicao = AnaliseImap.NomeAmigavelPasta(
                        mensagem.PastaServidor)
                };
                Mensagem completa = await BaixarCompletaImapAsync(
                    sessao, conta, pasta, new ItemEscopoImap
                    {
                        Uid = uid,
                        Tamanho = mensagem.TamanhoServidor,
                        Lida = mensagem.Lida
                    });
                if (completa == null || !completa.CorpoBaixado)
                    throw new ErroRede("imap",
                        "O servidor nao devolveu a mensagem completa. " +
                        "Tente sincronizar de novo.");
                await sessao.FecharAsync();
                return completa;
            }
        }

        public static void AplicarMime(Mensagem mensagem, MensagemMime mime)
        {
            AnaliseImap.AplicarCorpo(mensagem, mime);
        }

        /// <summary>
        /// Anexo sob demanda (IMAP por parte; POP3 relendo a mensagem).
        /// Devolve base64 para quem chama gravar no espelho antes de
        /// oferecer salvar/abrir. Teto claro neste aparelho.
        /// </summary>
        public static async Task<string> BaixarAnexoAsync(Conta conta,
            string segredo, Mensagem mensagem, Anexo anexo)
        {
            if (anexo.Tamanho > LimitesSincronizacao.AnexoSobDemanda)
                throw new ErroRede("tamanho",
                    "Este anexo passa de " +
                    (LimitesSincronizacao.AnexoSobDemanda / (1024 * 1024)) +
                    " MB e nao e baixado neste aparelho. " +
                    "Abra pelo provedor num aparelho maior.");
            if (conta.ProtocoloRecebimento == "pop3")
            {
                Mensagem completa = await BaixarCompletaPop3Async(
                    conta, segredo, mensagem);
                Anexo achado = completa.Anexos.FirstOrDefault(a =>
                    string.Equals(a.Nome, anexo.Nome,
                        StringComparison.OrdinalIgnoreCase));
                if (achado == null ||
                    string.IsNullOrEmpty(achado.ConteudoBase64))
                    throw new ErroRede("pop3",
                        "Nao achei os bytes deste anexo no servidor POP3.");
                return achado.ConteudoBase64;
            }
            if (string.IsNullOrEmpty(anexo.ParteServidor))
                throw new ErroRede("imap",
                    "Este anexo nao tem parte do servidor registrada; " +
                    "sincronize de novo para baixar os metadados.");
            using (SessaoImap sessao = new SessaoImap())
            {
                await sessao.AbrirAsync(conta, segredo);
                List<string> selecao = await sessao.ComandoAsync(
                    "SELECT " + Citar(mensagem.PastaServidor));
                sessao.ConferirOk(sessao.UltimaTag, selecao,
                    "Nao consegui abrir a pasta da mensagem.");
                List<string> resposta = await sessao.ComandoAsync(
                    "UID FETCH " + mensagem.IdServidor + " (BODY.PEEK[" +
                    anexo.ParteServidor + "])");
                sessao.ConferirOk(sessao.UltimaTag, resposta,
                    "O servidor recusou baixar o anexo.");
                string bruto = AnaliseImap.ExtrairLiteralFetch(resposta);
                byte[] bytes = AnaliseImap.DecodificarParteBytes(
                    bruto, anexo.Codificacao);
                if (bytes.Length == 0)
                    throw new ErroRede("imap",
                        "O servidor devolveu o anexo vazio.");
                if (bytes.Length > LimitesSincronizacao.AnexoSobDemanda)
                    throw new ErroRede("tamanho",
                        "Este anexo passa do limite deste aparelho.");
                await sessao.FecharAsync();
                return Convert.ToBase64String(bytes);
            }
        }

        public static async Task AcaoImapAsync(Conta conta, string segredo, Mensagem mensagem,
            string acao, string pastaDestino)
        {
            using (SessaoImap sessao = new SessaoImap())
            {
                await sessao.AbrirAsync(conta, segredo);
                List<string> selecao = await sessao.ComandoAsync("SELECT " + Citar(mensagem.PastaServidor));
                sessao.ConferirOk(sessao.UltimaTag, selecao, "Nao consegui abrir a pasta da mensagem.");
                string uid = mensagem.IdServidor;
                if (acao == "lida" || acao == "nao-lida")
                {
                    string comando = "UID STORE " + uid + (acao == "lida" ? " +FLAGS (\\Seen)" : " -FLAGS (\\Seen)");
                    List<string> r = await sessao.ComandoAsync(comando);
                    sessao.ConferirOk(sessao.UltimaTag, r, "O servidor recusou marcar a mensagem.");
                }
                else if (acao == "mover" || acao == "arquivar" || acao == "apagar")
                {
                    if (string.IsNullOrEmpty(pastaDestino))
                    {
                        // Sem destino conhecido: marca apagada sem EXPUNGE em massa.
                        List<string> r = await sessao.ComandoAsync("UID STORE " + uid + " +FLAGS (\\Deleted)");
                        sessao.ConferirOk(sessao.UltimaTag, r, "O servidor recusou apagar a mensagem.");
                    }
                    else if (sessao.Capacidades.Contains("MOVE"))
                    {
                        List<string> r = await sessao.ComandoAsync("UID MOVE " + uid + " " + Citar(pastaDestino));
                        sessao.ConferirOk(sessao.UltimaTag, r, "O servidor recusou mover a mensagem.");
                    }
                    else
                    {
                        List<string> copia = await sessao.ComandoAsync("UID COPY " + uid + " " + Citar(pastaDestino));
                        sessao.ConferirOk(sessao.UltimaTag, copia, "O servidor recusou copiar a mensagem para " + pastaDestino + ".");
                        List<string> marca = await sessao.ComandoAsync("UID STORE " + uid + " +FLAGS (\\Deleted)");
                        sessao.ConferirOk(sessao.UltimaTag, marca,
                            "Copiei para " + pastaDestino + ", mas o servidor recusou marcar a original como apagada.");
                    }
                }
                await sessao.FecharAsync();
            }
        }

        // ---------------- POP3 ----------------

        // POP3 sem parte seletiva: escopo recente por UIDL e RETR completo das
        // faltantes em lotes confirmados; nada é apagado do servidor (sem DELE).
        /// <summary>
        /// POP3 na mesma ordem: escopo recente por UIDL, RETR completo
        /// das faltantes em lotes confirmados (gravar, reler, publicar).
        /// Nada e apagado do servidor (sem DELE).
        /// </summary>
        public static async Task<ResultadoSincronizacao> SincronizarPop3Async(
            Conta conta, string segredo, int teto, bool maximoProvedor,
            HashSet<string> completasLocais, bool segundoPlano,
            CancellationToken? cancelamento,
            ConfirmarLoteAsync confirmarLote,
            Action<ProgressoSincronizacao> progresso = null)
        {
            ResultadoSincronizacao resultado = new ResultadoSincronizacao();
            ProgressoSincronizacao prog = new ProgressoSincronizacao
                { Etapa = "Conectando e autenticando", Pasta = "Caixa de entrada" };
            if (progresso != null) progresso(prog);
            Pasta pasta = new Pasta
            {
                ContaId = conta.Id, NomeServidor = "INBOX",
                NomeExibicao = "Caixa de entrada"
            };
            resultado.Pastas.Add(pasta);
            long escopo = LimitesSincronizacao.EscopoPasta(
                true, segundoPlano, teto, teto, maximoProvedor);
            using (ConexaoSegura conexao = new ConexaoSegura())
            {
                await AbrirPop3Async(conexao, conta, segredo);
                resultado.ServidorAlcancado = true;
                resultado.LoginOk = true;
                await conexao.EscreverLinhaAsync("STAT");
                string stat = await LerPop3Async(conexao, "STAT");
                string[] partesStat = stat.Split(' ');
                int total = 0;
                if (partesStat.Length > 1)
                    int.TryParse(partesStat[1], out total);

                Dictionary<int, string> uidls = new Dictionary<int, string>();
                await conexao.EscreverLinhaAsync("UIDL");
                string primeira = await LerPop3Async(conexao, "UIDL");
                if (!primeira.StartsWith("+OK"))
                    throw new ErroRede("pop3",
                        "O servidor POP3 nao oferece UIDL; sem identificador " +
                        "estavel eu nao sincronizo para nao duplicar nem " +
                        "pular mensagem. Use IMAP se o provedor oferecer.");
                foreach (string linha in await LerMultilinhaPop3Async(conexao))
                {
                    string[] p = linha.Split(new[] { ' ' }, 2);
                    int numero;
                    if (p.Length == 2 && int.TryParse(p[0], out numero))
                        uidls[numero] = p[1].Trim();
                }
                Dictionary<int, long> tamanhos = new Dictionary<int, long>();
                await conexao.EscreverLinhaAsync("LIST");
                string lista = await LerPop3Async(conexao, "LIST");
                if (lista.StartsWith("+OK"))
                {
                    foreach (string linha in
                             await LerMultilinhaPop3Async(conexao))
                    {
                        string[] p = linha.Split(new[] { ' ' }, 2);
                        int numero; long tamanho;
                        if (p.Length == 2 &&
                            int.TryParse(p[0], out numero) &&
                            long.TryParse(p[1].Trim(), out tamanho))
                            tamanhos[numero] = tamanho;
                    }
                }

                int inicio = escopo >= total ? 1
                    : Math.Max(1, (int)(total - escopo + 1));
                List<int> numerosEscopo = new List<int>();
                List<string> idsEscopo = new List<string>();
                for (int numero = inicio; numero <= total; numero++)
                {
                    string uidl;
                    if (!uidls.TryGetValue(numero, out uidl)) continue;
                    numerosEscopo.Add(numero);
                    idsEscopo.Add(uidl);
                }
                List<string> faltantes = OrdemSincronizacao.Faltantes(
                    idsEscopo, completasLocais);
                HashSet<string> conjuntoFaltantes =
                    new HashSet<string>(faltantes);
                int jaCompletas = idsEscopo.Count - faltantes.Count;

                pasta.TotalServidor = total;
                pasta.EscopoConfigurado = escopo > int.MaxValue
                    ? int.MaxValue : (int)escopo;
                pasta.TotalEscopoServidor = idsEscopo.Count;
                pasta.CompletasLocaisEscopo = jaCompletas;
                pasta.PendentesEscopo = faltantes.Count;
                pasta.UltimaConferenciaUtc = DateTime.UtcNow;

                resultado.PastasEncontradas = 1;
                resultado.PastasSelecionadas = 1;
                resultado.PastaSelecionada = "INBOX";
                resultado.TotalServidor = total;
                resultado.EscopoCaixaEntrada = idsEscopo.Count;
                resultado.FaixaConsultada = total == 0
                    ? "caixa POP3 vazia"
                    : "mensagens " + inicio + "-" + total + " de " + total +
                      " (escopo " + idsEscopo.Count + " recente(s))";
                resultado.JaCompletas = jaCompletas;

                prog.Etapa = faltantes.Count == 0
                    ? "Escopo ja completo no espelho"
                    : "Baixando mensagens completas";
                prog.TotalServidor = total;
                prog.Escopo = idsEscopo.Count;
                prog.ABaixar = faltantes.Count;
                prog.JaCompletas = jaCompletas;
                prog.Pendentes = faltantes.Count;
                if (progresso != null) progresso(prog);

                int confirmadas = 0;
                int falhas = 0;
                List<Mensagem> lote = new List<Mensagem>();
                long bytesLote = 0;
                DateTime inicioLote = DateTime.UtcNow;
                Func<Task> confirmar = async () =>
                {
                    if (lote.Count == 0) return;
                    prog.Etapa = "Gravando lote no espelho criptografado";
                    prog.Publicar = false;
                    if (progresso != null) progresso(prog);
                    pasta.CompletasLocaisEscopo =
                        jaCompletas + confirmadas + lote.Count;
                    pasta.PendentesEscopo = Math.Max(0,
                        faltantes.Count - confirmadas - lote.Count);
                    pasta.UltimaConferenciaUtc = DateTime.UtcNow;
                    ResultadoConfirmacaoLote confirmacao =
                        await confirmarLote(new LoteSincronizacao
                        {
                            ContaId = conta.Id,
                            Pasta = pasta,
                            Mensagens = new List<Mensagem>(lote)
                        });
                    confirmadas += lote.Count;
                    resultado.BaixadasCompletas += lote.Count;
                    resultado.Gravadas += confirmacao.Gravadas;
                    resultado.Relidas += confirmacao.Relidas;
                    resultado.Importadas += confirmacao.Novas;
                    resultado.JaExistentes += confirmacao.JaExistentes;
                    prog.Etapa = "Lote gravado, relido e publicado";
                    prog.Baixados = confirmadas;
                    prog.Gravadas = confirmadas;
                    prog.Relidas = confirmadas;
                    prog.Importadas = resultado.Importadas;
                    prog.JaExistentes = resultado.JaExistentes;
                    prog.Pendentes = Math.Max(0,
                        faltantes.Count - confirmadas);
                    prog.Publicar = true;
                    if (progresso != null) progresso(prog);
                    prog.Publicar = false;
                    lote.Clear();
                    bytesLote = 0;
                    inicioLote = DateTime.UtcNow;
                };

                // Mais recentes primeiro, como no IMAP.
                List<int> paraBaixarPop3 = new List<int>(numerosEscopo);
                paraBaixarPop3.Reverse();
                foreach (int numero in paraBaixarPop3)
                {
                    string uidl = uidls[numero];
                    if (!conjuntoFaltantes.Contains(uidl)) continue;
                    if (cancelamento.HasValue &&
                        cancelamento.Value.IsCancellationRequested)
                    {
                        RegistrarFalha(resultado,
                            "Limite de tempo atingido; " +
                            (faltantes.Count - confirmadas - lote.Count) +
                            " mensagem(ns) POP3 ficaram pendentes e " +
                            "retomam na proxima sincronizacao.");
                        break;
                    }
                    long tamanho;
                    tamanhos.TryGetValue(numero, out tamanho);
                    if (tamanho > LimitesSincronizacao.MensagemCompletaPop3)
                    {
                        falhas++;
                        resultado.Falhas++;
                        RegistrarFalha(resultado,
                            "Mensagem POP3 " + numero + " passa de " +
                            (LimitesSincronizacao.MensagemCompletaPop3 /
                                (1024 * 1024)) +
                            " MB; POP3 nao baixa so o texto, entao ela " +
                            "ficou pendente em vez de sincronizada sem corpo.");
                        continue;
                    }
                    try
                    {
                        Mensagem mensagem = await BaixarCompletaPop3Async(
                            conexao, conta, numero, uidl, tamanho);
                        lote.Add(mensagem);
                        bytesLote += Math.Max(1024, tamanho);
                        prog.Etapa = "Baixando mensagens completas";
                        prog.Baixados = confirmadas + lote.Count;
                        prog.Pendentes = Math.Max(0, faltantes.Count -
                            confirmadas - lote.Count);
                        prog.Falhas = resultado.Falhas;
                        if (progresso != null) progresso(prog);
                        // Mesmo lote adaptativo do IMAP (0.2.9); antes o
                        // POP3 ignorava segundo plano e usava sempre 5.
                        if (LimitesSincronizacao.DeveConfirmarLote(
                                segundoPlano, lote.Count, bytesLote,
                                (DateTime.UtcNow - inicioLote).TotalSeconds))
                            await confirmar();
                    }
                    catch (ErroPersistencia)
                    {
                        throw;
                    }
                    catch (Exception excecao)
                    {
                        falhas++;
                        resultado.Falhas++;
                        ErroRede erro = excecao as ErroRede;
                        RegistrarFalha(resultado,
                            "Mensagem POP3 " + numero + " falhou" +
                            (erro == null ? "" : " na etapa " + erro.Etapa) +
                            ": " + (erro == null
                                ? ConexaoSegura.Descrever(excecao)
                                : erro.Message) + " Ficou pendente.");
                        if (erro != null && (erro.Etapa == "leitura" ||
                                             erro.Etapa == "rede" ||
                                             erro.Etapa == "envio"))
                            break;
                    }
                }
                await confirmar();

                int pendentes = Math.Max(0, faltantes.Count - confirmadas);
                pasta.CompletasLocaisEscopo = jaCompletas + confirmadas;
                pasta.PendentesEscopo = pendentes;
                pasta.UltimaConferenciaUtc = DateTime.UtcNow;
                resultado.Pendentes = pendentes;
                resultado.CaixaEntradaCompleta =
                    pendentes == 0 && falhas == 0;
                resultado.CaixaEntradaOk = resultado.CaixaEntradaCompleta;
                if (resultado.CaixaEntradaCompleta)
                    resultado.PastasCompletas = 1;
                else
                    resultado.PastasPendentes = 1;

                prog.Etapa = "Conferindo pasta no espelho";
                prog.Pendentes = pendentes;
                if (progresso != null) progresso(prog);
                await confirmarLote(new LoteSincronizacao
                {
                    ContaId = conta.Id,
                    Pasta = pasta,
                    Mensagens = new List<Mensagem>(),
                    ConferenciaPasta = true
                });
                prog.Etapa = pendentes == 0
                    ? "Pasta completa no espelho"
                    : "Pasta com pendencias no espelho";
                prog.Publicar = true;
                if (progresso != null) progresso(prog);
                prog.Publicar = false;

                resultado.Registro.AddRange(conexao.Registro);
                resultado.Registro.Add("POP3: escopo " + idsEscopo.Count +
                    "; ja completas " + jaCompletas +
                    "; baixadas/gravadas/relidas " + confirmadas +
                    "; pendentes " + pendentes +
                    "; nada foi apagado do servidor.");
                resultado.Registro.Add(resultado.ResumoDiagnostico());
                try { await conexao.EscreverLinhaAsync("QUIT"); }
                catch (Exception) { }
            }
            return resultado;
        }

        private static async Task<Mensagem> BaixarCompletaPop3Async(
            ConexaoSegura conexao, Conta conta, int numero, string uidl,
            long tamanho)
        {
            await conexao.EscreverLinhaAsync("RETR " + numero);
            string retr = await LerPop3Async(conexao, "RETR");
            if (!retr.StartsWith("+OK"))
                throw new ErroRede("pop3",
                    "O servidor recusou baixar a mensagem " + numero +
                    ": " + Resumir(retr));
            string bruto = string.Join("\r\n",
                (await LerMultilinhaPop3Async(conexao)).ToArray());
            MensagemMime mime = Mime.Analisar(bruto);
            Mensagem mensagem = new Mensagem
            {
                ContaId = conta.Id,
                PastaServidor = "INBOX",
                IdServidor = uidl,
                TamanhoServidor = tamanho
            };
            string nome, email;
            Mime.AnalisarEndereco(mime.Cabecalho("From"), out nome, out email);
            mensagem.Remetente = nome;
            mensagem.RemetenteEmail = email;
            mensagem.Destinatarios =
                Mime.DecodificarCabecalho(mime.Cabecalho("To"));
            mensagem.Assunto =
                Mime.DecodificarCabecalho(mime.Cabecalho("Subject"));
            if (string.IsNullOrEmpty(mensagem.Assunto))
                mensagem.Assunto = "(sem assunto)";
            mensagem.IdMensagem =
                mime.Cabecalho("Message-ID").Trim().Trim('<', '>');
            mensagem.ResponderPara =
                Mime.DecodificarCabecalho(mime.Cabecalho("Reply-To"));
            mensagem.DataUtc = Mime.AnalisarData(mime.Cabecalho("Date"));
            AnaliseImap.AplicarCorpo(mensagem, mime);
            return mensagem;
        }

        private static async Task AbrirPop3Async(ConexaoSegura conexao, Conta conta, string segredo)
        {
            await conexao.ConectarAsync(conta.ServidorRecebimento, conta.PortaRecebimento,
                conta.TlsImplicitoRecebimento);
            string saudacao = await conexao.LerLinhaAsync();
            if (!saudacao.StartsWith("+OK"))
                throw new ErroRede("pop3", "O servidor nao respondeu como POP3: " + Resumir(saudacao));
            if (!conta.TlsImplicitoRecebimento)
            {
                await conexao.EscreverLinhaAsync("STLS");
                string stls = await conexao.LerLinhaAsync();
                if (!stls.StartsWith("+OK"))
                    throw new ErroRede("tls", "O servidor POP3 nao aceitou STLS e eu nao envio senha sem TLS. Use a porta 995.");
                await conexao.IniciarTlsAsync(conta.ServidorRecebimento);
            }
            {
                await conexao.EscreverLinhaAsync("USER " + conta.Usuario);
                string usuario = await conexao.LerLinhaAsync();
                if (!usuario.StartsWith("+OK"))
                    throw new ErroRede("autenticacao", "O servidor POP3 recusou o usuario: " + Resumir(usuario));
                await conexao.EscreverLinhaAsync("PASS " + segredo);
                string senha = await conexao.LerLinhaAsync();
                if (!senha.StartsWith("+OK"))
                    throw new ErroRede("autenticacao", DicaSenhaRecusada(conta, senha) + " Servidor: " + Resumir(senha));
            }
            conexao.Registro.Add("Login POP3 aceito.");
        }

        private static async Task<string> LerPop3Async(ConexaoSegura conexao, string comando)
        {
            string linha = await conexao.LerLinhaAsync();
            if (linha.StartsWith("-ERR") && comando != "TOP")
                throw new ErroRede("pop3", "O servidor recusou " + comando + ": " + Resumir(linha));
            return linha;
        }

        private static async Task<List<string>> LerMultilinhaPop3Async(ConexaoSegura conexao)
        {
            List<string> linhas = new List<string>();
            long caracteres = 0;
            while (true)
            {
                string linha = await conexao.LerLinhaAsync();
                if (linha == ".") return linhas;
                if (linha.StartsWith("..")) linha = linha.Substring(1);
                linhas.Add(linha);
                caracteres += linha.Length + 2;
                if (linhas.Count > 200000 ||
                    caracteres > LimitesSincronizacao.MensagemCompletaPop3)
                    throw new ErroRede("tamanho",
                        "Mensagem POP3 grande demais para este aparelho; " +
                        "ficou pendente, sem apagar nada do servidor.");
            }
        }

        public static async Task<Mensagem> BaixarCompletaPop3Async(
            Conta conta, string segredo, Mensagem mensagem)
        {
            using (ConexaoSegura conexao = new ConexaoSegura())
            {
                await AbrirPop3Async(conexao, conta, segredo);
                await conexao.EscreverLinhaAsync("UIDL");
                string primeira = await LerPop3Async(conexao, "UIDL");
                int numeroAchado = 0;
                if (primeira.StartsWith("+OK"))
                {
                    foreach (string linha in
                             await LerMultilinhaPop3Async(conexao))
                    {
                        string[] p = linha.Split(new[] { ' ' }, 2);
                        int numero;
                        if (p.Length == 2 && int.TryParse(p[0], out numero) &&
                            p[1].Trim() == mensagem.IdServidor)
                            numeroAchado = numero;
                    }
                }
                if (numeroAchado == 0)
                    throw new ErroRede("pop3",
                        "Nao achei mais esta mensagem no servidor POP3; " +
                        "ela pode ter sido removida por outro aparelho.");
                Mensagem completa = await BaixarCompletaPop3Async(
                    conexao, conta, numeroAchado, mensagem.IdServidor,
                    mensagem.TamanhoServidor);
                try { await conexao.EscreverLinhaAsync("QUIT"); }
                catch (Exception) { }
                return completa;
            }
        }

        // ---------------- SMTP ----------------

        // Envio SMTP: envelope por destinatário, DATA com ponto escapado e
        // aceite 250 conferido; sem aceite do servidor, não é “enviado”.
        public static async Task EnviarSmtpAsync(Conta conta, string segredo, string para,
            string cc, string assunto, string corpo, List<Anexo> anexos, List<string> registro)
        {
            using (ConexaoSegura conexao = new ConexaoSegura())
            {
                await AbrirSmtpAsync(conexao, conta, segredo);
                string mensagemBruta = Mime.MontarMensagemEnvio(conta.Nome, conta.Email,
                    para, cc, assunto, corpo, anexos);

                await ComandoSmtpAsync(conexao, "MAIL FROM:<" + conta.Email + ">", 250);
                List<string> destinatarios = Mime.ExtrairEnderecos(para);
                destinatarios.AddRange(Mime.ExtrairEnderecos(cc));
                if (destinatarios.Count == 0)
                    throw new ErroRede("smtp", "Nenhum destinatario valido. Confira o campo Para.");
                foreach (string destinatario in destinatarios)
                    await ComandoSmtpAsync(conexao, "RCPT TO:<" + destinatario + ">", 250, 251);
                await ComandoSmtpAsync(conexao, "DATA", 354);

                string comPontos = mensagemBruta.Replace("\r\n.", "\r\n..");
                if (comPontos.StartsWith(".")) comPontos = "." + comPontos;
                foreach (string linha in comPontos.Replace("\r\n", "\n").Split('\n'))
                    await conexao.EscreverLinhaAsync(linha);
                await conexao.EscreverLinhaAsync(".");
                string aceite = await LerSmtpAsync(conexao);
                if (!aceite.StartsWith("250"))
                    throw new ErroRede("smtp", "O servidor nao aceitou a mensagem: " + Resumir(aceite));
                registro.Add("Mensagem aceita pelo servidor SMTP.");
                try { await conexao.EscreverLinhaAsync("QUIT"); } catch (Exception) { }
            }
        }

        // Abertura SMTP: EHLO, STARTTLS exigido quando não há TLS implícito,
        // novo EHLO e AUTH PLAIN/LOGIN só dentro do TLS já estabelecido.
        private static async Task AbrirSmtpAsync(ConexaoSegura conexao, Conta conta, string segredo)
        {
            await conexao.ConectarAsync(conta.ServidorEnvio, conta.PortaEnvio, conta.TlsImplicitoEnvio);
            string saudacao = await LerSmtpAsync(conexao);
            if (!saudacao.StartsWith("220"))
                throw new ErroRede("smtp", "O servidor nao respondeu como SMTP: " + Resumir(saudacao));
            string extensoes = await ComandoSmtpAsync(conexao, "EHLO correiox-lumia", 250);
            if (!conta.TlsImplicitoEnvio)
            {
                if (!extensoes.ToUpperInvariant().Contains("STARTTLS"))
                    throw new ErroRede("tls", "O servidor SMTP nao oferece STARTTLS e eu nao envio senha sem TLS. Use a porta 465.");
                await ComandoSmtpAsync(conexao, "STARTTLS", 220);
                await conexao.IniciarTlsAsync(conta.ServidorEnvio);
                extensoes = await ComandoSmtpAsync(conexao, "EHLO correiox-lumia", 250);
            }

            if (extensoes.ToUpperInvariant().Contains("AUTH") &&
                     extensoes.ToUpperInvariant().Contains("PLAIN"))
            {
                string bruto = "\0" + conta.Usuario + "\0" + segredo;
                string codificado = Convert.ToBase64String(new UTF8Encoding(false).GetBytes(bruto));
                string resposta = await ComandoSmtpAsync(conexao, "AUTH PLAIN " + codificado, 235, 334);
                if (resposta.StartsWith("334"))
                {
                    await conexao.EscreverLinhaAsync(codificado);
                    string fim = await LerSmtpAsync(conexao);
                    if (!fim.StartsWith("235"))
                        throw new ErroRede("autenticacao", DicaSenhaRecusada(conta, fim) + " Servidor: " + Resumir(fim));
                }
            }
            else
            {
                await ComandoSmtpAsync(conexao, "AUTH LOGIN", 334);
                await conexao.EscreverLinhaAsync(Convert.ToBase64String(
                    new UTF8Encoding(false).GetBytes(conta.Usuario)));
                string pedeSenha = await LerSmtpAsync(conexao);
                if (!pedeSenha.StartsWith("334"))
                    throw new ErroRede("autenticacao", "Login SMTP recusado no usuario: " + Resumir(pedeSenha));
                await conexao.EscreverLinhaAsync(Convert.ToBase64String(
                    new UTF8Encoding(false).GetBytes(segredo)));
                string fim = await LerSmtpAsync(conexao);
                if (!fim.StartsWith("235"))
                    throw new ErroRede("autenticacao", DicaSenhaRecusada(conta, fim) + " Servidor: " + Resumir(fim));
            }
            conexao.Registro.Add("Login SMTP aceito.");
        }

        private static async Task<string> LerSmtpAsync(ConexaoSegura conexao)
        {
            StringBuilder tudo = new StringBuilder();
            while (true)
            {
                string linha = await conexao.LerLinhaAsync();
                tudo.AppendLine(linha);
                // Linha final: "250 texto" (espaço); continuação: "250-texto".
                if (linha.Length < 4 || linha[3] == ' ') return tudo.ToString().Trim();
            }
        }

        private static async Task<string> ComandoSmtpAsync(ConexaoSegura conexao, string comando,
            params int[] codigosAceitos)
        {
            await conexao.EscreverLinhaAsync(comando);
            string resposta = await LerSmtpAsync(conexao);
            int codigo = 0;
            if (resposta.Length >= 3) int.TryParse(resposta.Substring(0, 3), out codigo);
            foreach (int aceito in codigosAceitos)
                if (codigo == aceito) return resposta;
            string comandoSeguro = comando.StartsWith("AUTH") ? "AUTH" : comando.Split(' ')[0];
            throw new ErroRede("smtp", "O servidor recusou " + comandoSeguro + ": " + Resumir(resposta));
        }

        // ---------------- diagnóstico ----------------

        /// <summary>Testa recebimento e envio sem enviar mensagem. Erro nunca vazio.</summary>
        public static async Task<string> DiagnosticarAsync(Conta conta, string segredo)
        {
            StringBuilder relatorio = new StringBuilder();
            relatorio.AppendLine("Diagnostico CorreioX - " + DateTime.Now.ToString("dd/MM/yyyy HH:mm"));
            relatorio.AppendLine("Conta: " + conta.Email + " (" + conta.Provedor + ")");
            relatorio.AppendLine("Recebimento: " + conta.ProtocoloRecebimento.ToUpperInvariant() + " " +
                conta.ServidorRecebimento + ":" + conta.PortaRecebimento +
                (conta.TlsImplicitoRecebimento ? " TLS implicito" : " STARTTLS exigido"));
            relatorio.AppendLine("Envio: SMTP " + conta.ServidorEnvio + ":" + conta.PortaEnvio +
                (conta.TlsImplicitoEnvio ? " TLS implicito" : " STARTTLS exigido"));
            relatorio.AppendLine("Autenticacao: somente senha/senha de aplicativo " +
                "(guardada so no cofre do Windows; nao aparece aqui)");
            relatorio.AppendLine();

            try
            {
                if (conta.ProtocoloRecebimento == "pop3")
                {
                    using (ConexaoSegura conexao = new ConexaoSegura())
                    {
                        await AbrirPop3Async(conexao, conta, segredo);
                        foreach (string linha in conexao.Registro) relatorio.AppendLine("[OK] " + linha);
                        await conexao.EscreverLinhaAsync("STAT");
                        string stat = await LerPop3Async(conexao, "STAT");
                        relatorio.AppendLine("[OK] Caixa POP3 respondeu: " + Resumir(stat));
                        try { await conexao.EscreverLinhaAsync("QUIT"); } catch (Exception) { }
                    }
                }
                else
                {
                    using (SessaoImap sessao = new SessaoImap())
                    {
                        await sessao.AbrirAsync(conta, segredo);
                        foreach (string linha in sessao.Conexao.Registro) relatorio.AppendLine("[OK] " + linha);
                        List<string> lista = await sessao.ComandoAsync("LIST \"\" \"*\"");
                        int pastas = 0;
                        foreach (string linha in lista)
                            if (AnaliseImap.PastaSelecionavel(linha)) pastas++;
                        relatorio.AppendLine("[OK] Pastas IMAP selecionaveis: " + pastas);
                        List<string> selecao = await sessao.ComandoAsync("SELECT \"INBOX\"");
                        sessao.ConferirOk(sessao.UltimaTag, selecao,
                            "Nao consegui abrir a caixa de entrada.");
                        InfoSelecaoImap info = AnaliseImap.AnalisarSelecao(selecao);
                        relatorio.AppendLine("[OK] Caixa de entrada selecionada: " + info.Total +
                            " mensagem(ns) no servidor, UIDVALIDITY " + info.UidValidade + ".");
                        if (info.Total > 0)
                        {
                            List<string> fetch = await sessao.ComandoAsync(
                                "FETCH " + info.Total + " (UID FLAGS RFC822.SIZE)");
                            List<ItemEscopoImap> itens =
                                AnaliseImap.AnalisarFetchEscopo(fetch);
                            relatorio.AppendLine(itens.Count == 1
                                ? "[OK] Escopo da caixa de entrada respondeu (UID/tamanho da mais recente; conteudo nao mostrado)."
                                : "[FALHOU no parsing] O servidor respondeu, mas o escopo nao foi interpretado.");
                        }
                        await sessao.FecharAsync();
                    }
                }
            }
            catch (ErroRede erro)
            {
                relatorio.AppendLine("[FALHOU na etapa " + erro.Etapa + "] " + erro.Message);
                relatorio.AppendLine(ProximoPasso(erro));
                return relatorio.ToString();
            }
            catch (Exception excecao)
            {
                relatorio.AppendLine("[FALHOU] " + ConexaoSegura.Descrever(excecao));
                return relatorio.ToString();
            }

            try
            {
                using (ConexaoSegura conexao = new ConexaoSegura())
                {
                    await AbrirSmtpAsync(conexao, conta, segredo);
                    foreach (string linha in conexao.Registro) relatorio.AppendLine("[OK] " + linha);
                    relatorio.AppendLine("[OK] Envio autenticado pronto (nenhuma mensagem foi enviada no teste).");
                    try { await conexao.EscreverLinhaAsync("QUIT"); } catch (Exception) { }
                }
            }
            catch (ErroRede erro)
            {
                relatorio.AppendLine("[FALHOU na etapa " + erro.Etapa + "] " + erro.Message);
                relatorio.AppendLine("O recebimento funcionou; o problema e so no envio.");
                relatorio.AppendLine(ProximoPasso(erro));
                return relatorio.ToString();
            }
            catch (Exception excecao)
            {
                relatorio.AppendLine("[FALHOU] " + ConexaoSegura.Descrever(excecao));
                return relatorio.ToString();
            }

            relatorio.AppendLine();
            relatorio.AppendLine("Conexao e autenticacao OK. Isto NAO prova a sincronizacao: " +
                "toque em Sincronizar agora e confira baixadas completas, gravadas criptografadas, " +
                "relidas, pendentes e total visivel em Recentes. So aparece como sincronizado " +
                "o que foi baixado, gravado no espelho e relido dele.");
            return relatorio.ToString();
        }
    }
}
