// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Rede somente com TLS: implicito ou STARTTLS exigido, sem downgrade e sem
// aceitar certificado invalido (validacao padrao do Windows, nunca ignorada).
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Networking;
using Windows.Networking.Sockets;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public sealed class ErroRede : Exception
    {
        public string Etapa { get; private set; }
        public ErroRede(string etapa, string mensagem) : base(mensagem) { Etapa = etapa; }
    }

    /// <summary>Conexao de texto sobre StreamSocket com TLS obrigatorio.</summary>
    public sealed class ConexaoSegura : IDisposable
    {
        private StreamSocket _soquete;
        private Stream _entrada;
        private Stream _saida;
        private readonly Queue<byte> _reserva = new Queue<byte>();
        public List<string> Registro { get; private set; }

        public ConexaoSegura() { Registro = new List<string>(); }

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
            _reserva.Clear();
            AbrirFluxos();
            Registro.Add("STARTTLS estabelecido e certificado aceito pelo Windows.");
        }

        private void AbrirFluxos()
        {
            _entrada = _soquete.InputStream.AsStreamForRead();
            _saida = _soquete.OutputStream.AsStreamForWrite();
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

        private async Task<int> LerByteAsync()
        {
            if (_reserva.Count > 0) return _reserva.Dequeue();
            byte[] buffer = new byte[4096];
            int lidos;
            try
            {
                using (CancellationTokenSource limite = new CancellationTokenSource(60000))
                    lidos = await _entrada.ReadAsync(buffer, 0, buffer.Length, limite.Token);
            }
            catch (OperationCanceledException)
            {
                throw new ErroRede("leitura", "O servidor demorou demais para responder. Tente de novo; se repetir, confira a rede.");
            }
            catch (Exception excecao)
            {
                throw new ErroRede("leitura", "A conexao caiu lendo a resposta (" + Descrever(excecao) + ").");
            }
            if (lidos == 0) return -1;
            for (int i = 1; i < lidos; i++) _reserva.Enqueue(buffer[i]);
            return buffer[0];
        }

        public async Task<string> LerLinhaAsync()
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                int b = await LerByteAsync();
                if (b < 0)
                {
                    if (sb.Length == 0)
                        throw new ErroRede("leitura", "O servidor encerrou a conexao sem responder. Confira servidor, porta e TLS.");
                    break;
                }
                if (b == '\n') break;
                if (b != '\r') sb.Append((char)b);
                if (sb.Length > 4 * 1024 * 1024)
                    throw new ErroRede("leitura", "Resposta do servidor grande demais para este aparelho; sincronizacao interrompida sem apagar nada.");
            }
            return sb.ToString();
        }

        public async Task<byte[]> LerExatoAsync(int quantidade)
        {
            byte[] resultado = new byte[quantidade];
            int posicao = 0;
            while (posicao < quantidade && _reserva.Count > 0)
                resultado[posicao++] = _reserva.Dequeue();
            while (posicao < quantidade)
            {
                int lidos;
                try
                {
                    using (CancellationTokenSource limite = new CancellationTokenSource(60000))
                        lidos = await _entrada.ReadAsync(resultado, posicao,
                            quantidade - posicao, limite.Token);
                }
                catch (Exception excecao)
                {
                    throw new ErroRede("leitura", "A conexao caiu no meio da mensagem (" + Descrever(excecao) + ").");
                }
                if (lidos == 0)
                    throw new ErroRede("leitura", "O servidor encerrou a conexao no meio da mensagem.");
                posicao += lidos;
            }
            return resultado;
        }

        public void Dispose()
        {
            try { if (_entrada != null) _entrada.Dispose(); } catch (Exception) { }
            try { if (_saida != null) _saida.Dispose(); } catch (Exception) { }
            try { if (_soquete != null) _soquete.Dispose(); } catch (Exception) { }
        }
    }

    /// <summary>Linha de progresso com numeros reais da sincronizacao.</summary>
    public sealed class ProgressoSincronizacao
    {
        public string Etapa = "";
        public string Pasta = "";
        public int TotalServidor;
        public int ABaixar;
        public int Baixados;
        public int Importadas;
        public int JaExistentes;
        public int Falhas;

        public string Texto()
        {
            string texto = Etapa;
            if (!string.IsNullOrEmpty(Pasta)) texto += " - " + Pasta;
            texto += ": " + Baixados + "/" + ABaixar + " cabecalho(s)";
            if (TotalServidor > 0) texto += " de " + TotalServidor + " no servidor";
            texto += "; novas " + Importadas + "; ja existentes " + JaExistentes +
                     "; falhas " + Falhas + ".";
            return texto;
        }
    }

    public sealed class ResultadoSincronizacao
    {
        public List<Pasta> Pastas = new List<Pasta>();
        public List<Mensagem> Mensagens = new List<Mensagem>();
        public List<string> Registro = new List<string>();
        public int Novas;
        public int PastasEncontradas;
        public string PastaSelecionada = "";
        public int TotalServidor;
        public int UidsRecentes;
        public int CabecalhosBaixados;
        public int Importadas;
        public int JaExistentes;
        public int FalhasParsing;
        public string PrimeiraFalha = "";
        public string FaixaConsultada = "";
        public bool CaixaEntradaOk;

        public string ResumoDiagnostico()
        {
            return "Pastas encontradas: " + PastasEncontradas +
                "; pasta principal: " + (string.IsNullOrEmpty(PastaSelecionada) ? "(nenhuma)" : PastaSelecionada) +
                "; total no servidor: " + TotalServidor +
                "; faixa consultada: " + (string.IsNullOrEmpty(FaixaConsultada) ? "(nenhuma)" : FaixaConsultada) +
                "; UIDs recentes: " + UidsRecentes +
                "; cabecalhos baixados: " + CabecalhosBaixados +
                "; importadas: " + Importadas +
                "; ja existentes: " + JaExistentes +
                "; falhas de parsing: " + FalhasParsing +
                (string.IsNullOrEmpty(PrimeiraFalha) ? "" : "; primeira falha: " + PrimeiraFalha);
        }
    }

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

            public async Task<List<string>> LerAteTagAsync(string tag, bool aceitarContinuacao)
            {
                List<string> linhas = new List<string>();
                while (true)
                {
                    string linha = await Conexao.LerLinhaAsync();
                    // Literal IMAP {n} no fim da linha: le n bytes e continua.
                    int literal = TamanhoLiteral(linha);
                    while (literal >= 0)
                    {
                        byte[] bytes = await Conexao.LerExatoAsync(literal);
                        linha += "\n" + Mime.DecodificarBytes(bytes, "iso-8859-1");
                        string continuacao = await Conexao.LerLinhaAsync();
                        linha += continuacao;
                        literal = TamanhoLiteral(continuacao);
                    }
                    linhas.Add(linha);
                    if (aceitarContinuacao && linha.StartsWith("+"))
                    {
                        // Continuacao inesperada: responde vazio para receber a resposta final.
                        await Conexao.EscreverLinhaAsync("");
                        continue;
                    }
                    if (linha.StartsWith(tag + " ")) return linhas;
                    if (linhas.Count > 20000)
                        throw new ErroRede("imap", "Resposta IMAP grande demais; interrompi sem apagar nada.");
                }
            }

            private static int TamanhoLiteral(string linha)
            {
                if (!linha.EndsWith("}")) return -1;
                int abre = linha.LastIndexOf('{');
                if (abre < 0) return -1;
                string numero = linha.Substring(abre + 1, linha.Length - abre - 2);
                int valor;
                if (!int.TryParse(numero, out valor) || valor < 0) return -1;
                if (valor > 25 * 1024 * 1024)
                    throw new ErroRede("imap", "Mensagem maior que 25 MB; nao baixei neste aparelho.");
                return valor;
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

        public static Task<ResultadoSincronizacao> SincronizarImapAsync(
            Conta conta, string segredo, int tetoPorPasta)
        {
            return SincronizarImapAsync(conta, segredo, tetoPorPasta, null, false, null);
        }

        /// <summary>
        /// Caixa de entrada primeiro, FETCH em lotes e importacao parcial:
        /// uma pasta lenta/quebrada do Gmail nao pode esconder as mensagens
        /// ja baixadas. Antes eram ate 12 pastas x 50 FETCH individuais e so
        /// importava no fim; se qualquer etapa demorasse/falhasse, nada aparecia.
        /// </summary>
        public static async Task<ResultadoSincronizacao> SincronizarImapAsync(
            Conta conta, string segredo, int tetoPorPasta,
            IDictionary<string, Pasta> pastasConhecidas, bool somenteCaixaEntrada,
            CancellationToken? cancelamento,
            Action<ProgressoSincronizacao> progresso = null)
        {
            ResultadoSincronizacao resultado = new ResultadoSincronizacao();
            ProgressoSincronizacao prog = new ProgressoSincronizacao
                { Etapa = "Conectando e autenticando" };
            if (progresso != null) progresso(prog);
            DateTime inicioSync = DateTime.UtcNow;
            using (SessaoImap sessao = new SessaoImap())
            {
                await sessao.AbrirAsync(conta, segredo);
                List<string> lista = await sessao.ComandoAsync("LIST \"\" \"*\"");
                sessao.ConferirOk(sessao.UltimaTag, lista, "Nao consegui listar as pastas.");
                foreach (string linha in lista)
                {
                    if (!AnaliseImap.PastaSelecionavel(linha)) continue;
                    string nome = AnaliseImap.ExtrairNomePasta(linha);
                    if (string.IsNullOrEmpty(nome)) continue;
                    if (resultado.Pastas.Exists(p => p.NomeServidor == nome)) continue;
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
                        : string.Compare(a.NomeServidor, b.NomeServidor, StringComparison.OrdinalIgnoreCase);
                });
                if (somenteCaixaEntrada)
                    resultado.Pastas.RemoveAll(p => p.NomeServidor != "INBOX");
                else if (resultado.Pastas.Count > 10)
                    resultado.Pastas.RemoveRange(10, resultado.Pastas.Count - 10);

                foreach (Pasta pasta in resultado.Pastas)
                {
                    // Caixa de entrada primeiro e com prazo: pasta secundaria
                    // do Gmail nao pode segurar a marca de sincronizado.
                    if (pasta.NomeServidor != "INBOX" && resultado.CaixaEntradaOk &&
                        (DateTime.UtcNow - inicioSync).TotalSeconds > 60)
                    {
                        RegistrarFalha(resultado,
                            "Pastas secundarias adiadas para a proxima sincronizacao " +
                            "(caixa de entrada ja sincronizada).");
                        break;
                    }
                    if (cancelamento.HasValue && cancelamento.Value.IsCancellationRequested)
                    {
                        RegistrarFalha(resultado, "Sincronizacao interrompida pelo limite de tempo; " +
                            "as mensagens ja baixadas foram mantidas.");
                        break;
                    }
                    int tetoPasta = pasta.NomeServidor == "INBOX"
                        ? tetoPorPasta : Math.Min(tetoPorPasta, 20);
                    try
                    {
                        await SincronizarPastaImapAsync(sessao, conta, pasta, tetoPasta,
                            pastasConhecidas, resultado, cancelamento, progresso, prog);
                        if (pasta.NomeServidor == "INBOX") resultado.CaixaEntradaOk = true;
                    }
                    catch (ErroRede erro)
                    {
                        RegistrarFalha(resultado, pasta.NomeExibicao + ": " + erro.Message);
                        if (pasta.NomeServidor == "INBOX" && resultado.Mensagens.Count == 0 &&
                            erro.Etapa == "autenticacao")
                            throw;
                    }
                    catch (Exception excecao)
                    {
                        RegistrarFalha(resultado, pasta.NomeExibicao + ": " +
                            ConexaoSegura.Descrever(excecao));
                    }
                }
                resultado.Registro.Add(resultado.ResumoDiagnostico());
                resultado.Registro.AddRange(sessao.Conexao.Registro);
                await sessao.FecharAsync();
            }
            return resultado;
        }

        private static void RegistrarFalha(ResultadoSincronizacao resultado, string falha)
        {
            if (string.IsNullOrEmpty(resultado.PrimeiraFalha))
                resultado.PrimeiraFalha = Resumir(falha);
            resultado.Registro.Add(falha);
        }

        private static async Task SincronizarPastaImapAsync(
            SessaoImap sessao, Conta conta, Pasta pasta, int teto,
            IDictionary<string, Pasta> pastasConhecidas,
            ResultadoSincronizacao resultado, CancellationToken? cancelamento,
            Action<ProgressoSincronizacao> progresso, ProgressoSincronizacao prog)
        {
            prog.Etapa = "Abrindo pasta"; prog.Pasta = pasta.NomeExibicao;
            if (progresso != null) progresso(prog);
            List<string> selecao = await sessao.ComandoAsync("SELECT " + Citar(pasta.NomeServidor));
            sessao.ConferirOk(sessao.UltimaTag, selecao,
                "Nao consegui abrir a pasta " + pasta.NomeExibicao + ".");
            InfoSelecaoImap info = AnaliseImap.AnalisarSelecao(selecao);
            pasta.TotalServidor = info.Total;
            pasta.UidValidade = info.UidValidade;
            if (pasta.NomeServidor == "INBOX")
            {
                resultado.PastaSelecionada = pasta.NomeServidor;
                resultado.TotalServidor = info.Total;
            }
            if (info.Total <= 0)
            {
                if (pasta.NomeServidor == "INBOX")
                {
                    resultado.FaixaConsultada = "INBOX vazia";
                    resultado.CaixaEntradaOk = true;
                }
                resultado.Registro.Add(pasta.NomeExibicao + ": 0 no servidor.");
                return;
            }

            Pasta conhecida = null;
            if (pastasConhecidas != null)
                pastasConhecidas.TryGetValue(pasta.NomeServidor, out conhecida);
            bool incremental = conhecida != null && conhecida.MaiorUid > 0 &&
                               conhecida.UidValidade == info.UidValidade;
            List<long> uids = new List<long>();
            bool porSequencia = false;
            long seqInicio = 1, seqFim = info.Total;

            if (incremental)
            {
                List<string> busca = await sessao.ComandoAsync(
                    "UID SEARCH UID " + (conhecida.MaiorUid + 1) + ":*");
                sessao.ConferirOk(sessao.UltimaTag, busca,
                    "Nao consegui buscar mensagens novas em " + pasta.NomeExibicao + ".");
                foreach (long uid in AnaliseImap.ExtrairUidsBusca(busca))
                    if (uid > conhecida.MaiorUid) uids.Add(uid);
                if (uids.Count > teto) uids.RemoveRange(0, uids.Count - teto);
                pasta.MaiorUid = conhecida.MaiorUid;
            }
            else
            {
                // FETCH por sequencia das ultimas N: evita UID SEARCH ALL com
                // dezenas de milhares de UIDs numa linha so (Gmail grande).
                porSequencia = true;
                seqInicio = Math.Max(1, info.Total - teto + 1);
                for (long seq = seqInicio; seq <= seqFim; seq++) uids.Add(seq);
            }
            if (pasta.NomeServidor == "INBOX")
            {
                resultado.UidsRecentes = uids.Count;
                resultado.FaixaConsultada = porSequencia
                    ? "sequencias " + seqInicio + "-" + seqFim + " de " + info.Total
                    : "UIDs acima de " + (conhecida != null ? conhecida.MaiorUid : 0) +
                      " (" + uids.Count + " novo(s))";
            }

            const string itens = "(UID FLAGS INTERNALDATE RFC822.SIZE BODYSTRUCTURE " +
                "BODY.PEEK[HEADER.FIELDS (FROM TO CC SUBJECT DATE MESSAGE-ID CONTENT-TYPE " +
                "REPLY-TO LIST-UNSUBSCRIBE AUTHENTICATION-RESULTS RETURN-PATH X-MAILER PRECEDENCE)])";
            int baixadasPasta = 0;
            for (int inicio = 0; inicio < uids.Count; inicio += 20)
            {
                if (cancelamento.HasValue && cancelamento.Value.IsCancellationRequested)
                {
                    RegistrarFalha(resultado, pasta.NomeExibicao +
                        ": limite de tempo atingido; mantive o que ja baixou.");
                    break;
                }
                int quantidade = Math.Min(20, uids.Count - inicio);
                List<string> conjunto = new List<string>();
                for (int i = inicio; i < inicio + quantidade; i++)
                    conjunto.Add(uids[i].ToString());
                string comando = (porSequencia ? "FETCH " : "UID FETCH ") +
                                 string.Join(",", conjunto.ToArray()) + " " + itens;
                List<string> resposta = await sessao.ComandoAsync(comando);
                bool ok = resposta.Exists(l => l.StartsWith(sessao.UltimaTag + " OK"));
                if (!ok)
                {
                    // Isola a falha: tenta uma a uma neste lote.
                    RegistrarFalha(resultado, pasta.NomeExibicao +
                        ": lote de cabecalhos recusado; tentando individualmente.");
                    foreach (string id in conjunto)
                    {
                        string individual = (porSequencia ? "FETCH " : "UID FETCH ") + id + " " + itens;
                        List<string> r = await sessao.ComandoAsync(individual);
                        int falhas;
                        List<Mensagem> mensagens = AnaliseImap.AnalisarFetchCabecalhos(
                            r, conta, pasta, out falhas);
                        resultado.FalhasParsing += falhas;
                        foreach (Mensagem m in mensagens)
                        {
                            resultado.Mensagens.Add(m);
                            baixadasPasta++;
                            AtualizarMaiorUid(pasta, m);
                        }
                        if (mensagens.Count == 0) resultado.FalhasParsing++;
                    }
                    continue;
                }
                int falhasLote;
                List<Mensagem> doLote = AnaliseImap.AnalisarFetchCabecalhos(
                    resposta, conta, pasta, out falhasLote);
                resultado.FalhasParsing += falhasLote;
                foreach (Mensagem m in doLote)
                {
                    resultado.Mensagens.Add(m);
                    baixadasPasta++;
                    AtualizarMaiorUid(pasta, m);
                }
                prog.Etapa = "Baixando cabecalhos"; prog.Pasta = pasta.NomeExibicao;
                prog.TotalServidor = info.Total; prog.ABaixar = uids.Count;
                prog.Baixados = baixadasPasta; prog.Falhas = resultado.FalhasParsing;
                if (progresso != null) progresso(prog);
            }
            resultado.CabecalhosBaixados += baixadasPasta;
            prog.Etapa = "Cabecalhos baixados"; prog.Pasta = pasta.NomeExibicao;
            prog.TotalServidor = info.Total; prog.ABaixar = uids.Count;
            prog.Baixados = baixadasPasta; prog.Falhas = resultado.FalhasParsing;
            if (progresso != null) progresso(prog);
            resultado.Registro.Add(pasta.NomeExibicao + ": " + info.Total +
                " no servidor, " + uids.Count + " recentes, " + baixadasPasta +
                " cabecalho(s) baixado(s).");
        }

        private static void AtualizarMaiorUid(Pasta pasta, Mensagem mensagem)
        {
            long uid;
            if (long.TryParse(mensagem.IdServidor, out uid) && uid > pasta.MaiorUid)
                pasta.MaiorUid = uid;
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

        public static async Task BaixarCorpoImapAsync(Conta conta, string segredo, Mensagem mensagem)
        {
            using (SessaoImap sessao = new SessaoImap())
            {
                await sessao.AbrirAsync(conta, segredo);
                List<string> selecao = await sessao.ComandoAsync("SELECT " + Citar(mensagem.PastaServidor));
                sessao.ConferirOk(sessao.UltimaTag, selecao, "Nao consegui abrir a pasta da mensagem.");
                List<string> resposta = await sessao.ComandoAsync(
                    "UID FETCH " + mensagem.IdServidor + " (BODY.PEEK[])");
                sessao.ConferirOk(sessao.UltimaTag, resposta, "Nao consegui baixar o corpo da mensagem.");
                string bruto = "";
                foreach (string linha in resposta)
                {
                    int quebra = linha.IndexOf('\n');
                    if (quebra >= 0 && linha.Length - quebra > bruto.Length)
                        bruto = linha.Substring(quebra + 1);
                }
                if (string.IsNullOrEmpty(bruto))
                    throw new ErroRede("imap", "O servidor nao devolveu o corpo da mensagem. Tente sincronizar de novo.");
                AplicarMime(mensagem, Mime.Analisar(bruto));
                await sessao.FecharAsync();
            }
        }

        public static void AplicarMime(Mensagem mensagem, MensagemMime mime)
        {
            mensagem.CorpoTexto = mime.CorpoTexto ?? "";
            mensagem.CorpoHtml = mime.CorpoHtml ?? "";
            mensagem.Anexos = mime.Anexos;
            mensagem.CorpoBaixado = true;
            string previa = mensagem.CorpoTexto.Replace("\r", " ").Replace("\n", " ").Trim();
            mensagem.Previa = previa.Length > 140 ? previa.Substring(0, 140) : previa;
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

        public static async Task<ResultadoSincronizacao> SincronizarPop3Async(
            Conta conta, string segredo, int teto,
            Action<ProgressoSincronizacao> progresso = null)
        {
            ResultadoSincronizacao resultado = new ResultadoSincronizacao();
            ProgressoSincronizacao prog = new ProgressoSincronizacao
                { Etapa = "Conectando e autenticando", Pasta = "Caixa de entrada" };
            if (progresso != null) progresso(prog);
            resultado.Pastas.Add(new Pasta { ContaId = conta.Id, NomeServidor = "INBOX", NomeExibicao = "Caixa de entrada" });
            using (ConexaoSegura conexao = new ConexaoSegura())
            {
                await AbrirPop3Async(conexao, conta, segredo);
                await conexao.EscreverLinhaAsync("STAT");
                string stat = await LerPop3Async(conexao, "STAT");
                string[] partesStat = stat.Split(' ');
                int total = 0;
                if (partesStat.Length > 1) int.TryParse(partesStat[1], out total);

                Dictionary<int, string> uidls = new Dictionary<int, string>();
                await conexao.EscreverLinhaAsync("UIDL");
                string primeira = await LerPop3Async(conexao, "UIDL");
                if (primeira.StartsWith("+OK"))
                {
                    foreach (string linha in await LerMultilinhaPop3Async(conexao))
                    {
                        string[] p = linha.Split(new[] { ' ' }, 2);
                        int numero;
                        if (p.Length == 2 && int.TryParse(p[0], out numero))
                            uidls[numero] = p[1].Trim();
                    }
                }

                int inicio = Math.Max(1, total - teto + 1);
                for (int numero = inicio; numero <= total; numero++)
                {
                    await conexao.EscreverLinhaAsync("TOP " + numero + " 0");
                    string topo = await LerPop3Async(conexao, "TOP");
                    string bruto;
                    if (topo.StartsWith("+OK"))
                    {
                        bruto = string.Join("\r\n", (await LerMultilinhaPop3Async(conexao)).ToArray());
                    }
                    else
                    {
                        // Sem TOP, baixa a mensagem inteira (sem apagar do servidor).
                        await conexao.EscreverLinhaAsync("RETR " + numero);
                        string retr = await LerPop3Async(conexao, "RETR");
                        if (!retr.StartsWith("+OK")) continue;
                        bruto = string.Join("\r\n", (await LerMultilinhaPop3Async(conexao)).ToArray());
                    }
                    Dictionary<string, string> cabecalhos = Mime.AnalisarCabecalhos(bruto);
                    Mensagem mensagem = new Mensagem();
                    mensagem.ContaId = conta.Id;
                    mensagem.PastaServidor = "INBOX";
                    string uidl;
                    mensagem.IdServidor = uidls.TryGetValue(numero, out uidl) ? uidl : "pop3-" + numero;
                    string nome, email;
                    Mime.AnalisarEndereco(ObterCab(cabecalhos, "From"), out nome, out email);
                    mensagem.Remetente = nome;
                    mensagem.RemetenteEmail = email;
                    mensagem.Destinatarios = Mime.DecodificarCabecalho(ObterCab(cabecalhos, "To"));
                    mensagem.Assunto = Mime.DecodificarCabecalho(ObterCab(cabecalhos, "Subject"));
                    if (string.IsNullOrEmpty(mensagem.Assunto)) mensagem.Assunto = "(sem assunto)";
                    mensagem.DataUtc = Mime.AnalisarData(ObterCab(cabecalhos, "Date"));
                    resultado.Mensagens.Add(mensagem);
                }
                resultado.PastasEncontradas = 1;
                resultado.PastaSelecionada = "INBOX";
                resultado.TotalServidor = total;
                resultado.UidsRecentes = Math.Max(0, total - inicio + 1);
                resultado.FaixaConsultada = "mensagens " + inicio + "-" + total + " de " + total;
                resultado.CaixaEntradaOk = true;
                resultado.CabecalhosBaixados = resultado.Mensagens.Count;
                resultado.Registro.AddRange(conexao.Registro);
                resultado.Registro.Add("POP3: " + resultado.Mensagens.Count +
                    " mensagem(ns) recentes; nada foi apagado do servidor.");
                resultado.Registro.Add(resultado.ResumoDiagnostico());
                try { await conexao.EscreverLinhaAsync("QUIT"); } catch (Exception) { }
            }
            return resultado;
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
            while (true)
            {
                string linha = await conexao.LerLinhaAsync();
                if (linha == ".") return linhas;
                if (linha.StartsWith("..")) linha = linha.Substring(1);
                linhas.Add(linha);
                if (linhas.Count > 200000)
                    throw new ErroRede("pop3", "Mensagem grande demais para este aparelho.");
            }
        }

        public static async Task BaixarCorpoPop3Async(Conta conta, string segredo, Mensagem mensagem)
        {
            using (ConexaoSegura conexao = new ConexaoSegura())
            {
                await AbrirPop3Async(conexao, conta, segredo);
                await conexao.EscreverLinhaAsync("UIDL");
                string primeira = await LerPop3Async(conexao, "UIDL");
                int numeroAchado = 0;
                if (primeira.StartsWith("+OK"))
                {
                    foreach (string linha in await LerMultilinhaPop3Async(conexao))
                    {
                        string[] p = linha.Split(new[] { ' ' }, 2);
                        int numero;
                        if (p.Length == 2 && int.TryParse(p[0], out numero) &&
                            p[1].Trim() == mensagem.IdServidor)
                            numeroAchado = numero;
                    }
                }
                if (numeroAchado == 0)
                    throw new ErroRede("pop3", "Nao achei mais esta mensagem no servidor POP3; ela pode ter sido removida por outro aparelho.");
                await conexao.EscreverLinhaAsync("RETR " + numeroAchado);
                string retr = await LerPop3Async(conexao, "RETR");
                if (!retr.StartsWith("+OK"))
                    throw new ErroRede("pop3", "O servidor recusou baixar a mensagem: " + Resumir(retr));
                string bruto = string.Join("\r\n", (await LerMultilinhaPop3Async(conexao)).ToArray());
                AplicarMime(mensagem, Mime.Analisar(bruto));
                try { await conexao.EscreverLinhaAsync("QUIT"); } catch (Exception) { }
            }
        }

        // ---------------- SMTP ----------------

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
                // Linha final: "250 texto" (espaco); continuacao: "250-texto".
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

        // ---------------- diagnostico ----------------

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
                            Pasta caixa = new Pasta { ContaId = conta.Id, NomeServidor = "INBOX" };
                            List<string> fetch = await sessao.ComandoAsync(
                                "FETCH " + info.Total + " (UID FLAGS INTERNALDATE RFC822.SIZE " +
                                "BODY.PEEK[HEADER.FIELDS (FROM SUBJECT DATE MESSAGE-ID)])");
                            int falhas;
                            List<Mensagem> cabecalho = AnaliseImap.AnalisarFetchCabecalhos(
                                fetch, conta, caixa, out falhas);
                            relatorio.AppendLine(cabecalho.Count == 1
                                ? "[OK] Cabecalho mais recente baixado e interpretado (conteudo nao mostrado)."
                                : "[FALHOU no parsing] O servidor respondeu, mas o cabecalho nao foi interpretado. Falhas: " + falhas);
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
                "toque em Sincronizar agora e confira novas, total visivel em Recentes e horario. " +
                "Se o total visivel nao bater com a tela inicial, o diagnostico de sincronizacao " +
                "em Ajustes mostra onde a cadeia parou.");
            return relatorio.ToString();
        }
    }
}
