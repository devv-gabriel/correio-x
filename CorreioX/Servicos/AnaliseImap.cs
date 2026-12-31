// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: análise pura (sem WinRT) das respostas IMAP: LIST, SELECT, FETCH de
// escopo/cabeçalhos/completa e BODYSTRUCTURE.
// Entradas: linhas e literais já lidos do fluxo TLS, conta e pasta de destino.
// Saídas: InfoSelecaoImap, itens de escopo, partes MIME e Mensagem montada
// para o lote ainda não publicado.
// Invariantes: nenhum conteúdo de mensagem entra em diagnóstico; nome de
// pasta é o último elemento do LIST, mesmo com delimitador entre aspas.
// Limites: não abre conexão nem decide baixar: quem conversa com o servidor
// é Rede.cs; aqui só interpreta texto.
// Falhas: resposta estranha vira campo vazio/padrão ou item ignorado, para
// uma pasta ruim não derrubar as outras.
//
// Análise pura de respostas IMAP (sem WinRT), testável com transcrições
// sintéticas realistas. Nenhum conteúdo de mensagem entra no diagnóstico.
using System;
using System.Collections.Generic;
using System.Globalization;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public sealed class InfoSelecaoImap
    {
        public int Total;
        public long UidValidade;
        public long UidProximo;
        public int NaoLidas;
    }


    /// <summary>Item do escopo: UID, tamanho e flags antes de baixar.</summary>
    public sealed class ItemEscopoImap
    {
        public long Uid;
        public long Tamanho;
        public bool Lida;
    }

    /// <summary>Parte MIME descrita pelo BODYSTRUCTURE.</summary>
    public sealed class ParteImap
    {
        public string Numero = "";
        public string Tipo = "";
        public string Subtipo = "";
        public string Codificacao = "";
        public string Charset = "";
        public string NomeArquivo = "";
        public string Disposicao = "";
        public long Tamanho;

        public bool EhTexto
        {
            get { return Tipo == "text" && (Subtipo == "plain" || Subtipo == "html"); }
        }
        public bool EhAnexo
        {
            get
            {
                return Disposicao == "attachment" ||
                    (!EhTexto && Tipo != "multipart" && Tipo != "message");
            }
        }
    }

    public static class AnaliseImap
    {
        public static string ExtrairNomePasta(string linhaList)
        {
            if (string.IsNullOrEmpty(linhaList)) return "";
            // * LIST (\HasNoChildren) "/" "[Gmail]/Todos os e-mails"
            // O nome é o último elemento; delimitador também pode vir entre aspas.
            int ultimaAspa = linhaList.LastIndexOf('"');
            if (ultimaAspa > 0)
            {
                int penultima = linhaList.LastIndexOf('"', ultimaAspa - 1);
                if (penultima >= 0 && penultima > linhaList.IndexOf(')'))
                    return linhaList.Substring(penultima + 1, ultimaAspa - penultima - 1)
                        .Replace("\\\"", "\"").Replace("\\\\", "\\");
            }
            string[] partes = linhaList.Split(' ');
            return partes.Length > 0 ? partes[partes.Length - 1].Trim() : "";
        }

        public static bool PastaSelecionavel(string linhaList)
        {
            return !string.IsNullOrEmpty(linhaList) &&
                   linhaList.StartsWith("* LIST", StringComparison.OrdinalIgnoreCase) &&
                   linhaList.ToUpperInvariant().IndexOf("\\NOSELECT", StringComparison.Ordinal) < 0;
        }

        public static int PrioridadePasta(string nomeServidor)
        {
            string nome = (nomeServidor ?? "").ToUpperInvariant();
            string ultimo = nome;
            int barra = Math.Max(ultimo.LastIndexOf('/'), ultimo.LastIndexOf('.'));
            if (barra >= 0 && barra < ultimo.Length - 1) ultimo = ultimo.Substring(barra + 1);
            if (nome == "INBOX") return 0;
            if (ultimo == "SENT" || ultimo == "SENT ITEMS" || ultimo == "SENT MAIL" ||
                ultimo.IndexOf("ENVIAD", StringComparison.Ordinal) >= 0) return 1;
            if (ultimo == "DRAFTS" || ultimo.IndexOf("RASCUNH", StringComparison.Ordinal) >= 0) return 2;
            if (ultimo == "ARCHIVE" || ultimo.IndexOf("ARQUIV", StringComparison.Ordinal) >= 0) return 3;
            if (ultimo == "JUNK" || ultimo == "SPAM") return 4;
            if (ultimo == "TRASH" || ultimo == "BIN" || ultimo == "DELETED ITEMS" ||
                ultimo.IndexOf("LIXEIRA", StringComparison.Ordinal) >= 0) return 5;
            // "Todos os e-mails"/All Mail duplica a caixa de entrada no Gmail:
            // fica por último e nunca pode travar a sincronização principal.
            if (ultimo == "ALL MAIL" || ultimo.IndexOf("TODOS OS", StringComparison.Ordinal) >= 0 ||
                ultimo.IndexOf("ALLMAIL", StringComparison.Ordinal) >= 0) return 9;
            return 6;
        }

        public static string NomeAmigavelPasta(string nomeServidor)
        {
            string ultimo = nomeServidor ?? "";
            int barra = Math.Max(ultimo.LastIndexOf('/'), ultimo.LastIndexOf('.'));
            if (barra >= 0 && barra < ultimo.Length - 1) ultimo = ultimo.Substring(barra + 1);
            switch (ultimo.ToUpperInvariant())
            {
                case "INBOX": return "Caixa de entrada";
                case "SENT": case "SENT ITEMS": case "SENT MAIL": return "Enviados";
                case "DRAFTS": return "Rascunhos do servidor";
                case "TRASH": case "DELETED ITEMS": case "BIN": return "Lixeira";
                case "JUNK": case "SPAM": return "Spam do servidor";
                case "ARCHIVE": case "ALL MAIL": return "Arquivo";
                default: return ultimo;
            }
        }

        public static InfoSelecaoImap AnalisarSelecao(IEnumerable<string> linhas)
        {
            InfoSelecaoImap info = new InfoSelecaoImap();
            foreach (string linha in linhas)
            {
                string maiuscula = linha.ToUpperInvariant();
                if (maiuscula.StartsWith("* ") && maiuscula.EndsWith(" EXISTS"))
                {
                    int total;
                    string numero = linha.Substring(2, linha.Length - 2 - " EXISTS".Length).Trim();
                    if (int.TryParse(numero, out total)) info.Total = total;
                }
                info.UidValidade = ExtrairNumeroApos(linha, "UIDVALIDITY", info.UidValidade);
                info.UidProximo = ExtrairNumeroApos(linha, "UIDNEXT", info.UidProximo);
                long naoLidas = ExtrairNumeroApos(linha, "UNSEEN", info.NaoLidas);
                if (naoLidas > 0 && naoLidas <= int.MaxValue) info.NaoLidas = (int)naoLidas;
            }
            return info;
        }

        public static List<long> ExtrairUidsBusca(IEnumerable<string> linhas)
        {
            List<long> uids = new List<long>();
            foreach (string linha in linhas)
            {
                if (!linha.StartsWith("* SEARCH", StringComparison.OrdinalIgnoreCase)) continue;
                string resto = linha.Length > 8 ? linha.Substring(8) : "";
                foreach (string parte in resto.Split(new[] { ' ', '\t' },
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    long uid;
                    if (long.TryParse(parte.Trim(), out uid) && uid > 0) uids.Add(uid);
                }
            }
            uids.Sort();
            return uids;
        }

        public static List<Mensagem> AnalisarFetchCabecalhos(
            IEnumerable<string> linhas, Conta conta, Pasta pasta, out int falhasParsing)
        {
            List<Mensagem> mensagens = new List<Mensagem>();
            falhasParsing = 0;
            // A conexão entrega cada literal remontado numa string com quebras,
            // mas aceitar também a transcrição linha a linha deixa o parser
            // robusto a variações do servidor.
            List<string> blocos = new List<string>();
            string atual = null;
            foreach (string linha in linhas)
            {
                if (EhRespostaFetch(linha))
                {
                    if (atual != null) blocos.Add(atual);
                    atual = linha;
                }
                else if (atual != null)
                {
                    if (linha.Contains(" OK ") || linha.Contains(" NO ") || linha.Contains(" BAD "))
                    {
                        blocos.Add(atual);
                        atual = null;
                    }
                    else atual += "\n" + linha;
                }
            }
            if (atual != null) blocos.Add(atual);
            foreach (string bloco in blocos)
            {
                Mensagem mensagem = AnalisarUmaFetch(bloco, conta, pasta);
                if (mensagem == null) falhasParsing++;
                else mensagens.Add(mensagem);
            }
            return mensagens;
        }

        public static bool EhRespostaFetch(string linha)
        {
            if (string.IsNullOrEmpty(linha) || !linha.StartsWith("* ")) return false;
            int pos = linha.IndexOf(" FETCH ", StringComparison.OrdinalIgnoreCase);
            if (pos < 3) return false;
            for (int i = 2; i < pos; i++)
                if (!char.IsDigit(linha[i])) return false;
            return true;
        }

        private static Mensagem AnalisarUmaFetch(string linha, Conta conta, Pasta pasta)
        {
            long uid = ExtrairNumeroApos(linha, "UID", 0);
            int quebra = linha.IndexOf('\n');
            if (uid <= 0 || quebra < 0) return null;
            string prefixo = linha.Substring(0, quebra);
            string bruto = linha.Substring(quebra + 1);
            // Remove a linha final ")" do FETCH, sem tocar no cabeçalho.
            string[] linhasBruto = bruto.Replace("\r\n", "\n").Split('\n');
            if (linhasBruto.Length > 0 && linhasBruto[linhasBruto.Length - 1].Trim() == ")")
                bruto = string.Join("\n", linhasBruto, 0, linhasBruto.Length - 1);

            Dictionary<string, string> cabecalhos = Mime.AnalisarCabecalhos(bruto);
            if (cabecalhos.Count == 0) return null;

            Mensagem mensagem = new Mensagem();
            mensagem.ContaId = conta.Id;
            mensagem.PastaServidor = pasta.NomeServidor;
            mensagem.IdServidor = uid.ToString(CultureInfo.InvariantCulture);
            string nome, email;
            Mime.AnalisarEndereco(Obter(cabecalhos, "From"), out nome, out email);
            mensagem.Remetente = nome;
            mensagem.RemetenteEmail = email;
            mensagem.Destinatarios = Mime.DecodificarCabecalho(Obter(cabecalhos, "To"));
            mensagem.Assunto = Mime.DecodificarCabecalho(Obter(cabecalhos, "Subject"));
            if (string.IsNullOrEmpty(mensagem.Assunto)) mensagem.Assunto = "(sem assunto)";
            mensagem.IdMensagem = Obter(cabecalhos, "Message-ID").Trim().Trim('<', '>');
            mensagem.ResponderPara = Mime.DecodificarCabecalho(Obter(cabecalhos, "Reply-To"));
            mensagem.CabecalhosSeguranca = MontarResumoCabecalhos(cabecalhos);
            mensagem.DataUtc = Mime.AnalisarData(Obter(cabecalhos, "Date"));
            DateTime interna;
            if (TentarDataInterna(prefixo, out interna) &&
                (string.IsNullOrEmpty(Obter(cabecalhos, "Date"))))
                mensagem.DataUtc = interna;
            mensagem.Lida = prefixo.IndexOf("\\Seen", StringComparison.OrdinalIgnoreCase) >= 0;
            mensagem.TamanhoServidor = ExtrairNumeroApos(prefixo, "RFC822.SIZE", 0);
            foreach (ParteImap parte in AnalisarBodyStructure(prefixo))
            {
                if (!parte.EhAnexo) continue;
                mensagem.Anexos.Add(new Anexo
                {
                    Nome = string.IsNullOrEmpty(parte.NomeArquivo)
                        ? "anexo" : Mime.DecodificarCabecalho(parte.NomeArquivo),
                    TipoMime = parte.Tipo + "/" + parte.Subtipo,
                    Tamanho = parte.Tamanho,
                    ConteudoBase64 = "",
                    ParteServidor = parte.Numero,
                    Codificacao = parte.Codificacao
                });
            }
            mensagem.TemAnexo = mensagem.Anexos.Count > 0 ||
                                prefixo.ToLowerInvariant().Contains("\"attachment\"") ||
                                prefixo.ToLowerInvariant().Contains("filename");
            mensagem.CorpoBaixado = false;
            return mensagem;
        }

        private static string MontarResumoCabecalhos(Dictionary<string, string> cabecalhos)
        {
            List<string> partes = new List<string>();
            foreach (string nome in new[]
                     {
                         "List-Unsubscribe", "Authentication-Results", "Return-Path",
                         "X-Mailer", "Precedence", "Content-Type"
                     })
            {
                string valor = Obter(cabecalhos, nome);
                if (!string.IsNullOrEmpty(valor))
                    partes.Add(nome + ": " + (valor.Length > 240 ? valor.Substring(0, 240) : valor));
            }
            return string.Join("\n", partes.ToArray());
        }

        private static bool TentarDataInterna(string prefixo, out DateTime dataUtc)
        {
            dataUtc = DateTime.UtcNow;
            int pos = prefixo.IndexOf("INTERNALDATE", StringComparison.OrdinalIgnoreCase);
            if (pos < 0) return false;
            int abre = prefixo.IndexOf('"', pos);
            int fecha = abre >= 0 ? prefixo.IndexOf('"', abre + 1) : -1;
            if (abre < 0 || fecha <= abre) return false;
            string texto = prefixo.Substring(abre + 1, fecha - abre - 1);
            DateTimeOffset resultado;
            string[] formatos = { "dd-MMM-yyyy HH:mm:ss zzz", "d-MMM-yyyy HH:mm:ss zzz" };
            foreach (string formato in formatos)
            {
                if (DateTimeOffset.TryParseExact(texto, formato, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out resultado))
                {
                    dataUtc = resultado.UtcDateTime;
                    return true;
                }
            }
            return false;
        }

        public static long ExtrairNumeroApos(string texto, string marcador, long padrao)
        {
            if (string.IsNullOrEmpty(texto)) return padrao;
            int pos = texto.IndexOf(marcador, StringComparison.OrdinalIgnoreCase);
            if (pos < 0) return padrao;
            int i = pos + marcador.Length;
            while (i < texto.Length && (texto[i] == ' ' || texto[i] == '\t' ||
                                        texto[i] == '[' || texto[i] == '('))
                i++;
            int inicio = i;
            while (i < texto.Length && char.IsDigit(texto[i])) i++;
            long valor;
            if (i > inicio && long.TryParse(texto.Substring(inicio, i - inicio), out valor))
                return valor;
            return padrao;
        }


        // Escopo antes de baixar: UID, tamanho e lida decidem o que falta e
        // se a mensagem cabe inteira ou vai por partes de texto mais metadados.
        /// <summary>FETCH (UID FLAGS RFC822.SIZE) do escopo, sem corpo.</summary>
        public static List<ItemEscopoImap> AnalisarFetchEscopo(
            IEnumerable<string> linhas)
        {
            Dictionary<long, ItemEscopoImap> mapa =
                new Dictionary<long, ItemEscopoImap>();
            foreach (string linha in linhas)
            {
                if (!EhRespostaFetch(linha)) continue;
                long uid = ExtrairNumeroApos(linha, "UID", 0);
                if (uid <= 0) continue;
                mapa[uid] = new ItemEscopoImap
                {
                    Uid = uid,
                    Tamanho = ExtrairNumeroApos(linha, "RFC822.SIZE", 0),
                    Lida = linha.IndexOf("\\Seen",
                        StringComparison.OrdinalIgnoreCase) >= 0
                };
            }
            List<ItemEscopoImap> itens = new List<ItemEscopoImap>(mapa.Values);
            itens.Sort((a, b) => a.Uid.CompareTo(b.Uid));
            return itens;
        }

        /// <summary>
        /// Mensagem completa de um UID FETCH ... BODY.PEEK[]: o literal
        /// e a mensagem RFC822 inteira. Corpo/HTML/anexos saem do MIME;
        /// HTML e sanitizado antes de guardar.
        /// </summary>
        public static Mensagem AnalisarFetchCompleta(
            IEnumerable<string> linhas, Conta conta, Pasta pasta)
        {
            foreach (string linha in linhas)
            {
                if (!EhRespostaFetch(linha)) continue;
                long uid = ExtrairNumeroApos(linha, "UID", 0);
                int quebra = linha.IndexOf('\n');
                if (uid <= 0 || quebra < 0) continue;
                string prefixo = linha.Substring(0, quebra);
                string bruto = RemoverFechoFetch(linha.Substring(quebra + 1));
                if (string.IsNullOrWhiteSpace(bruto)) continue;
                MensagemMime mime = Mime.Analisar(bruto);
                Mensagem mensagem = MontarMensagem(conta, pasta, uid,
                    mime.Cabecalhos, prefixo);
                AplicarCorpo(mensagem, mime);
                // Parte do servidor de cada anexo (para baixar sob
                // demanda o que passou do teto local).
                List<ParteImap> partesAnexo = new List<ParteImap>();
                foreach (ParteImap parte in AnalisarBodyStructure(prefixo))
                    if (parte.EhAnexo) partesAnexo.Add(parte);
                for (int i = 0; i < mensagem.Anexos.Count &&
                     i < partesAnexo.Count; i++)
                {
                    mensagem.Anexos[i].ParteServidor = partesAnexo[i].Numero;
                    mensagem.Anexos[i].Codificacao = partesAnexo[i].Codificacao;
                    if (mensagem.Anexos[i].Tamanho <= 0)
                        mensagem.Anexos[i].Tamanho = partesAnexo[i].Tamanho;
                }
                return mensagem;
            }
            return null;
        }

        /// <summary>
        /// Cabeçalho + BODYSTRUCTURE de mensagem grande: metadados de
        /// anexos sem baixar os bytes deles.
        /// </summary>
        public static Mensagem AnalisarFetchCabecalhoEstrutura(
            IEnumerable<string> linhas, Conta conta, Pasta pasta,
            out List<ParteImap> partes)
        {
            partes = new List<ParteImap>();
            foreach (string linha in linhas)
            {
                if (!EhRespostaFetch(linha)) continue;
                long uid = ExtrairNumeroApos(linha, "UID", 0);
                int quebra = linha.IndexOf('\n');
                if (uid <= 0 || quebra < 0) continue;
                string prefixo = linha.Substring(0, quebra);
                string bruto = RemoverFechoFetch(linha.Substring(quebra + 1));
                Dictionary<string, string> cabecalhos =
                    Mime.AnalisarCabecalhos(bruto);
                if (cabecalhos.Count == 0) continue;
                partes = AnalisarBodyStructure(prefixo);
                Mensagem mensagem = MontarMensagem(conta, pasta, uid,
                    cabecalhos, prefixo);
                foreach (ParteImap parte in partes)
                {
                    if (!parte.EhAnexo) continue;
                    mensagem.Anexos.Add(new Anexo
                    {
                        Nome = string.IsNullOrEmpty(parte.NomeArquivo)
                            ? "anexo" : Mime.DecodificarCabecalho(parte.NomeArquivo),
                        TipoMime = parte.Tipo + "/" + parte.Subtipo,
                        Tamanho = parte.Tamanho,
                        ConteudoBase64 = "",
                        ParteServidor = parte.Numero,
                        Codificacao = parte.Codificacao
                    });
                }
                mensagem.TemAnexo = mensagem.Anexos.Count > 0;
                return mensagem;
            }
            return null;
        }

        public static Mensagem MontarMensagem(Conta conta, Pasta pasta,
            long uid, Dictionary<string, string> cabecalhos, string prefixo)
        {
            Mensagem mensagem = new Mensagem();
            mensagem.ContaId = conta.Id;
            mensagem.PastaServidor = pasta.NomeServidor;
            mensagem.IdServidor = uid.ToString(CultureInfo.InvariantCulture);
            string nome, email;
            Mime.AnalisarEndereco(Obter(cabecalhos, "From"), out nome, out email);
            mensagem.Remetente = nome;
            mensagem.RemetenteEmail = email;
            mensagem.Destinatarios =
                Mime.DecodificarCabecalho(Obter(cabecalhos, "To"));
            mensagem.Assunto =
                Mime.DecodificarCabecalho(Obter(cabecalhos, "Subject"));
            if (string.IsNullOrEmpty(mensagem.Assunto))
                mensagem.Assunto = "(sem assunto)";
            mensagem.IdMensagem =
                Obter(cabecalhos, "Message-ID").Trim().Trim('<', '>');
            mensagem.ResponderPara =
                Mime.DecodificarCabecalho(Obter(cabecalhos, "Reply-To"));
            mensagem.CabecalhosSeguranca = MontarResumoCabecalhos(cabecalhos);
            mensagem.DataUtc = Mime.AnalisarData(Obter(cabecalhos, "Date"));
            DateTime interna;
            if (TentarDataInterna(prefixo ?? "", out interna) &&
                string.IsNullOrEmpty(Obter(cabecalhos, "Date")))
                mensagem.DataUtc = interna;
            mensagem.Lida = (prefixo ?? "").IndexOf("\\Seen",
                StringComparison.OrdinalIgnoreCase) >= 0;
            mensagem.TamanhoServidor =
                ExtrairNumeroApos(prefixo ?? "", "RFC822.SIZE", 0);
            mensagem.CorpoBaixado = false;
            return mensagem;
        }

        /// <summary>
        /// Aplica corpo MIME completo: texto, HTML sanitizado, prévia e
        /// anexos dentro dos tetos locais (acima, só metadados).
        /// </summary>
        public static void AplicarCorpo(Mensagem mensagem, MensagemMime mime)
        {
            mensagem.CorpoTexto = Limitar(mime.CorpoTexto);
            mensagem.CorpoHtml = Limitar(
                Mime.SanitizarHtml(mime.CorpoHtml ?? "", true));
            if (string.IsNullOrEmpty(mensagem.CorpoTexto) &&
                !string.IsNullOrEmpty(mensagem.CorpoHtml))
                mensagem.CorpoTexto = Limitar(
                    Mime.HtmlParaTexto(mensagem.CorpoHtml));
            long guardados = 0;
            List<Anexo> anexos = new List<Anexo>();
            foreach (Anexo anexo in mime.Anexos)
            {
                if (!string.IsNullOrEmpty(anexo.ConteudoBase64))
                {
                    long bytes = anexo.Tamanho;
                    if (bytes > LimitesSincronizacao.AnexoLocal ||
                        guardados + bytes >
                            LimitesSincronizacao.AnexosLocaisPorMensagem)
                        anexo.ConteudoBase64 = "";
                    else
                        guardados += bytes;
                }
                anexos.Add(anexo);
            }
            mensagem.Anexos = anexos;
            mensagem.TemAnexo = anexos.Count > 0;
            string previa = mensagem.CorpoTexto
                .Replace("\r", " ").Replace("\n", " ").Trim();
            mensagem.Previa = previa.Length > 140
                ? previa.Substring(0, 140) : previa;
            mensagem.CorpoBaixado = true;
        }

        public static string Limitar(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return "";
            return texto.Length > LimitesSincronizacao.CaracteresCorpo
                ? texto.Substring(0, LimitesSincronizacao.CaracteresCorpo)
                : texto;
        }

        private static string RemoverFechoFetch(string bruto)
        {
            // Só apara o fecho ")" do FETCH no fim, sem Split/Join da
            // mensagem inteira (custo alto em mensagem de vários MB).
            string texto = bruto ?? "";
            while (true)
            {
                string aparado = texto.TrimEnd('\r', '\n', ' ', '\t');
                if (!aparado.EndsWith(")")) return texto;
                int quebra = aparado.LastIndexOf('\n');
                string ultima = quebra < 0 ? aparado
                    : aparado.Substring(quebra + 1).Trim();
                if (ultima != ")") return texto;
                texto = quebra < 0 ? "" : aparado.Substring(0, quebra);
            }
        }

        // ---------- BODYSTRUCTURE ----------

        private sealed class NoImap
        {
            public List<NoImap> Filhos;
            public string Valor = "";
            public bool EhLista { get { return Filhos != null; } }
        }

        // BODYSTRUCTURE vira lista de partes com número do servidor: é esse
        // número que permite baixar texto agora e anexo sob demanda depois.
        public static List<ParteImap> AnalisarBodyStructure(string prefixo)
        {
            List<ParteImap> partes = new List<ParteImap>();
            if (string.IsNullOrEmpty(prefixo)) return partes;
            int pos = prefixo.IndexOf("BODYSTRUCTURE",
                StringComparison.OrdinalIgnoreCase);
            if (pos < 0) return partes;
            int abre = prefixo.IndexOf('(', pos);
            if (abre < 0) return partes;
            int indice = abre;
            NoImap raiz = LerNo(prefixo, ref indice);
            if (raiz != null) ColetarPartes(raiz, "", partes);
            return partes;
        }

        private static NoImap LerNo(string texto, ref int i)
        {
            PularEspacos(texto, ref i);
            if (i >= texto.Length) return null;
            if (texto[i] == '(')
            {
                i++;
                NoImap no = new NoImap { Filhos = new List<NoImap>() };
                while (true)
                {
                    PularEspacos(texto, ref i);
                    if (i >= texto.Length) break;
                    if (texto[i] == ')') { i++; break; }
                    NoImap filho = LerNo(texto, ref i);
                    if (filho != null) no.Filhos.Add(filho);
                }
                return no;
            }
            if (texto[i] == '"')
            {
                i++;
                string valor = "";
                while (i < texto.Length && texto[i] != '"')
                {
                    if (texto[i] == '\\' && i + 1 < texto.Length) i++;
                    if (i < texto.Length) valor += texto[i++];
                }
                if (i < texto.Length) i++;
                return new NoImap { Valor = valor };
            }
            int inicio = i;
            while (i < texto.Length && texto[i] != ' ' && texto[i] != '(' &&
                   texto[i] != ')')
                i++;
            return new NoImap { Valor = texto.Substring(inicio, i - inicio) };
        }

        private static void PularEspacos(string texto, ref int i)
        {
            while (i < texto.Length &&
                   (texto[i] == ' ' || texto[i] == '\t')) i++;
        }

        private static string ValorFilho(NoImap no, int indice)
        {
            if (no == null || no.Filhos == null ||
                indice < 0 || indice >= no.Filhos.Count ||
                no.Filhos[indice].EhLista)
                return "";
            string valor = no.Filhos[indice].Valor ?? "";
            return string.Equals(valor, "NIL",
                StringComparison.OrdinalIgnoreCase) ? "" : valor;
        }

        private static Dictionary<string, string> Parametros(NoImap no)
        {
            Dictionary<string, string> mapa =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (no == null || !no.EhLista) return mapa;
            for (int i = 0; i + 1 < no.Filhos.Count; i += 2)
            {
                string chave = ValorFilho(no, i);
                string valor = ValorFilho(no, i + 1);
                if (!string.IsNullOrEmpty(chave)) mapa[chave] = valor;
            }
            return mapa;
        }

        private static void ColetarPartes(NoImap no, string prefixo,
            List<ParteImap> partes)
        {
            if (no == null || !no.EhLista || no.Filhos.Count == 0) return;
            if (no.Filhos[0].EhLista)
            {
                // Multipart: filhos lista são as partes; o subtipo vem
                // depois delas. Número IMAP: 1, 2, 2.1, 2.2...
                int numero = 0;
                foreach (NoImap filho in no.Filhos)
                {
                    if (!filho.EhLista) break;
                    numero++;
                    string numeroParte = string.IsNullOrEmpty(prefixo)
                        ? numero.ToString(CultureInfo.InvariantCulture)
                        : prefixo + "." + numero.ToString(
                            CultureInfo.InvariantCulture);
                    ColetarPartes(filho, numeroParte, partes);
                }
                return;
            }
            string tipo = ValorFilho(no, 0).ToLowerInvariant();
            string subtipo = ValorFilho(no, 1).ToLowerInvariant();
            if (string.IsNullOrEmpty(tipo)) return;
            Dictionary<string, string> parametros = no.Filhos.Count > 2
                ? Parametros(no.Filhos[2]) : new Dictionary<string, string>();
            ParteImap parte = new ParteImap
            {
                Numero = string.IsNullOrEmpty(prefixo) ? "1" : prefixo,
                Tipo = tipo,
                Subtipo = subtipo,
                Codificacao = ValorFilho(no, 5).ToLowerInvariant(),
                Charset = Obter(parametros, "charset"),
                NomeArquivo = Obter(parametros, "name")
            };
            long tamanho;
            if (long.TryParse(ValorFilho(no, 6), out tamanho))
                parte.Tamanho = tamanho;
            // Disposição: procura lista ("attachment" ("filename" ...))
            // depois dos campos básicos, sem depender de índice exato.
            for (int i = 7; i < no.Filhos.Count; i++)
            {
                NoImap filho = no.Filhos[i];
                if (!filho.EhLista || filho.Filhos.Count == 0) continue;
                string disposicao = ValorFilho(filho, 0).ToLowerInvariant();
                if (disposicao != "attachment" && disposicao != "inline")
                    continue;
                parte.Disposicao = disposicao;
                if (filho.Filhos.Count > 1)
                {
                    Dictionary<string, string> disp =
                        Parametros(filho.Filhos[1]);
                    string nome = Obter(disp, "filename");
                    if (!string.IsNullOrEmpty(nome))
                        parte.NomeArquivo = nome;
                }
            }
            if (tipo == "message" && subtipo == "rfc822")
            {
                // Mensagem anexada: metadado de anexo, sem descer nela
                // durante a sincronização (corpo principal já veio).
                parte.Disposicao = "attachment";
                if (string.IsNullOrEmpty(parte.NomeArquivo))
                    parte.NomeArquivo = "mensagem-anexada.eml";
            }
            partes.Add(parte);
        }

        /// <summary>Decodifica uma parte de texto baixada (BODY.PEEK[n]).</summary>
        public static string DecodificarParteTexto(string bruto,
            ParteImap parte)
        {
            byte[] bytes;
            string codificacao = (parte.Codificacao ?? "").ToLowerInvariant();
            if (codificacao == "base64")
                bytes = Mime.DecodificarBase64(bruto ?? "");
            else if (codificacao == "quoted-printable")
                bytes = Mime.DecodificarQuotedPrintable(bruto ?? "", false);
            else
                bytes = Mime.BytesLatinos(bruto ?? "");
            return Mime.DecodificarBytes(bytes,
                string.IsNullOrEmpty(parte.Charset) ? "utf-8" : parte.Charset);
        }

        public static byte[] DecodificarParteBytes(string bruto,
            string codificacao)
        {
            string cod = (codificacao ?? "").ToLowerInvariant();
            if (cod == "base64") return Mime.DecodificarBase64(bruto ?? "");
            if (cod == "quoted-printable")
                return Mime.DecodificarQuotedPrintable(bruto ?? "", false);
            return Mime.BytesLatinos(bruto ?? "");
        }

        // Literal do FETCH remontado a partir das linhas já lidas: o tamanho
        // declarado manda, para não engolir a resposta seguinte do protocolo.
        /// <summary>Literal de um FETCH de parte: texto após a 1a quebra.</summary>
        public static string ExtrairLiteralFetch(IEnumerable<string> linhas)
        {
            string melhor = "";
            foreach (string linha in linhas)
            {
                if (!EhRespostaFetch(linha)) continue;
                int quebra = linha.IndexOf('\n');
                if (quebra < 0) continue;
                string bruto = RemoverFechoFetch(linha.Substring(quebra + 1));
                if (bruto.Length > melhor.Length) melhor = bruto;
            }
            return melhor;
        }

        private static string Obter(Dictionary<string, string> mapa, string nome)
        {
            string valor;
            return mapa.TryGetValue(nome, out valor) ? valor : "";
        }
    }
}
