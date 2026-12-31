// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Analise pura de respostas IMAP (sem WinRT), testavel com transcricoes
// sinteticas realistas. Nenhum conteudo de mensagem entra no diagnostico.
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

    public static class AnaliseImap
    {
        public static string ExtrairNomePasta(string linhaList)
        {
            if (string.IsNullOrEmpty(linhaList)) return "";
            // * LIST (\HasNoChildren) "/" "[Gmail]/Todos os e-mails"
            // O nome e o ultimo elemento; delimitador tambem pode vir entre aspas.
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
            // fica por ultimo e nunca pode travar a sincronizacao principal.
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
            // A conexao entrega cada literal remontado numa string com quebras,
            // mas aceitar tambem a transcricao linha a linha deixa o parser
            // robusto a variacoes do servidor.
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
            // Remove a linha final ")" do FETCH, sem tocar no cabecalho.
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
            mensagem.TemAnexo = prefixo.ToLowerInvariant().Contains("\"attachment\"") ||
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

        private static string Obter(Dictionary<string, string> mapa, string nome)
        {
            string valor;
            return mapa.TryGetValue(nome, out valor) ? valor : "";
        }
    }
}
