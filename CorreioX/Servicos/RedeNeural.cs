// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: rede neural local esparsa (MLP) do classificador: categorias e
// probabilidade de spam sem sair do Lumia.
// Entradas: assunto, remetente, prévia, corpo e sinais estruturais da
// mensagem; correções do usuário para treino online.
// Saídas: categoria, confiança, probabilidade de spam, motivos e pesos
// persistidos no estado cifrado.
// Invariantes: treino inicial é sintético e equilibrado no aparelho; prior
// de palavras-chave é pequeno e transparente.
// Limites: entrada com hashing tem colisão possível e o teste interno é
// otimista/limitado (sintético, gerado no aparelho): não prova acerto em
// caixa real e categoria/spam são só sugestão local, nunca proteção
// contra golpe; correção do usuário manda.
// Falhas: estado de rede inválido é reinicializado/retreinado; classificar
// nunca bloqueia baixar, gravar ou mostrar.
//
// Rede neural local de verdade: perceptron multicamada esparso.
// Entrada: 384 características (tokens/bigramas com hashing + sinais
// estruturais). Oculta: 48 neurônios tanh. Saída: 8 categorias (softmax)
// + 1 probabilidade de spam (sigmoide), apenas sugestão local. Treino inicial com
// dados sintéticos equilibrados gerados no aparelho; correções do usuário
// treinam online. Pesos ficam no estado cifrado local. Nada sai do Lumia.
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    [DataContract]
    public sealed class RedeNeuralEstado
    {
        [DataMember] public int Versao { get; set; }
        [DataMember] public int Entradas { get; set; }
        [DataMember] public int Ocultos { get; set; }
        [DataMember] public int Saidas { get; set; }
        [DataMember] public List<double> PesosEntradaOculta { get; set; }
        [DataMember] public List<double> ViesOculta { get; set; }
        [DataMember] public List<double> PesosOcultaSaida { get; set; }
        [DataMember] public List<double> ViesSaida { get; set; }
        [DataMember] public int CorrecoesAprendidas { get; set; }
        [DataMember] public DateTime TreinadaUtc { get; set; }

        public bool Valida(int entradas, int ocultos, int saidas)
        {
            return Versao == 1 && Entradas == entradas && Ocultos == ocultos &&
                   Saidas == saidas && PesosEntradaOculta != null &&
                   PesosEntradaOculta.Count == entradas * ocultos &&
                   ViesOculta != null && ViesOculta.Count == ocultos &&
                   PesosOcultaSaida != null && PesosOcultaSaida.Count == ocultos * saidas &&
                   ViesSaida != null && ViesSaida.Count == saidas;
        }
    }

    public sealed class ResultadoRedeNeural
    {
        public string Categoria = "Gerais";
        public double Confianca;
        public double ProbabilidadeSpam;
        public string Motivos = "";
        public double[] Probabilidades = new double[0];
    }

    public sealed class AvaliacaoRedeNeural
    {
        public int Total;
        public int AcertosCategoria;
        public int SpamVerdadeiroPositivo;
        public int SpamFalsoPositivo;
        public int SpamFalsoNegativo;
        public int SpamVerdadeiroNegativo;
        public double AcuraciaCategoria
        {
            get { return Total == 0 ? 0 : (double)AcertosCategoria / Total; }
        }
        public double PrecisaoSpam
        {
            get
            {
                int denominador = SpamVerdadeiroPositivo + SpamFalsoPositivo;
                return denominador == 0 ? 0 : (double)SpamVerdadeiroPositivo / denominador;
            }
        }
        public double RevocacaoSpam
        {
            get
            {
                int denominador = SpamVerdadeiroPositivo + SpamFalsoNegativo;
                return denominador == 0 ? 0 : (double)SpamVerdadeiroPositivo / denominador;
            }
        }
        public double F1Spam
        {
            get
            {
                double p = PrecisaoSpam, r = RevocacaoSpam;
                return p + r == 0 ? 0 : 2 * p * r / (p + r);
            }
        }
    }

    internal sealed class ExemploTreino
    {
        public Mensagem Mensagem;
        public int Categoria;
        public bool Spam;
    }

    internal sealed class Caracteristicas
    {
        public Dictionary<int, double> Valores = new Dictionary<int, double>();
        public Dictionary<int, string> Rotulos = new Dictionary<int, string>();
        public void Adicionar(int indice, double valor, string rotulo)
        {
            double atual;
            Valores.TryGetValue(indice, out atual);
            Valores[indice] = Math.Min(3.0, atual + valor);
            if (!Rotulos.ContainsKey(indice) && !string.IsNullOrEmpty(rotulo))
                Rotulos[indice] = rotulo;
        }
    }

    public static class RedeNeuralClassificador
    {
        public const int Entradas = 384;
        public const int Ocultos = 48;
        public const int Saidas = 9; // 8 categorias + spam
        private const int IndiceSpam = 8;
        private const int BaseEstrutural = 352;

        // Garante pesos válidos no Estado: rede ausente ou incompatível treina
        // do zero com sintéticos equilibrados, sem apagar aprendizado válido.
        public static RedeNeuralEstado GarantirTreinada(Estado estado)
        {
            if (estado.RedeNeural != null && estado.RedeNeural.Valida(Entradas, Ocultos, Saidas))
                return estado.RedeNeural;
            RedeNeuralEstado rede = Inicializar(20261231);
            List<ExemploTreino> treino = GerarSinteticos(20261231, 110, false);
            for (int epoca = 0; epoca < 11; epoca++)
            {
                double taxa = 0.10 / (1.0 + epoca * 0.18);
                Embaralhar(treino, 9000 + epoca);
                foreach (ExemploTreino exemplo in treino)
                    TreinarExemplo(rede, Extrair(exemplo.Mensagem), exemplo.Categoria,
                        exemplo.Spam, taxa);
            }
            rede.TreinadaUtc = DateTime.UtcNow;
            estado.RedeNeural = rede;
            return rede;
        }

        private static RedeNeuralEstado Inicializar(int semente)
        {
            Random aleatorio = new Random(semente);
            RedeNeuralEstado rede = new RedeNeuralEstado();
            rede.Versao = 1;
            rede.Entradas = Entradas;
            rede.Ocultos = Ocultos;
            rede.Saidas = Saidas;
            rede.PesosEntradaOculta = new List<double>(Entradas * Ocultos);
            double limite1 = Math.Sqrt(6.0 / (Entradas + Ocultos));
            for (int i = 0; i < Entradas * Ocultos; i++)
                rede.PesosEntradaOculta.Add((aleatorio.NextDouble() * 2 - 1) * limite1);
            rede.ViesOculta = new List<double>(Ocultos);
            for (int i = 0; i < Ocultos; i++) rede.ViesOculta.Add(0);
            rede.PesosOcultaSaida = new List<double>(Ocultos * Saidas);
            double limite2 = Math.Sqrt(6.0 / (Ocultos + Saidas));
            for (int i = 0; i < Ocultos * Saidas; i++)
                rede.PesosOcultaSaida.Add((aleatorio.NextDouble() * 2 - 1) * limite2);
            rede.ViesSaida = new List<double>(Saidas);
            for (int i = 0; i < Saidas; i++) rede.ViesSaida.Add(0);
            return rede;
        }

        // Classificação local com motivos: características esparsas, camada
        // oculta tanh, softmax de categorias e sigmoide de spam/perigosidade.
        public static ResultadoRedeNeural Classificar(Mensagem mensagem, Estado estado)
        {
            RedeNeuralEstado rede = GarantirTreinada(estado);
            Caracteristicas caracteristicas = Extrair(mensagem);
            double[] oculta;
            double[] logits = Propagar(rede, caracteristicas, out oculta);

            // Prior pequeno e transparente de palavras-chave: ajuda no início,
            // mas não substitui a rede; o peso cai conforme correções chegam.
            double prior = rede.CorrecoesAprendidas >= 30 ? 0.15 : 0.45;
            AplicarPrior(mensagem, logits, prior);

            double[] probabilidades = Softmax(logits, 8);
            int melhor = 0;
            for (int i = 1; i < 8; i++)
                if (probabilidades[i] > probabilidades[melhor]) melhor = i;

            ResultadoRedeNeural resultado = new ResultadoRedeNeural();
            resultado.Categoria = Classificador.Categorias[melhor];
            resultado.Confianca = probabilidades[melhor];
            resultado.Probabilidades = probabilidades;
            resultado.ProbabilidadeSpam = Sigmoide(logits[IndiceSpam]);
            resultado.Motivos = Motivos(rede, caracteristicas, oculta, melhor,
                resultado.ProbabilidadeSpam >= 0.5);
            return resultado;
        }

        public static void AprenderCategoria(Mensagem mensagem, string categoria, Estado estado)
        {
            int indice = Array.IndexOf(Classificador.Categorias, categoria);
            if (indice < 0) return;
            RedeNeuralEstado rede = GarantirTreinada(estado);
            Caracteristicas caracteristicas = Extrair(mensagem);
            for (int i = 0; i < 14; i++)
                TreinarExemplo(rede, caracteristicas, indice, mensagem.SpamLocal, 0.055);
            rede.CorrecoesAprendidas++;
            rede.TreinadaUtc = DateTime.UtcNow;
        }

        public static void AprenderSpam(Mensagem mensagem, bool spam, Estado estado)
        {
            RedeNeuralEstado rede = GarantirTreinada(estado);
            int categoria = Array.IndexOf(Classificador.Categorias, mensagem.Categoria);
            if (categoria < 0) categoria = 2;
            Caracteristicas caracteristicas = Extrair(mensagem);
            for (int i = 0; i < 14; i++)
                TreinarExemplo(rede, caracteristicas, categoria, spam, 0.055);
            rede.CorrecoesAprendidas++;
            rede.TreinadaUtc = DateTime.UtcNow;
        }

        // Avaliação só em sintético reservado, com semente diferente do treino:
        // mede o brinquedo, não promete acerto na caixa real da pessoa.
        public static AvaliacaoRedeNeural AvaliarSinteticoReservado()
        {
            Estado estado = new Estado();
            GarantirTreinada(estado);
            List<ExemploTreino> reservados = GerarSinteticos(777001, 45, true);
            AvaliacaoRedeNeural avaliacao = new AvaliacaoRedeNeural();
            foreach (ExemploTreino exemplo in reservados)
            {
                ResultadoRedeNeural r = Classificar(exemplo.Mensagem, estado);
                avaliacao.Total++;
                if (r.Categoria == Classificador.Categorias[exemplo.Categoria])
                    avaliacao.AcertosCategoria++;
                bool previstoSpam = r.ProbabilidadeSpam >= 0.5;
                if (previstoSpam && exemplo.Spam) avaliacao.SpamVerdadeiroPositivo++;
                else if (previstoSpam && !exemplo.Spam) avaliacao.SpamFalsoPositivo++;
                else if (!previstoSpam && exemplo.Spam) avaliacao.SpamFalsoNegativo++;
                else avaliacao.SpamVerdadeiroNegativo++;
            }
            return avaliacao;
        }

        private static double[] Propagar(RedeNeuralEstado rede, Caracteristicas c, out double[] oculta)
        {
            oculta = new double[Ocultos];
            for (int h = 0; h < Ocultos; h++)
            {
                double soma = rede.ViesOculta[h];
                foreach (KeyValuePair<int, double> par in c.Valores)
                    soma += par.Value * rede.PesosEntradaOculta[par.Key * Ocultos + h];
                oculta[h] = Math.Tanh(soma);
            }
            double[] logits = new double[Saidas];
            for (int s = 0; s < Saidas; s++)
            {
                double soma = rede.ViesSaida[s];
                for (int h = 0; h < Ocultos; h++)
                    soma += oculta[h] * rede.PesosOcultaSaida[h * Saidas + s];
                logits[s] = soma;
            }
            return logits;
        }

        private static void TreinarExemplo(RedeNeuralEstado rede, Caracteristicas c,
            int categoria, bool spam, double taxa)
        {
            double[] oculta;
            double[] logits = Propagar(rede, c, out oculta);
            double[] probabilidades = Softmax(logits, 8);
            double[] erroSaida = new double[Saidas];
            for (int s = 0; s < 8; s++)
                erroSaida[s] = probabilidades[s] - (s == categoria ? 1.0 : 0.0);
            erroSaida[IndiceSpam] = Sigmoide(logits[IndiceSpam]) - (spam ? 1.0 : 0.0);

            double[] erroOculta = new double[Ocultos];
            for (int h = 0; h < Ocultos; h++)
            {
                double soma = 0;
                for (int s = 0; s < Saidas; s++)
                    soma += erroSaida[s] * rede.PesosOcultaSaida[h * Saidas + s];
                erroOculta[h] = soma * (1.0 - oculta[h] * oculta[h]);
            }

            const double decaimento = 0.00008;
            for (int h = 0; h < Ocultos; h++)
            {
                for (int s = 0; s < Saidas; s++)
                {
                    int indice = h * Saidas + s;
                    rede.PesosOcultaSaida[indice] -= taxa *
                        (erroSaida[s] * oculta[h] + decaimento * rede.PesosOcultaSaida[indice]);
                }
                rede.ViesOculta[h] -= taxa * erroOculta[h];
            }
            for (int s = 0; s < Saidas; s++)
                rede.ViesSaida[s] -= taxa * erroSaida[s];

            foreach (KeyValuePair<int, double> par in c.Valores)
            {
                for (int h = 0; h < Ocultos; h++)
                {
                    int indice = par.Key * Ocultos + h;
                    rede.PesosEntradaOculta[indice] -= taxa *
                        (erroOculta[h] * par.Value + decaimento * rede.PesosEntradaOculta[indice]);
                }
            }
        }

        private static Caracteristicas Extrair(Mensagem m)
        {
            Caracteristicas c = new Caracteristicas();
            AdicionarTexto(c, m.Assunto, 2.2, "assunto");
            AdicionarTexto(c, m.Remetente, 1.2, "remetente");
            AdicionarTexto(c, m.Previa, 0.8, "previa");
            string corpo = m.CorpoTexto ?? "";
            if (corpo.Length > 6000) corpo = corpo.Substring(0, 6000);
            AdicionarTexto(c, corpo, 0.55, "corpo");

            string email = Classificador.Normalizar(m.RemetenteEmail);
            int arroba = email.LastIndexOf('@');
            if (arroba >= 0 && arroba < email.Length - 1)
            {
                string dominio = email.Substring(arroba + 1);
                AdicionarToken(c, "dominio:" + dominio, 1.6);
                string[] partes = dominio.Split('.');
                if (partes.Length > 0) AdicionarToken(c, "dominio-raiz:" + partes[0], 1.0);
            }

            string texto = Classificador.Normalizar(m.Assunto + " " + m.Previa + " " + corpo);
            string html = Classificador.Normalizar(m.CorpoHtml);
            string cabecalhos = Classificador.Normalizar(m.CabecalhosSeguranca);
            Estrutural(c, 0, Contar(texto, "http://") + Contar(texto, "https://"), "links");
            Estrutural(c, 1, Contar(m.Assunto ?? "", "!"), "exclamacoes no assunto");
            Estrutural(c, 2, ProporcaoMaiusculas(m.Assunto), "assunto em maiusculas");
            Estrutural(c, 3, m.TemAnexo || (m.Anexos != null && m.Anexos.Count > 0) ? 1 : 0, "tem anexo");
            Estrutural(c, 4, cabecalhos.Contains("list-unsubscribe") ? 1 : 0, "lista com descadastro");
            Estrutural(c, 5, cabecalhos.Contains("spf=fail") || cabecalhos.Contains("dkim=fail") ||
                              cabecalhos.Contains("dmarc=fail") ? 1 : 0, "autenticacao do remetente falhou");
            Estrutural(c, 6, cabecalhos.Contains("spf=pass") || cabecalhos.Contains("dkim=pass") ||
                              cabecalhos.Contains("dmarc=pass") ? 1 : 0, "autenticacao do remetente passou");
            Estrutural(c, 7, html.Contains("<form") || html.Contains("type=\"password\"") ||
                              html.Contains("type='password'") ? 1 : 0, "pede senha no HTML");
            string responder = Classificador.Normalizar(m.ResponderPara);
            Estrutural(c, 8, responder.Length > 0 && email.Length > 0 &&
                              responder.IndexOf(email, StringComparison.Ordinal) < 0 ? 1 : 0,
                "responder-para diferente do remetente");
            Estrutural(c, 9, texto.Contains("r$") || texto.Contains("reais") ? 1 : 0, "menciona dinheiro");
            Estrutural(c, 10, texto.Contains("urgente") || texto.Contains("imediatamente") ? 1 : 0, "tom de urgencia");
            Estrutural(c, 11, (m.Assunto ?? "").Length > 90 ? 1 : 0, "assunto muito longo");
            return c;
        }

        private static void Estrutural(Caracteristicas c, int deslocamento, double valor, string rotulo)
        {
            if (valor <= 0) return;
            c.Adicionar(BaseEstrutural + deslocamento, Math.Min(2.0, valor), rotulo);
        }

        private static void AdicionarTexto(Caracteristicas c, string texto, double peso, string origem)
        {
            List<string> tokens = Tokenizar(texto);
            HashSet<string> vistos = new HashSet<string>();
            for (int i = 0; i < tokens.Count; i++)
            {
                string token = tokens[i];
                if (vistos.Add(origem + ":" + token))
                    AdicionarToken(c, origem + ":" + token, peso);
                if (i + 1 < tokens.Count)
                {
                    string bigrama = token + " " + tokens[i + 1];
                    if (vistos.Add(origem + ":" + bigrama))
                        AdicionarToken(c, origem + ":" + bigrama, peso * 1.25);
                }
                if (vistos.Count > 220) break;
            }
        }

        private static void AdicionarToken(Caracteristicas c, string token, double peso)
        {
            int indice = (int)(Hash(token) % (uint)BaseEstrutural);
            string rotulo = token;
            int doisPontos = token.IndexOf(':');
            if (doisPontos >= 0 && doisPontos < token.Length - 1)
                rotulo = token.Substring(doisPontos + 1);
            c.Adicionar(indice, peso, rotulo);
        }

        private static uint Hash(string texto)
        {
            uint hash = 2166136261u;
            foreach (char ch in texto)
            {
                hash ^= ch;
                hash *= 16777619u;
            }
            return hash;
        }

        private static List<string> Tokenizar(string texto)
        {
            List<string> tokens = new List<string>();
            string normalizado = Classificador.Normalizar(texto);
            StringBuilder atual = new StringBuilder();
            foreach (char ch in normalizado + " ")
            {
                if (char.IsLetterOrDigit(ch)) atual.Append(ch);
                else
                {
                    if (atual.Length >= 3) tokens.Add(atual.ToString());
                    atual.Length = 0;
                }
            }
            return tokens;
        }

        private static void AplicarPrior(Mensagem m, double[] logits, double peso)
        {
            string texto = Classificador.Normalizar(m.Assunto + " " + m.Previa + " " + m.CorpoTexto);
            foreach (KeyValuePair<string, string[]> par in Classificador.TermosPublicos())
            {
                int indice = Array.IndexOf(Classificador.Categorias, par.Key);
                if (indice < 0) continue;
                foreach (string termo in par.Value)
                    if (texto.Contains(Classificador.Normalizar(termo))) logits[indice] += peso;
            }
        }

        private static string Motivos(RedeNeuralEstado rede, Caracteristicas c, double[] oculta,
            int categoria, bool spam)
        {
            List<KeyValuePair<string, double>> contribuicoes =
                new List<KeyValuePair<string, double>>();
            foreach (KeyValuePair<int, double> par in c.Valores)
            {
                double soma = 0;
                for (int h = 0; h < Ocultos; h++)
                {
                    double derivada = 1.0 - oculta[h] * oculta[h];
                    soma += rede.PesosEntradaOculta[par.Key * Ocultos + h] * derivada *
                            rede.PesosOcultaSaida[h * Saidas + categoria];
                    if (spam)
                        soma += 0.7 * rede.PesosEntradaOculta[par.Key * Ocultos + h] * derivada *
                                rede.PesosOcultaSaida[h * Saidas + IndiceSpam];
                }
                double contribuicao = par.Value * soma;
                string rotulo;
                if (contribuicao > 0 && c.Rotulos.TryGetValue(par.Key, out rotulo))
                    contribuicoes.Add(new KeyValuePair<string, double>(rotulo, contribuicao));
            }
            contribuicoes.Sort((a, b) => b.Value.CompareTo(a.Value));
            List<string> nomes = new List<string>();
            foreach (KeyValuePair<string, double> par in contribuicoes)
            {
                if (!nomes.Contains(par.Key)) nomes.Add("\"" + par.Key + "\"");
                if (nomes.Count >= 4) break;
            }
            return nomes.Count == 0
                ? "rede neural local sem sinal dominante"
                : "rede neural local: " + string.Join(", ", nomes.ToArray());
        }

        private static double[] Softmax(double[] logits, int quantidade)
        {
            double maximo = double.MinValue;
            for (int i = 0; i < quantidade; i++) maximo = Math.Max(maximo, logits[i]);
            double soma = 0;
            double[] resultado = new double[quantidade];
            for (int i = 0; i < quantidade; i++)
            {
                resultado[i] = Math.Exp(logits[i] - maximo);
                soma += resultado[i];
            }
            for (int i = 0; i < quantidade; i++) resultado[i] /= soma;
            return resultado;
        }

        private static double Sigmoide(double valor)
        {
            if (valor >= 0)
            {
                double e = Math.Exp(-valor);
                return 1.0 / (1.0 + e);
            }
            double ex = Math.Exp(valor);
            return ex / (1.0 + ex);
        }

        private static int Contar(string texto, string trecho)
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

        private static double ProporcaoMaiusculas(string texto)
        {
            int letras = 0, maiusculas = 0;
            foreach (char ch in texto ?? "")
            {
                if (char.IsLetter(ch)) { letras++; if (char.IsUpper(ch)) maiusculas++; }
            }
            return letras < 10 ? 0 : (double)maiusculas / letras;
        }

        private static void Embaralhar(List<ExemploTreino> lista, int semente)
        {
            Random aleatorio = new Random(semente);
            for (int i = lista.Count - 1; i > 0; i--)
            {
                int j = aleatorio.Next(i + 1);
                ExemploTreino tmp = lista[i]; lista[i] = lista[j]; lista[j] = tmp;
            }
        }

        // ---------- dados sintéticos equilibrados ----------
        // Modelos escritos para treino; o conjunto reservado usa variantes e
        // semente diferentes. Métricas valem para este sintético, não para a
        // caixa real de ninguém.
        private static List<ExemploTreino> GerarSinteticos(int semente, int porCategoria, bool reservado)
        {
            Random aleatorio = new Random(semente);
            List<ExemploTreino> exemplos = new List<ExemploTreino>();
            string[][] assuntos =
            {
                new[] { "pedido confirmado", "sua compra foi aprovada", "recibo da compra", "nota fiscal do pedido", "confirmacao de compra" },
                new[] { "boleto com vencimento", "fatura disponivel", "pagamento pendente", "segunda via da conta", "cobranca do mes" },
                new[] { "reuniao de quinta", "resumo da semana", "documento compartilhado", "convite para conversar", "ata do encontro" },
                new[] { "aviso de manutencao", "comunicado importante", "lembrete de horario", "atualizacao do servico", "mudanca programada" },
                new[] { "alerta de seguranca", "novo acesso a conta", "senha alterada", "dispositivo desconhecido", "tentativa de login" },
                new[] { "codigo de verificacao", "confirme seu e-mail", "codigo de confirmacao", "ative sua conta", "verifique seu cadastro" },
                new[] { "saiu para entrega", "objeto postado", "rastreio atualizado", "entrega realizada", "pacote a caminho" },
                new[] { "promocao imperdivel", "desconto especial", "cupom de oferta", "frete gratis hoje", "ofertas da semana" }
            };
            string[][] corpos =
            {
                new[] { "obrigado pela compra. numero do pedido e valor total no recibo anexo.", "seu pedido foi confirmado e a nota fiscal esta disponivel." },
                new[] { "o boleto vence amanha. pague a fatura para evitar juros.", "ha um pagamento pendente e a segunda via esta disponivel." },
                new[] { "segue o documento para revisarmos juntos na reuniao.", "podemos conversar sobre o projeto e os proximos passos." },
                new[] { "havera manutencao programada e o servico ficara indisponivel por uma hora.", "lembrete: o horario de atendimento mudou nesta semana." },
                new[] { "detectamos um novo acesso. se nao foi voce, troque a senha.", "sua senha foi alterada. confira os dispositivos conectados." },
                new[] { "seu codigo de verificacao expira em dez minutos. nao compartilhe.", "confirme seu e-mail para ativar a conta." },
                new[] { "o objeto saiu para entrega e o rastreio foi atualizado.", "pacote postado, previsao de entrega em dois dias uteis." },
                new[] { "aproveite desconto e cupom com frete gratis por tempo limitado.", "oferta especial com precos reduzidos somente hoje." }
            };
            if (reservado)
            {
                assuntos = new[]
                {
                    new[] { "confirmamos sua aquisicao", "comprovante da sua compra", "seu item foi faturado" },
                    new[] { "sua conta vence em breve", "valor em aberto", "lembrete de cobranca" },
                    new[] { "podemos falar amanha", "segue a pauta", "anotacoes do encontro" },
                    new[] { "interrupcao programada", "comunicado aos usuarios", "novo horario de funcionamento" },
                    new[] { "acesso nao reconhecido", "proteja sua conta", "atividade suspeita detectada" },
                    new[] { "digite o codigo recebido", "valide seu cadastro", "confirme para continuar" },
                    new[] { "sua encomenda esta a caminho", "atualizacao do envio", "previsao de chegada" },
                    new[] { "precos baixos esta semana", "vantagem exclusiva para voce", "liquidacao relampago" }
                };
                corpos = new[]
                {
                    new[] { "agradecemos a preferencia; o comprovante segue anexo.", "a aquisicao foi faturada e o recibo esta disponivel." },
                    new[] { "existe valor em aberto com vencimento proximo; evite encargos.", "a cobranca do periodo ja pode ser paga." },
                    new[] { "segue a pauta para conversarmos e alinharmos os proximos passos.", "anotacoes da conversa para revisao da equipe." },
                    new[] { "o servico passara por manutencao e ficara indisponivel temporariamente.", "comunicamos mudanca no horario de atendimento." },
                    new[] { "houve acesso nao reconhecido; se nao foi voce, altere a senha.", "atividade suspeita: confira os dispositivos da conta." },
                    new[] { "digite o codigo recebido para validar o cadastro; ele expira logo.", "confirme o endereco para concluir a ativacao." },
                    new[] { "a encomenda esta a caminho e a previsao de chegada foi atualizada.", "o envio foi despachado; acompanhe pelo rastreio." },
                    new[] { "precos baixos e vantagem exclusiva por poucos dias.", "liquidacao com desconto e frete gratis para voce." }
                };
            }
            string[] remetentes =
            {
                "loja@comercio.example", "financeiro@empresa.example", "colega@trabalho.example",
                "avisos@servico.example", "seguranca@conta.example", "contas@servico.example",
                "rastreio@entrega.example", "ofertas@loja.example"
            };
            string[] complementos = reservado
                ? new[] { "detalhes no corpo da mensagem", "informacoes adicionais abaixo", "consulte o resumo", "obrigado pela atencao" }
                : new[] { "veja os detalhes", "segue informacao", "qualquer duvida responda", "atenciosamente" };

            for (int categoria = 0; categoria < 8; categoria++)
            {
                for (int i = 0; i < porCategoria; i++)
                {
                    Mensagem m = new Mensagem();
                    m.RemetenteEmail = remetentes[categoria];
                    m.Remetente = "Remetente " + categoria;
                    m.Assunto = assuntos[categoria][aleatorio.Next(assuntos[categoria].Length)] +
                                " " + (1000 + aleatorio.Next(9000));
                    m.CorpoTexto = corpos[categoria][aleatorio.Next(corpos[categoria].Length)] +
                                   " " + complementos[aleatorio.Next(complementos.Length)] + ".";
                    m.Previa = m.CorpoTexto;
                    m.TemAnexo = categoria == 0 && aleatorio.Next(3) == 0;
                    m.CabecalhosSeguranca = "Authentication-Results: spf=pass dkim=pass";
                    if (categoria == 7)
                        m.CabecalhosSeguranca += "\nList-Unsubscribe: <https://example.invalid/sair>";
                    exemplos.Add(new ExemploTreino { Mensagem = m, Categoria = categoria, Spam = false });
                }
            }

            string[] assuntosSpam =
            {
                "voce ganhou um premio urgente", "conta suspensa confirme seus dados",
                "dinheiro facil clique aqui", "credito aprovado sem consulta",
                "atualize seus dados do banco agora", "loteria premio milionario"
            };
            string[] corposSpam =
            {
                "clique aqui imediatamente e confirme seus dados para receber o premio.",
                "sua conta sera suspensa. informe senha e dados do banco agora.",
                "ganhe dinheiro facil trabalhando de casa, deposito garantido.",
                "emprestimo aprovado, pague a taxa antecipada para liberar."
            };
            int spamTotal = porCategoria * 2;
            for (int i = 0; i < spamTotal; i++)
            {
                Mensagem m = new Mensagem();
                m.RemetenteEmail = "premio" + aleatorio.Next(999) + "@oferta-duvidosa.example";
                m.Remetente = "Premio Urgente";
                m.Assunto = assuntosSpam[aleatorio.Next(assuntosSpam.Length)] + "!!!";
                m.CorpoTexto = corposSpam[aleatorio.Next(corposSpam.Length)] +
                               " https://example.invalid/a https://example.invalid/b";
                m.Previa = m.CorpoTexto;
                m.CorpoHtml = "<form><input type=\"password\"></form>";
                m.CabecalhosSeguranca = "Authentication-Results: spf=fail dkim=fail";
                m.ResponderPara = "outro@endereco.example";
                exemplos.Add(new ExemploTreino { Mensagem = m, Categoria = 7, Spam = true });
            }
            Embaralhar(exemplos, semente + 17);
            return exemplos;
        }
    }
}
