// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: análise e montagem MIME puras (sem WinRT): codificações,
// cabeçalhos, partes, anexos, HTML seguro e envio.
// Entradas: mensagem bruta baixada ou campos de composição com anexos
// escolhidos pelo usuário.
// Saídas: MensagemMime com texto/HTML/anexos, HTML sanitizado para o WebView
// e mensagem pronta para o SMTP.
// Invariantes: anexo acima do teto local vira metadado; HTML perde script,
// formulário, manipulador on* e URL javascript:.
// Limites: charset desconhecido cai para UTF-8 sem exceção; profundidade
// multipart e corpo têm teto para o aparelho de 1 GB.
// Falhas: parte malformada é ignorada ou vira texto seguro; nunca executa
// conteúdo do e-mail nem baixa imagem remota sozinho.
//
// Análise MIME pura (sem WinRT), testável com dados sintéticos.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public sealed class MensagemMime
    {
        public Dictionary<string, string> Cabecalhos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string CorpoTexto = "";
        public string CorpoHtml = "";
        public List<Anexo> Anexos = new List<Anexo>();

        public string Cabecalho(string nome)
        {
            string valor;
            return Cabecalhos.TryGetValue(nome, out valor) ? valor : "";
        }
    }

    public static class Mime
    {
        // ---------- codificações ----------

        public static string DecodificarBytes(byte[] bytes, string charset)
        {
            if (bytes == null || bytes.Length == 0) return "";
            string cs = (charset ?? "utf-8").Trim().Trim('"').ToLowerInvariant();
            if (cs == "utf-8" || cs == "utf8")
                return new UTF8Encoding(false, false).GetString(bytes, 0, bytes.Length);
            if (cs == "us-ascii" || cs == "ascii" || cs == "iso-8859-1" || cs == "latin1" ||
                cs == "iso8859-1" || cs == "iso_8859-1")
            {
                StringBuilder sb = new StringBuilder(bytes.Length);
                foreach (byte b in bytes) sb.Append((char)b);
                return sb.ToString();
            }
            if (cs == "windows-1252" || cs == "cp1252" || cs == "windows-1250")
            {
                StringBuilder sb = new StringBuilder(bytes.Length);
                foreach (byte b in bytes) sb.Append(Windows1252(b));
                return sb.ToString();
            }
            if (cs == "iso-8859-15")
            {
                StringBuilder sb = new StringBuilder(bytes.Length);
                foreach (byte b in bytes) sb.Append(b == 0xA4 ? '\u20AC' : (char)b);
                return sb.ToString();
            }
            // Charset desconhecido: tenta UTF-8 sem lançar exceção.
            return new UTF8Encoding(false, false).GetString(bytes, 0, bytes.Length);
        }

        private static char Windows1252(byte b)
        {
            switch (b)
            {
                case 0x80: return '\u20AC'; case 0x82: return '\u201A';
                case 0x83: return '\u0192'; case 0x84: return '\u201E';
                case 0x85: return '\u2026'; case 0x86: return '\u2020';
                case 0x87: return '\u2021'; case 0x88: return '\u02C6';
                case 0x89: return '\u2030'; case 0x8A: return '\u0160';
                case 0x8B: return '\u2039'; case 0x8C: return '\u0152';
                case 0x8E: return '\u017D'; case 0x91: return '\u2018';
                case 0x92: return '\u2019'; case 0x93: return '\u201C';
                case 0x94: return '\u201D'; case 0x95: return '\u2022';
                case 0x96: return '\u2013'; case 0x97: return '\u2014';
                case 0x98: return '\u02DC'; case 0x99: return '\u2122';
                case 0x9A: return '\u0161'; case 0x9B: return '\u203A';
                case 0x9C: return '\u0153'; case 0x9E: return '\u017E';
                case 0x9F: return '\u0178';
                default: return (char)b;
            }
        }

        public static byte[] DecodificarBase64(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return new byte[0];
            StringBuilder limpo = new StringBuilder(texto.Length);
            foreach (char c in texto)
            {
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                    (c >= '0' && c <= '9') || c == '+' || c == '/' || c == '=')
                    limpo.Append(c);
            }
            string s = limpo.ToString();
            int resto = s.Length % 4;
            if (resto == 1) s = s.Substring(0, s.Length - 1);
            else if (resto > 0) s = s.PadRight(s.Length + (4 - resto), '=');
            try { return Convert.FromBase64String(s); }
            catch (FormatException) { return new byte[0]; }
        }

        public static byte[] DecodificarQuotedPrintable(string texto, bool cabecalho)
        {
            List<byte> bytes = new List<byte>();
            if (texto == null) return bytes.ToArray();
            for (int i = 0; i < texto.Length; i++)
            {
                char c = texto[i];
                if (c == '=' && i + 2 < texto.Length + 0)
                {
                    // Quebra suave de linha: "=\r\n" ou "=\n".
                    if (i + 2 < texto.Length && texto[i + 1] == '\r' && texto[i + 2] == '\n')
                    { i += 2; continue; }
                    if (i + 1 < texto.Length && texto[i + 1] == '\n')
                    { i += 1; continue; }
                    if (i + 2 < texto.Length && EhHex(texto[i + 1]) && EhHex(texto[i + 2]))
                    {
                        bytes.Add((byte)(ValorHex(texto[i + 1]) * 16 + ValorHex(texto[i + 2])));
                        i += 2;
                        continue;
                    }
                    bytes.Add((byte)'=');
                }
                else if (c == '_' && cabecalho)
                {
                    bytes.Add((byte)' ');
                }
                else if (c < 128)
                {
                    bytes.Add((byte)c);
                }
                else
                {
                    // Caractere já decodificado no meio do texto: mantém em UTF-8.
                    bytes.AddRange(new UTF8Encoding(false).GetBytes(c.ToString()));
                }
            }
            return bytes.ToArray();
        }

        private static bool EhHex(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');
        }

        private static int ValorHex(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return c - 'a' + 10;
        }

        /// <summary>Decodifica encoded-words RFC 2047: =?charset?B/Q?texto?=</summary>
        public static string DecodificarCabecalho(string valor)
        {
            if (string.IsNullOrEmpty(valor)) return "";
            StringBuilder resultado = new StringBuilder();
            int i = 0;
            bool anteriorEraEncoded = false;
            while (i < valor.Length)
            {
                int inicio = valor.IndexOf("=?", i, StringComparison.Ordinal);
                if (inicio < 0)
                {
                    resultado.Append(valor.Substring(i));
                    break;
                }
                int fim = valor.IndexOf("?=", inicio + 2, StringComparison.Ordinal);
                if (fim < 0)
                {
                    resultado.Append(valor.Substring(i));
                    break;
                }
                string meio = valor.Substring(i, inicio - i);
                // Espaço entre dois encoded-words não faz parte do texto.
                if (!(anteriorEraEncoded && meio.Trim().Length == 0))
                    resultado.Append(meio);

                string dentro = valor.Substring(inicio + 2, fim - inicio - 2);
                string[] partes = dentro.Split('?');
                if (partes.Length == 3)
                {
                    string charset = partes[0];
                    string codificacao = partes[1].ToUpperInvariant();
                    byte[] bytes = codificacao == "B"
                        ? DecodificarBase64(partes[2])
                        : DecodificarQuotedPrintable(partes[2], true);
                    resultado.Append(DecodificarBytes(bytes, charset));
                    anteriorEraEncoded = true;
                }
                else
                {
                    resultado.Append(valor.Substring(inicio, fim + 2 - inicio));
                    anteriorEraEncoded = false;
                }
                i = fim + 2;
            }
            return resultado.ToString().Trim();
        }

        // ---------- cabeçalhos ----------

        public static Dictionary<string, string> AnalisarCabecalhos(string bloco)
        {
            Dictionary<string, string> mapa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(bloco)) return mapa;
            string normalizado = bloco.Replace("\r\n", "\n").Replace("\r", "\n");
            string[] linhas = normalizado.Split('\n');
            string nomeAtual = null;
            StringBuilder valorAtual = new StringBuilder();
            foreach (string linha in linhas)
            {
                if (linha.Length == 0) break;
                if ((linha[0] == ' ' || linha[0] == '\t') && nomeAtual != null)
                {
                    valorAtual.Append(' ').Append(linha.Trim());
                    continue;
                }
                if (nomeAtual != null)
                    GuardarCabecalho(mapa, nomeAtual, valorAtual.ToString());
                int doisPontos = linha.IndexOf(':');
                if (doisPontos <= 0) { nomeAtual = null; continue; }
                nomeAtual = linha.Substring(0, doisPontos).Trim();
                valorAtual = new StringBuilder(linha.Substring(doisPontos + 1).Trim());
            }
            if (nomeAtual != null)
                GuardarCabecalho(mapa, nomeAtual, valorAtual.ToString());
            return mapa;
        }

        private static void GuardarCabecalho(Dictionary<string, string> mapa, string nome, string valor)
        {
            string existente;
            if (mapa.TryGetValue(nome, out existente))
                mapa[nome] = existente + ", " + valor.Trim();
            else
                mapa[nome] = valor.Trim();
        }

        public static string Parametro(string valorCabecalho, string nome)
        {
            if (string.IsNullOrEmpty(valorCabecalho)) return "";
            string[] partes = valorCabecalho.Split(';');
            foreach (string parte in partes)
            {
                string p = parte.Trim();
                int igual = p.IndexOf('=');
                if (igual <= 0) continue;
                string chave = p.Substring(0, igual).Trim();
                // filename*=utf-8''nome%20com%20espaço (RFC 2231 simplificado)
                bool estendido = chave.EndsWith("*");
                if (estendido) chave = chave.Substring(0, chave.Length - 1);
                if (!string.Equals(chave, nome, StringComparison.OrdinalIgnoreCase)) continue;
                string valor = p.Substring(igual + 1).Trim().Trim('"');
                if (estendido)
                {
                    int aspas1 = valor.IndexOf('\'');
                    int aspas2 = aspas1 >= 0 ? valor.IndexOf('\'', aspas1 + 1) : -1;
                    if (aspas2 >= 0)
                    {
                        string charset = valor.Substring(0, aspas1);
                        string codificado = valor.Substring(aspas2 + 1);
                        List<byte> bytes = new List<byte>();
                        for (int i = 0; i < codificado.Length; i++)
                        {
                            if (codificado[i] == '%' && i + 2 < codificado.Length &&
                                EhHex(codificado[i + 1]) && EhHex(codificado[i + 2]))
                            {
                                bytes.Add((byte)(ValorHex(codificado[i + 1]) * 16 + ValorHex(codificado[i + 2])));
                                i += 2;
                            }
                            else if (codificado[i] < 128) bytes.Add((byte)codificado[i]);
                        }
                        return DecodificarBytes(bytes.ToArray(), charset);
                    }
                }
                return DecodificarCabecalho(valor);
            }
            return "";
        }

        public static string TipoPrincipal(string contentType)
        {
            if (string.IsNullOrEmpty(contentType)) return "text/plain";
            int pontoVirgula = contentType.IndexOf(';');
            string tipo = pontoVirgula >= 0 ? contentType.Substring(0, pontoVirgula) : contentType;
            tipo = tipo.Trim().ToLowerInvariant();
            return tipo.Length == 0 ? "text/plain" : tipo;
        }

        // ---------- mensagem completa ----------

        // Entrada da análise completa: separa cabeçalhos do corpo e desce nas
        // partes multipart com teto de profundidade, sem executar nada do e-mail.
        public static MensagemMime Analisar(string bruto)
        {
            MensagemMime mensagem = new MensagemMime();
            if (string.IsNullOrEmpty(bruto)) return mensagem;
            string cabecalhos;
            string corpo;
            SepararCabecalhosCorpo(bruto, out cabecalhos, out corpo);
            mensagem.Cabecalhos = AnalisarCabecalhos(cabecalhos);
            AnalisarParte(mensagem.Cabecalhos, corpo, mensagem, 0);
            if (string.IsNullOrEmpty(mensagem.CorpoTexto) && !string.IsNullOrEmpty(mensagem.CorpoHtml))
                mensagem.CorpoTexto = HtmlParaTexto(mensagem.CorpoHtml);
            return mensagem;
        }

        public static void SepararCabecalhosCorpo(string bruto, out string cabecalhos, out string corpo)
        {
            int pos = bruto.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (pos >= 0)
            {
                cabecalhos = bruto.Substring(0, pos);
                corpo = bruto.Substring(pos + 4);
                return;
            }
            pos = bruto.IndexOf("\n\n", StringComparison.Ordinal);
            if (pos >= 0)
            {
                cabecalhos = bruto.Substring(0, pos);
                corpo = bruto.Substring(pos + 2);
                return;
            }
            cabecalhos = bruto;
            corpo = "";
        }

        private static void AnalisarParte(Dictionary<string, string> cabecalhos, string corpo,
            MensagemMime mensagem, int profundidade)
        {
            if (profundidade > 12) return;
            string contentType = Obter(cabecalhos, "Content-Type");
            string tipo = TipoPrincipal(contentType);
            string disposicao = Obter(cabecalhos, "Content-Disposition");
            string nomeArquivo = Parametro(disposicao, "filename");
            if (string.IsNullOrEmpty(nomeArquivo)) nomeArquivo = Parametro(contentType, "name");
            bool ehAnexo = disposicao.ToLowerInvariant().Contains("attachment") ||
                           (!string.IsNullOrEmpty(nomeArquivo) && !tipo.StartsWith("text/") &&
                            !tipo.StartsWith("multipart/"));

            if (tipo.StartsWith("multipart/"))
            {
                string limite = Parametro(contentType, "boundary");
                if (string.IsNullOrEmpty(limite)) return;
                List<string> partes = DividirMultipart(corpo, limite);
                foreach (string parte in partes)
                {
                    string cabParte, corpoParte;
                    SepararCabecalhosCorpo(parte, out cabParte, out corpoParte);
                    AnalisarParte(AnalisarCabecalhos(cabParte), corpoParte, mensagem, profundidade + 1);
                }
                return;
            }

            string codificacao = Obter(cabecalhos, "Content-Transfer-Encoding").Trim().ToLowerInvariant();
            byte[] bytes;
            if (codificacao == "base64") bytes = DecodificarBase64(corpo);
            else if (codificacao == "quoted-printable") bytes = DecodificarQuotedPrintable(corpo, false);
            else bytes = BytesLatinos(corpo);

            if (ehAnexo || (!tipo.StartsWith("text/") && tipo != "message/rfc822"))
            {
                Anexo anexo = new Anexo();
                anexo.Nome = string.IsNullOrEmpty(nomeArquivo) ? "anexo" : nomeArquivo;
                anexo.TipoMime = tipo;
                anexo.IdConteudo = Obter(cabecalhos, "Content-ID")
                    .Trim().Trim('<', '>');
                anexo.Tamanho = bytes.Length;
                // Teto de 5 MB por anexo guardado aqui (Lumia com 1 GB): acima dele
                // ficam só os metadados; o conteúdo continua no servidor e pode
                // ser baixado sob demanda, sem encher o espelho cifrado.
                if (bytes.Length <= 5 * 1024 * 1024)
                    anexo.ConteudoBase64 = Convert.ToBase64String(bytes);
                mensagem.Anexos.Add(anexo);
                return;
            }

            if (tipo == "message/rfc822")
            {
                MensagemMime interna = Analisar(DecodificarBytes(bytes, "utf-8"));
                if (string.IsNullOrEmpty(mensagem.CorpoTexto)) mensagem.CorpoTexto = interna.CorpoTexto;
                if (string.IsNullOrEmpty(mensagem.CorpoHtml)) mensagem.CorpoHtml = interna.CorpoHtml;
                mensagem.Anexos.AddRange(interna.Anexos);
                return;
            }

            string charset = Parametro(contentType, "charset");
            string texto = DecodificarBytes(bytes, string.IsNullOrEmpty(charset) ? "utf-8" : charset);
            if (tipo == "text/html")
            {
                if (string.IsNullOrEmpty(mensagem.CorpoHtml)) mensagem.CorpoHtml = texto;
            }
            else
            {
                if (string.IsNullOrEmpty(mensagem.CorpoTexto)) mensagem.CorpoTexto = texto.Trim();
            }
        }

        private static string Obter(Dictionary<string, string> mapa, string nome)
        {
            string valor;
            return mapa.TryGetValue(nome, out valor) ? valor : "";
        }

        public static byte[] BytesLatinos(string texto)
        {
            byte[] bytes = new byte[texto.Length];
            for (int i = 0; i < texto.Length; i++)
                bytes[i] = texto[i] < 256 ? (byte)texto[i] : (byte)'?';
            return bytes;
        }

        public static List<string> DividirMultipart(string corpo, string limite)
        {
            List<string> partes = new List<string>();
            string marcador = "--" + limite;
            string normalizado = corpo.Replace("\r\n", "\n");
            string[] linhas = normalizado.Split('\n');
            StringBuilder atual = null;
            foreach (string linha in linhas)
            {
                string aparada = linha.TrimEnd();
                if (aparada == marcador || aparada == marcador + "--")
                {
                    if (atual != null) partes.Add(atual.ToString());
                    atual = aparada == marcador ? new StringBuilder() : null;
                    continue;
                }
                if (atual != null) atual.Append(linha).Append("\r\n");
            }
            return partes;
        }

        // ---------- endereços e datas ----------

        public static void AnalisarEndereco(string valor, out string nome, out string email)
        {
            nome = ""; email = "";
            if (string.IsNullOrEmpty(valor)) return;
            string decodificado = DecodificarCabecalho(valor);
            int abre = decodificado.IndexOf('<');
            int fecha = decodificado.IndexOf('>');
            if (abre >= 0 && fecha > abre)
            {
                email = decodificado.Substring(abre + 1, fecha - abre - 1).Trim();
                nome = decodificado.Substring(0, abre).Trim().Trim('"').Trim();
            }
            else
            {
                email = decodificado.Trim().Trim('"');
            }
            if (string.IsNullOrEmpty(nome)) nome = email;
        }

        public static DateTime AnalisarData(string valor)
        {
            if (string.IsNullOrEmpty(valor)) return DateTime.UtcNow;
            string limpo = valor.Trim();
            int parenteses = limpo.IndexOf('(');
            if (parenteses > 0) limpo = limpo.Substring(0, parenteses).Trim();
            // Fuso RFC 5322 "-0300" vira "-03:00" para o formato zzz.
            if (limpo.Length > 5)
            {
                string fim = limpo.Substring(limpo.Length - 5);
                if ((fim[0] == '+' || fim[0] == '-') && EhHex(fim[1]) && EhHex(fim[2]) &&
                    EhHex(fim[3]) && EhHex(fim[4]) && limpo[limpo.Length - 6] == ' ')
                {
                    limpo = limpo.Substring(0, limpo.Length - 5) +
                        fim.Substring(0, 3) + ":" + fim.Substring(3, 2);
                }
            }
            limpo = limpo.Replace(" GMT", " +00:00").Replace(" UT", " +00:00")
                         .Replace(" Z", " +00:00");
            // Dia da semana errado não pode derrubar a data.
            int virgula = limpo.IndexOf(", ");
            if (virgula > 0 && virgula <= 4) limpo = limpo.Substring(virgula + 2);
            string[] formatos =
            {
                "ddd, dd MMM yyyy HH:mm:ss zzz",
                "ddd, d MMM yyyy HH:mm:ss zzz",
                "dd MMM yyyy HH:mm:ss zzz",
                "ddd, dd MMM yyyy HH:mm zzz",
                "yyyy-MM-ddTHH:mm:sszzz"
            };
            DateTimeOffset resultado;
            foreach (string formato in formatos)
            {
                if (DateTimeOffset.TryParseExact(limpo, formato, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out resultado))
                    return resultado.UtcDateTime;
            }
            if (DateTimeOffset.TryParse(limpo, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out resultado))
                return resultado.UtcDateTime;
            return DateTime.UtcNow;
        }

        // ---------- HTML seguro ----------

        public static string HtmlParaTexto(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";
            string texto = html;
            texto = RemoverBloco(texto, "script");
            texto = RemoverBloco(texto, "style");
            texto = texto.Replace("<br>", "\n").Replace("<br/>", "\n").Replace("<br />", "\n");
            texto = texto.Replace("</p>", "\n\n").Replace("</div>", "\n").Replace("</li>", "\n");
            StringBuilder sb = new StringBuilder();
            bool dentroTag = false;
            foreach (char c in texto)
            {
                if (c == '<') dentroTag = true;
                else if (c == '>') dentroTag = false;
                else if (!dentroTag) sb.Append(c);
            }
            string decodificado = DecodificarEntidades(sb.ToString());
            // Colapsa linhas em branco repetidas.
            string[] linhas = decodificado.Replace("\r\n", "\n").Split('\n');
            StringBuilder final = new StringBuilder();
            int vazias = 0;
            foreach (string linha in linhas)
            {
                string aparada = linha.Trim();
                if (aparada.Length == 0)
                {
                    vazias++;
                    if (vazias <= 1 && final.Length > 0) final.Append('\n');
                }
                else
                {
                    vazias = 0;
                    final.Append(aparada).Append('\n');
                }
            }
            return final.ToString().Trim();
        }

        private static string RemoverBloco(string html, string tag)
        {
            // Passada única com StringBuilder: até a 0.2.4 cada bloco
            // removido copiava o HTML inteiro de novo, e um e-mail de
            // marketing com muitos blocos travava o parse no Lumia.
            StringBuilder sb = new StringBuilder(html.Length);
            int i = 0;
            while (i < html.Length)
            {
                int inicio = html.IndexOf("<" + tag, i,
                    StringComparison.OrdinalIgnoreCase);
                if (inicio < 0)
                {
                    sb.Append(html.Substring(i));
                    break;
                }
                sb.Append(html.Substring(i, inicio - i));
                int fim = html.IndexOf("</" + tag + ">", inicio,
                    StringComparison.OrdinalIgnoreCase);
                if (fim < 0) break;
                i = fim + tag.Length + 3;
            }
            return sb.ToString();
        }

        public static string DecodificarEntidades(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return "";
            return texto
                .Replace("&nbsp;", " ").Replace("&amp;", "&").Replace("&lt;", "<")
                .Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&#39;", "'")
                .Replace("&apos;", "'").Replace("&ccedil;", "\u00E7").Replace("&Ccedil;", "\u00C7")
                .Replace("&atilde;", "\u00E3").Replace("&otilde;", "\u00F5")
                .Replace("&aacute;", "\u00E1").Replace("&eacute;", "\u00E9")
                .Replace("&iacute;", "\u00ED").Replace("&oacute;", "\u00F3")
                .Replace("&uacute;", "\u00FA").Replace("&agrave;", "\u00E0")
                .Replace("&ecirc;", "\u00EA").Replace("&ocirc;", "\u00F4");
        }

        /// <summary>
        /// Sanitiza HTML para o WebView com JavaScript desligado: remove script,
        /// iframe, objeto, formulário, manipuladores on*, URLs javascript: e,
        /// se imagens remotas estiverem desligadas, o src de imagens http(s).
        /// </summary>
        public static string SanitizarHtml(string html, bool imagensRemotas)
        {
            if (string.IsNullOrEmpty(html)) return "";
            string resultado = html;
            foreach (string tag in new[] { "script", "iframe", "object", "form", "noscript", "style", "svg", "math", "template" })
                resultado = RemoverBloco(resultado, tag);
            resultado = RemoverTagSolta(resultado, "embed");
            resultado = RemoverTagSolta(resultado, "link");
            resultado = RemoverTagSolta(resultado, "meta");
            resultado = RemoverTagSolta(resultado, "base");

            StringBuilder sb = new StringBuilder(resultado.Length);
            int i = 0;
            while (i < resultado.Length)
            {
                int abre = resultado.IndexOf('<', i);
                if (abre < 0) { sb.Append(resultado.Substring(i)); break; }
                sb.Append(resultado.Substring(i, abre - i));
                int fecha = resultado.IndexOf('>', abre);
                if (fecha < 0) { sb.Append(resultado.Substring(abre)); break; }
                string tag = resultado.Substring(abre, fecha - abre + 1);
                sb.Append(LimparTag(tag, imagensRemotas));
                i = fecha + 1;
            }
            return sb.ToString();
        }

        private static string RemoverTagSolta(string html, string tag)
        {
            StringBuilder sb = new StringBuilder(html.Length);
            int i = 0;
            while (i < html.Length)
            {
                int inicio = html.IndexOf("<" + tag, i,
                    StringComparison.OrdinalIgnoreCase);
                if (inicio < 0)
                {
                    sb.Append(html.Substring(i));
                    break;
                }
                sb.Append(html.Substring(i, inicio - i));
                int fim = html.IndexOf('>', inicio);
                if (fim < 0) break;
                i = fim + 1;
            }
            return sb.ToString();
        }

        private static string LimparTag(string tag, bool imagensRemotas)
        {
            // Remove atributos perigosos de forma conservadora.
            string[] perigosos = { "onclick", "ondblclick", "onload", "onerror", "onmouseover",
                "onfocus", "onblur", "onsubmit", "onkeydown", "onkeyup", "onkeypress",
                "onchange", "oninput", "formaction", "xlink:href", "srcset",
                "background", "poster", "data", "action", "ping" };
            string resultado = tag;
            foreach (string atributo in perigosos)
                resultado = RemoverAtributo(resultado, atributo);
            resultado = RemoverValorAtributoPerigoso(resultado, "href");
            resultado = RemoverValorAtributoPerigoso(resultado, "src");
            string minuscula = resultado.ToLowerInvariant();
            // Link só http/https/mailto; clique é interceptado pela tela.
            string href = ValorAtributo(resultado, "href");
            if (href.Length > 0 && !href.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) &&
                !href.StartsWith("#"))
                resultado = RemoverAtributo(resultado, "href");
            // Estilo com url()/expression/javascript sai inteiro.
            string estilo = ValorAtributo(resultado, "style").ToLowerInvariant();
            if (estilo.Contains("url(") || estilo.Contains("expression") ||
                estilo.Contains("javascript:"))
                resultado = RemoverAtributo(resultado, "style");
            if (minuscula.StartsWith("<img"))
            {
                string src = ValorAtributo(resultado, "src");
                bool embutida = src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase);
                if (!embutida && !imagensRemotas)
                    resultado = RemoverAtributo(resultado, "src");
                else if (!embutida && !ImagensEmail.UrlRemotaAceitavel(src))
                    resultado = RemoverAtributo(resultado, "src");
            }
            else if (minuscula.StartsWith("<input") ||
                     minuscula.StartsWith("<button") ||
                     minuscula.StartsWith("<select") ||
                     minuscula.StartsWith("<textarea"))
            {
                // Formulário já foi removido; controle solto vira inerte.
                resultado = RemoverAtributo(resultado, "src");
                resultado = RemoverAtributo(resultado, "href");
            }
            return resultado;
        }

        private static string RemoverAtributo(string tag, string atributo)
        {
            string resultado = tag;
            while (true)
            {
                int pos = -1;
                int busca = 0;
                while (busca < resultado.Length)
                {
                    int achado = resultado.IndexOf(atributo, busca,
                        StringComparison.OrdinalIgnoreCase);
                    if (achado < 0) break;
                    // Fronteira de atributo: "data" dentro de
                    // src="data:image..." não é atributo data=.
                    if (achado > 0 && (resultado[achado - 1] == ' ' ||
                        resultado[achado - 1] == '\t'))
                    { pos = achado; break; }
                    busca = achado + atributo.Length;
                }
                if (pos < 0) return resultado;
                int fim = pos + atributo.Length;
                while (fim < resultado.Length && (resultado[fim] == ' ' || resultado[fim] == '\t')) fim++;
                if (fim < resultado.Length && resultado[fim] == '=')
                {
                    fim++;
                    while (fim < resultado.Length && resultado[fim] == ' ') fim++;
                    if (fim < resultado.Length && (resultado[fim] == '"' || resultado[fim] == '\''))
                    {
                        char aspas = resultado[fim];
                        fim++;
                        while (fim < resultado.Length && resultado[fim] != aspas) fim++;
                        if (fim < resultado.Length) fim++;
                    }
                    else
                    {
                        while (fim < resultado.Length && resultado[fim] != ' ' && resultado[fim] != '>') fim++;
                    }
                }
                resultado = resultado.Substring(0, pos) + resultado.Substring(fim);
            }
        }

        private static string RemoverValorAtributoPerigoso(string tag, string atributo)
        {
            string minuscula = tag.ToLowerInvariant();
            int pos = minuscula.IndexOf(atributo + "=", StringComparison.Ordinal);
            if (pos < 0) return tag;
            string resto = minuscula.Substring(pos);
            if (resto.Contains("javascript:") || resto.Contains("vbscript:") || resto.Contains("data:text/html"))
                return RemoverAtributo(tag, atributo);
            return tag;
        }

        public static string ValorAtributo(string tag, string atributo)
        {
            if (string.IsNullOrEmpty(tag)) return "";
            int pos = tag.IndexOf(atributo + "=", StringComparison.OrdinalIgnoreCase);
            if (pos < 0) return "";
            int inicio = pos + atributo.Length + 1;
            while (inicio < tag.Length && tag[inicio] == ' ') inicio++;
            if (inicio >= tag.Length) return "";
            if (tag[inicio] == '"' || tag[inicio] == '\'')
            {
                char aspas = tag[inicio++];
                int fim = tag.IndexOf(aspas, inicio);
                return fim < 0 ? "" : tag.Substring(inicio, fim - inicio)
                    .Replace("&amp;", "&");
            }
            int fimSemAspas = inicio;
            while (fimSemAspas < tag.Length && tag[fimSemAspas] != ' ' &&
                   tag[fimSemAspas] != '>') fimSemAspas++;
            return tag.Substring(inicio, fimSemAspas - inicio)
                .Replace("&amp;", "&");
        }

        /// <summary>
        /// HTML final da leitura (0.3.0): sanitiza, resolve cid: com os
        /// anexos embutidos e troca imagem remota permitida pelo cache
        /// cifrado (data:). Remota sem permissão/cache perde o src:
        /// WebView nunca busca rede sozinho nem manda cookie.
        /// </summary>
        public static string PrepararHtmlSeguro(string html,
            List<Anexo> anexos, Dictionary<string, string> cacheDataUri)
        {
            if (string.IsNullOrEmpty(html)) return "";
            string resultado = html;
            if (anexos != null)
                foreach (Anexo anexo in anexos)
                {
                    if (string.IsNullOrEmpty(anexo.IdConteudo) ||
                        string.IsNullOrEmpty(anexo.ConteudoBase64) ||
                        !(anexo.TipoMime ?? "").StartsWith("image/"))
                        continue;
                    string data = "data:" + anexo.TipoMime + ";base64," +
                        anexo.ConteudoBase64;
                    resultado = resultado.Replace("cid:" + anexo.IdConteudo, data);
                    resultado = resultado.Replace("CID:" + anexo.IdConteudo, data);
                }
            if (cacheDataUri != null)
                foreach (KeyValuePair<string, string> par in cacheDataUri)
                {
                    resultado = resultado.Replace(par.Key, par.Value);
                    resultado = resultado.Replace(
                        par.Key.Replace("&", "&amp;"), par.Value);
                }
            // Depois das trocas, qualquer remota restante sai na sanitização.
            return SanitizarHtml(resultado, false);
        }

        // Fundo legivel do cartao HTML no tema escuro (0.3.1): e-mail
        // claro comum vai em cartao branco com texto escuro; e-mail que
        // pede texto claro sem fundo escuro proprio vai em cartao
        // escuro. Cores inline legiveis do remetente sao respeitadas;
        // o contenedor so garante contraste minimo do padrao.
        public static string FundoCartaoHtml(string html)
        {
            string h = (html ?? "").ToLowerInvariant();
            bool textoClaro = h.Contains("color:#fff") ||
                h.Contains("color: #fff") || h.Contains("color:white") ||
                h.Contains("color: white") || h.Contains("color:#ffffff") ||
                h.Contains("color: #ffffff");
            bool fundoEscuro = h.Contains("background:#000") ||
                h.Contains("background: #000") ||
                h.Contains("background-color:#000") ||
                h.Contains("background-color: #000") ||
                h.Contains("bgcolor=\"#000") ||
                h.Contains("background:#111") ||
                h.Contains("background-color:#111");
            return textoClaro && !fundoEscuro ? "#111111" : "#ffffff";
        }

        public static string EscaparHtml(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return "";
            return texto.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                        .Replace("\"", "&quot;");
        }

        // ---------- montagem para envio ----------

        public static string CodificarAssunto(string assunto)
        {
            bool precisa = false;
            foreach (char c in assunto) if (c > 127) precisa = true;
            if (!precisa) return assunto;
            string base64 = Convert.ToBase64String(new UTF8Encoding(false).GetBytes(assunto));
            return "=?UTF-8?B?" + base64 + "?=";
        }

        // Montagem para envio: cabeçalhos codificados, corpo e anexos em
        // base64 quebrado em linhas; quem envia é o SMTP em Rede.cs.
        public static string MontarMensagemEnvio(string deNome, string deEmail, string para, string cc,
            string assunto, string corpo, List<Anexo> anexos)
        {
            StringBuilder sb = new StringBuilder();
            string nomeCodificado = CodificarAssunto(deNome ?? "");
            sb.Append("From: ");
            if (!string.IsNullOrEmpty(nomeCodificado)) sb.Append(nomeCodificado).Append(" ");
            sb.Append("<").Append(deEmail).Append(">\r\n");
            sb.Append("To: ").Append(para).Append("\r\n");
            if (!string.IsNullOrEmpty(cc)) sb.Append("Cc: ").Append(cc).Append("\r\n");
            sb.Append("Subject: ").Append(CodificarAssunto(assunto ?? "")).Append("\r\n");
            sb.Append("Date: ").Append(DateTimeOffset.Now.ToString("ddd, dd MMM yyyy HH:mm:ss zzz",
                CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("MIME-Version: 1.0\r\n");
            sb.Append("X-Mailer: CorreioX para Lumia\r\n");

            string corpoNormalizado = (corpo ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            if (anexos == null || anexos.Count == 0)
            {
                sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
                sb.Append("Content-Transfer-Encoding: base64\r\n\r\n");
                sb.Append(QuebrarBase64(Convert.ToBase64String(
                    new UTF8Encoding(false).GetBytes(corpoNormalizado))));
                sb.Append("\r\n");
                return sb.ToString();
            }

            string limite = "correiox-" + Guid.NewGuid().ToString("N");
            sb.Append("Content-Type: multipart/mixed; boundary=\"").Append(limite).Append("\"\r\n\r\n");
            sb.Append("--").Append(limite).Append("\r\n");
            sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
            sb.Append("Content-Transfer-Encoding: base64\r\n\r\n");
            sb.Append(QuebrarBase64(Convert.ToBase64String(
                new UTF8Encoding(false).GetBytes(corpoNormalizado))));
            sb.Append("\r\n");
            foreach (Anexo anexo in anexos)
            {
                sb.Append("--").Append(limite).Append("\r\n");
                sb.Append("Content-Type: ").Append(anexo.TipoMime)
                  .Append("; name=\"").Append(CodificarAssunto(anexo.Nome)).Append("\"\r\n");
                sb.Append("Content-Transfer-Encoding: base64\r\n");
                sb.Append("Content-Disposition: attachment; filename=\"")
                  .Append(CodificarAssunto(anexo.Nome)).Append("\"\r\n\r\n");
                sb.Append(QuebrarBase64(anexo.ConteudoBase64 ?? ""));
                sb.Append("\r\n");
            }
            sb.Append("--").Append(limite).Append("--\r\n");
            return sb.ToString();
        }

        public static string QuebrarBase64(string base64)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < base64.Length; i += 76)
            {
                int tamanho = Math.Min(76, base64.Length - i);
                sb.Append(base64.Substring(i, tamanho)).Append("\r\n");
            }
            return sb.ToString().TrimEnd('\r', '\n');
        }

        // Endereços para RCPT TO: extrai só o endereço de cada destinatário;
        // nome de exibição não vai para o envelope SMTP.
        public static List<string> ExtrairEnderecos(string texto)
        {
            List<string> enderecos = new List<string>();
            if (string.IsNullOrEmpty(texto)) return enderecos;
            foreach (string parte in texto.Split(new[] { ',', ';' }))
            {
                string nome, email;
                AnalisarEndereco(parte.Trim(), out nome, out email);
                if (email.Contains("@")) enderecos.Add(email);
            }
            return enderecos;
        }
    }
}
