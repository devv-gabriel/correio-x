// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: fachada do classificador local explicável: categoria e spam só no
// espelho, nunca no provedor.
// Entradas: mensagem já baixada, Estado com aprendizado local e correções do
// usuário.
// Saídas: categoria, confiança, probabilidade de spam, motivos legíveis e
// SpamLocal gravados na mensagem local.
// Invariantes: remetente marcado pelo usuário vence a rede; formulário
// pedindo senha é spam mesmo se a rede hesitar.
// Limites: chaves de categoria ficam sem acento porque são valores
// persistidos; a tela traduz para exibição (NomeCategoria).
// Falhas: sem Estado, cai na pontuação legada por palavras-chave; nada aqui
// bloqueia baixar ou mostrar a mensagem.
//
// Classificador local explicável: rede neural MLP esparsa (RedeNeural.cs)
// com prior pequeno de palavras-chave e regras de segurança do remetente.
// Atua somente no espelho local; nunca mexe no provedor.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public static class Classificador
    {
        // Chaves persistidas sem acento de propósito: mudar a grafia aqui
        // orfanaria categoria já gravada no espelho; a tela mostra o nome bonito.
        public static readonly string[] Categorias =
        {
            "Compras", "Cobrancas", "Gerais", "Avisos", "Seguranca",
            "Verificacao", "Entregas", "Promocoes"
        };

        private static readonly Dictionary<string, string[]> Termos =
            new Dictionary<string, string[]>
            {
                { "Compras", new[] { "pedido confirmado", "sua compra", "nota fiscal", "recibo",
                    "order confirmed", "your order", "comprovante de compra" } },
                { "Cobrancas", new[] { "boleto", "vencimento", "fatura", "cobranca", "pagamento pendente",
                    "debito", "segunda via", "invoice", "payment due" } },
                { "Avisos", new[] { "aviso", "comunicado", "atualizacao", "manutencao programada",
                    "notice", "reminder", "lembrete" } },
                { "Seguranca", new[] { "alerta de seguranca", "novo acesso", "tentativa de login",
                    "senha alterada", "security alert", "sign-in", "dispositivo desconhecido" } },
                { "Verificacao", new[] { "codigo de verificacao", "confirme seu e-mail",
                    "confirme seu email", "verification code", "confirm your email",
                    "codigo de confirmacao", "ative sua conta" } },
                { "Entregas", new[] { "saiu para entrega", "objeto postado", "rastreio",
                    "codigo de rastreamento", "entregue", "shipped", "tracking", "out for delivery" } },
                { "Promocoes", new[] { "promocao", "desconto", "oferta", "cupom", "sale",
                    "black friday", "frete gratis", "% off", "imperdivel" } }
            };

        private static readonly string[] SinaisSpam =
        {
            "voce ganhou", "premio", "clique aqui", "urgente", "conta suspensa",
            "confirme seus dados", "atualize seus dados", "banco", "loteria",
            "dinheiro facil", "trabalhe de casa", "bitcoin", "criptomoeda",
            "viagra", "emagrecer", "credito aprovado", "emprestimo aprovado"
        };

        public static string Normalizar(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return "";
            string decomposto = texto.Normalize(NormalizationForm.FormD);
            StringBuilder sb = new StringBuilder(decomposto.Length);
            foreach (char c in decomposto)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        public static Dictionary<string, string[]> TermosPublicos()
        {
            return Termos;
        }

        // Com Estado, quem classifica é a rede neural local; o caminho por
        // palavras-chave abaixo é o legado sem Estado e serve de comparação.
        public static string Classificar(Mensagem mensagem, Estado estado)
        {
            if (estado != null)
                return RedeNeuralClassificador.Classificar(mensagem, estado).Categoria;
        {
            string texto = Normalizar(mensagem.Assunto + " " + mensagem.Remetente + " " +
                mensagem.RemetenteEmail + " " + mensagem.Previa + " " + mensagem.CorpoTexto);
            Dictionary<string, int> pontos = new Dictionary<string, int>();
            foreach (string categoria in Categorias) pontos[categoria] = 0;
            pontos["Gerais"] = 1;

            foreach (KeyValuePair<string, string[]> par in Termos)
            {
                foreach (string termo in par.Value)
                {
                    if (texto.Contains(Normalizar(termo))) pontos[par.Key] += 3;
                }
            }

            // Aprendizado local: correções anteriores pesam mais que as regras.
            if (estado != null && estado.PesosAprendidos != null)
            {
                foreach (KeyValuePair<string, Dictionary<string, int>> par in estado.PesosAprendidos)
                {
                    if (!texto.Contains(par.Key)) continue;
                    foreach (KeyValuePair<string, int> peso in par.Value)
                    {
                        int atual;
                        if (pontos.TryGetValue(peso.Key, out atual))
                            pontos[peso.Key] = atual + peso.Value;
                    }
                }
            }

            string melhor = "Gerais";
            int melhorPontos = -1;
            foreach (string categoria in Categorias)
            {
                if (pontos[categoria] > melhorPontos)
                {
                    melhorPontos = pontos[categoria];
                    melhor = categoria;
                }
            }
            return melhor;
        }
        }

        /// <summary>Ensina a rede neural a partir de uma correção do usuário.</summary>
        public static void Aprender(Mensagem mensagem, string categoriaCorreta, Estado estado)
        {
            if (estado == null || string.IsNullOrEmpty(categoriaCorreta)) return;
            RedeNeuralClassificador.AprenderCategoria(mensagem, categoriaCorreta, estado);
            estado.RevisaoClassificador++;
        }

        public static void AprenderSpam(Mensagem mensagem, bool spam, Estado estado)
        {
            if (estado == null) return;
            RedeNeuralClassificador.AprenderSpam(mensagem, spam, estado);
            estado.RevisaoClassificador++;
        }

        /// <summary>Pontuação legada de spam, mantida para testes comparativos.</summary>
        public static int PontuarSpam(Mensagem mensagem, Estado estado, out string motivos)
        {
            List<string> lista = new List<string>();
            int pontos = 0;
            string remetente = Normalizar(mensagem.RemetenteEmail);
            string texto = Normalizar(mensagem.Assunto + " " + mensagem.CorpoTexto + " " + mensagem.Previa);

            if (estado != null && estado.RemetentesSpam.Contains(remetente))
            {
                motivos = "remetente marcado por voce como spam";
                return 100;
            }
            if (estado != null && estado.RemetentesConfiaveis.Contains(remetente))
            {
                motivos = "remetente marcado por voce como confiavel";
                return 0;
            }

            foreach (string sinal in SinaisSpam)
            {
                if (texto.Contains(Normalizar(sinal)))
                {
                    pontos += 2;
                    lista.Add("contem \"" + sinal + "\"");
                }
            }

            int exclamacoes = 0;
            foreach (char c in mensagem.Assunto) if (c == '!') exclamacoes++;
            if (exclamacoes >= 2) { pontos += 1; lista.Add("muitas exclamacoes no assunto"); }

            int maiusculas = 0, letras = 0;
            foreach (char c in mensagem.Assunto)
            {
                if (char.IsLetter(c)) { letras++; if (char.IsUpper(c)) maiusculas++; }
            }
            if (letras >= 10 && maiusculas * 10 >= letras * 7)
            { pontos += 1; lista.Add("assunto quase todo em maiusculas"); }

            int links = ContarOcorrencias(texto, "http://") + ContarOcorrencias(texto, "https://");
            if (links >= 5) { pontos += 1; lista.Add("muitos links (" + links + ")"); }

            string html = Normalizar(mensagem.CorpoHtml);
            if (html.Contains("<form") || html.Contains("type=\"password\"") ||
                html.Contains("type='password'"))
            { pontos += 4; lista.Add("pede senha dentro do e-mail"); }

            motivos = lista.Count == 0 ? "nenhum sinal de spam" : string.Join("; ", lista.ToArray());
            return pontos;
        }

        private static int ContarOcorrencias(string texto, string trecho)
        {
            int total = 0, pos = 0;
            while (true)
            {
                int achou = texto.IndexOf(trecho, pos, StringComparison.Ordinal);
                if (achou < 0) return total;
                total++;
                pos = achou + trecho.Length;
            }
        }

        // Ordem das regras: remetente marcado vence; depois a rede; por fim
        // formulário pedindo senha força spam local mesmo com probabilidade baixa.
        public static void Aplicar(Mensagem mensagem, Estado estado)
        {
            string remetente = Normalizar(mensagem.RemetenteEmail);
            if (estado != null && estado.RemetentesSpam.Contains(remetente))
            {
                mensagem.Categoria = RedeNeuralClassificador.Classificar(mensagem, estado).Categoria;
                mensagem.ProbabilidadeSpam = 1.0;
                mensagem.PontosSpam = 100;
                mensagem.MotivosSpam = "remetente marcado por voce como spam";
                mensagem.SpamLocal = true;
                return;
            }
            if (estado != null && estado.RemetentesConfiaveis.Contains(remetente))
            {
                ResultadoRedeNeural confiavel = RedeNeuralClassificador.Classificar(mensagem, estado);
                mensagem.Categoria = confiavel.Categoria;
                mensagem.ConfiancaCategoria = confiavel.Confianca;
                mensagem.MotivosCategoria = confiavel.Motivos;
                mensagem.ProbabilidadeSpam = 0.0;
                mensagem.PontosSpam = 0;
                mensagem.MotivosSpam = "remetente marcado por voce como confiavel";
                mensagem.SpamLocal = false;
                return;
            }

            ResultadoRedeNeural resultado = RedeNeuralClassificador.Classificar(mensagem, estado);
            mensagem.Categoria = resultado.Categoria;
            mensagem.ConfiancaCategoria = resultado.Confianca;
            mensagem.MotivosCategoria = resultado.Motivos;
            mensagem.ProbabilidadeSpam = resultado.ProbabilidadeSpam;
            mensagem.PontosSpam = (int)Math.Round(resultado.ProbabilidadeSpam * 10);
            mensagem.MotivosSpam = resultado.Motivos +
                " (probabilidade de spam " +
                (resultado.ProbabilidadeSpam * 100).ToString("0") + "%)";
            // Formulário pedindo senha é perigo objetivo, mesmo se a rede hesitar.
            string html = Normalizar(mensagem.CorpoHtml);
            bool pedeSenha = html.Contains("<form") || html.Contains("type=\"password\"") ||
                             html.Contains("type='password'");
            mensagem.SpamLocal = resultado.ProbabilidadeSpam >= 0.62 || pedeSenha;
            if (pedeSenha && resultado.ProbabilidadeSpam < 0.62)
                mensagem.MotivosSpam += "; pede senha dentro do e-mail";
        }
    }
}
