// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: ordem obrigatória do lote: baixar completo, gravar cifrado, reler,
// conferir e só então publicar.
// Entradas: lote baixado da rede, Estado candidato/publicado e funções de
// gravar/reler fornecidas pela sincronização.
// Saídas: resultado da confirmação com novas/existentes e Estado publicado a
// partir do relido conferido.
// Invariantes: lote não confirmado não entra na tela, não avança cursor e
// volta como faltante sem duplicar.
// Limites: limites de lote, anexo, corpo e espelho protegem o Lumia de 1 GB;
// retomada é por presença completa, não por cursor.
// Falhas: falha em qualquer etapa mantém o último estado válido publicado e
// sobe exceção com a etapa que falhou.
//
// Ordem obrigatória da sincronização (0.2.4), pedida por Gabriel:
//   1. baixar as mensagens completas do servidor;
//   2. gravar tudo no espelho local criptografado;
//   3. reler o espelho gravado e conferir;
//   4. só então publicar na tela, nos contadores, nas categorias e
//      em Recentes, a partir do estado relido.
// Até a 0.2.3 a sincronização baixava só cabeçalhos, mutava o estado
// da tela antes de gravar e avançava o MaiorUid mesmo sem corpo e
// mesmo se a gravação falhasse: a próxima sincronização pulava o que
// nunca tinha baixado de verdade. Aqui lote não confirmado não entra
// no estado publicado, não avança cursor e volta como faltante na
// próxima sincronização, sem duplicar.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    /// <summary>Limites de memória/armazenamento do Lumia 532 (1 GB).</summary>
    public static class LimitesSincronizacao
    {
        // Mensagens completas por lote confirmado (gravar+reler por
        // lote). Lote adaptativo (0.2.9): antes eram 5 (2 em segundo
        // plano) e cada lote regravava/relia o espelho inteiro, com
        // journal/registro/fusões/clones — o gargalo no Lumia. Agora o
        // teto de quantidade sobe e quem manda é bytes/tempo: mensagem
        // pequena agrupa mais, mensagem grande confirma cedo. Lote
        // maior não publica nada antes da hora: processo morto no meio
        // só faz baixar de novo o que não confirmou, sem duplicar
        // (retomada por presença completa, como sempre).
        public const int MensagensPorLote = 15;
        public const int MensagensPorLoteSegundoPlano = 5;
        // Orçamento aproximado de bytes do servidor por lote (teto duro).
        public const long BytesPorLote = 8L * 1024 * 1024;
        // A partir daqui, lote com algumas mensagens já confirma: não
        // vale segurar megabytes em memória só para encher quantidade.
        public const long BytesSuavesPorLote = 2L * 1024 * 1024;
        public const int MensagensMinimasBytesSuaves = 5;
        // Tempo máximo segurando lote baixado sem confirmar: em segundo
        // plano o Windows pode encerrar a tarefa; confirmar cedo protege
        // o já baixado sem voltar ao lote de 2.
        public const int SegundosPorLote = 20;
        public const int SegundosPorLoteSegundoPlano = 8;

        /// <summary>
        /// Decide confirmar o lote agora: quantidade máxima, teto duro de
        /// bytes, bytes suaves com quantidade mínima, ou tempo esgotado
        /// com algo baixado. Puro e testável; a rede só informa números.
        /// </summary>
        public static bool DeveConfirmarLote(bool segundoPlano,
            int quantidade, long bytes, double segundosDecorridos)
        {
            if (quantidade <= 0) return false;
            int maximo = segundoPlano
                ? MensagensPorLoteSegundoPlano : MensagensPorLote;
            if (quantidade >= maximo) return true;
            if (bytes >= BytesPorLote) return true;
            if (quantidade >= MensagensMinimasBytesSuaves &&
                bytes >= BytesSuavesPorLote) return true;
            double limiteSegundos = segundoPlano
                ? SegundosPorLoteSegundoPlano : SegundosPorLote;
            return segundosDecorridos >= limiteSegundos;
        }
        // Acima disto o IMAP baixa cabeçalho + partes de texto e deixa
        // anexos como metadados para baixar sob demanda.
        public const long MensagemCompletaImap = 10L * 1024 * 1024;
        // POP3 não tem parte seletiva: RETR completo até este teto.
        public const long MensagemCompletaPop3 = 16L * 1024 * 1024;
        // Anexo guardado no espelho: por anexo e por mensagem.
        public const long AnexoLocal = 5L * 1024 * 1024;
        public const long AnexosLocaisPorMensagem = 5L * 1024 * 1024;
        // Anexo sob demanda (toque do usuário), sem guardar acima disto.
        public const long AnexoSobDemanda = 10L * 1024 * 1024;
        // Teto estimado do espelho local; ao atingir, para e avisa em
        // vez de apagar mensagem antiga em silêncio.
        public const long EspelhoLocal = 128L * 1024 * 1024;
        // Corpo texto/HTML guardado por mensagem (caracteres).
        public const int CaracteresCorpo = 4 * 1024 * 1024;

        // Escopo por pasta: entrada tem prioridade e segundo plano baixa menos,
        // respeitando o teto configurado e o limite curto da tarefa do Windows.
        public static int EscopoPasta(bool caixaEntrada, bool segundoPlano,
            int tetoConfigurado)
        {
            return (int)Math.Min(int.MaxValue,
                EscopoPasta(caixaEntrada, segundoPlano, tetoConfigurado,
                    20, false));
        }

        // 0.3.0: máximo do provedor devolve sentinela longa; quem chama
        // limita pelo total real da pasta. Segundo plano continua leve
        // (20 por execução) e retoma o máximo nas próximas execuções.
        public static long EscopoPasta(bool caixaEntrada, bool segundoPlano,
            int tetoConfigurado, int tetoSecundarias, bool maximoProvedor)
        {
            if (segundoPlano) return 20;
            if (maximoProvedor) return long.MaxValue;
            int teto = Math.Max(10, Math.Min(100000, tetoConfigurado));
            int secundarias = Math.Max(10, Math.Min(100000, tetoSecundarias));
            return caixaEntrada ? teto : secundarias;
        }

        public static long LimiteEspelho(bool maximoProvedor,
            long estimativaAtual, long espacoLivre)
        {
            if (!maximoProvedor) return EspelhoLocal;
            if (espacoLivre <= 0) return 2L * 1024 * 1024 * 1024;
            // Reserva 25% do livre para sistema/outros apps e para a
            // troca atômica principal+reserva não nascer sem espaço.
            return Math.Max(EspelhoLocal,
                estimativaAtual + espacoLivre * 3 / 4);
        }
    }

    /// <summary>Lote baixado, ainda não publicado na tela.</summary>
    public sealed class LoteSincronizacao
    {
        public string ContaId = "";
        public Pasta Pasta;
        public List<Mensagem> Mensagens = new List<Mensagem>();
        // Verdadeiro no lote final da pasta (pode vir sem mensagens,
        // só para publicar metadados/conferência da pasta).
        public bool ConferenciaPasta;
    }

    public sealed class ResultadoConfirmacaoLote
    {
        public int Novas;
        public int JaExistentes;
        public int Gravadas;
        public int Relidas;
        public int VisiveisRecentes;
    }

    /// <summary>O que fazer depois da falha de uma mensagem.</summary>
    public enum DecisaoAposFalha
    {
        // Falha da mensagem, sessão íntegra: registra e segue para a próxima.
        ContinuarProxima,
        // Sessão caiu/dessincronizou: reconecta, reseleciona a pasta e
        // tenta a mesma mensagem uma vez.
        ReconectarERetentar,
        // Sessão caiu de novo na mesma mensagem (ou literal grande demais
        // para ler): reconecta e segue para as seguintes, sem ficar
        // preso na mesma mensagem nem parar a pasta em silêncio.
        ReconectarEContinuar,
        // Reconexões esgotadas: para explícito, com pendentes no
        // diagnóstico; a próxima sincronização retoma por presença.
        PararExplicito
    }

    public static class OrdemSincronizacao
    {
        // Reconexões por pasta antes de parar explícito.
        public const int ReconexoesPorPasta = 3;

        /// <summary>
        /// Mais recentes primeiro: uma mensagem antiga problemática no
        /// fim do escopo não pode segurar as novas atrás dela. Até a
        /// 0.2.4 a ordem era da mais antiga para a mais nova e uma
        /// falha de leitura na terceira encerrava a pasta inteira.
        /// </summary>
        public static List<ItemEscopoImap> OrdenarParaDownload(
            IEnumerable<ItemEscopoImap> itens)
        {
            List<ItemEscopoImap> ordenados =
                new List<ItemEscopoImap>(itens);
            ordenados.Sort((a, b) => b.Uid.CompareTo(a.Uid));
            return ordenados;
        }

        // Decisão após falha por mensagem: sessão íntegra segue; sessão caída
        // reconecta uma vez; repetição na mesma mensagem não trava a pasta.
        public static DecisaoAposFalha DecidirAposFalha(ErroRede erro,
            int tentativasNaMensagem, int reconexoesNaPasta)
        {
            bool sessaoQuebrada = erro != null &&
                (erro.SessaoDessincronizada ||
                 erro.Etapa == "leitura" || erro.Etapa == "rede" ||
                 erro.Etapa == "envio");
            if (!sessaoQuebrada) return DecisaoAposFalha.ContinuarProxima;
            if (reconexoesNaPasta >= ReconexoesPorPasta)
                return DecisaoAposFalha.PararExplicito;
            // Literal grande demais não adianta retentar igual: pula
            // esta mensagem (pendente explícita) e segue nas outras.
            if (erro.Etapa == "tamanho")
                return DecisaoAposFalha.ReconectarEContinuar;
            return tentativasNaMensagem <= 1
                ? DecisaoAposFalha.ReconectarERetentar
                : DecisaoAposFalha.ReconectarEContinuar;
        }

        public static string Chave(Mensagem m)
        {
            return m.ContaId + "|" + m.PastaServidor + "|" + m.IdServidor;
        }

        /// <summary>
        /// IDs do escopo que ainda não estão completos no espelho.
        /// Retomada é por presença local completa, não por cursor:
        /// falha no meio volta aqui na próxima sincronização.
        /// </summary>
        public static List<string> Faltantes(IEnumerable<string> escopo,
            ISet<string> completasLocais)
        {
            List<string> faltantes = new List<string>();
            HashSet<string> vistos = new HashSet<string>();
            foreach (string id in escopo)
            {
                if (string.IsNullOrEmpty(id) || !vistos.Add(id)) continue;
                if (completasLocais == null || !completasLocais.Contains(id))
                    faltantes.Add(id);
            }
            return faltantes;
        }

        public static HashSet<string> CompletasLocais(Estado estado,
            string contaId, string pastaServidor)
        {
            HashSet<string> completas = new HashSet<string>();
            foreach (Mensagem m in estado.Mensagens)
            {
                if (m.ContaId == contaId && m.PastaServidor == pastaServidor &&
                    m.CorpoBaixado && !string.IsNullOrEmpty(m.IdServidor))
                    completas.Add(m.IdServidor);
            }
            return completas;
        }

        /// <summary>Estimativa barata do tamanho do espelho em memória.</summary>
        public static long EstimativaBytes(Estado estado)
        {
            long total = 0;
            foreach (Mensagem m in estado.Mensagens)
            {
                total += 1024;
                total += (m.CorpoTexto == null ? 0 : m.CorpoTexto.Length) * 2L;
                total += (m.CorpoHtml == null ? 0 : m.CorpoHtml.Length) * 2L;
                if (m.Anexos != null)
                    foreach (Anexo a in m.Anexos)
                        total += a.ConteudoBase64 == null
                            ? 256 : a.ConteudoBase64.Length + 256L;
            }
            if (estado.CacheImagens != null)
                foreach (ImagemCache imagem in estado.CacheImagens)
                    total += imagem.ConteudoBase64 == null
                        ? 256 : imagem.ConteudoBase64.Length + 256L;
            foreach (Rascunho r in estado.Rascunhos)
            {
                total += 1024 + (r.Corpo == null ? 0 : r.Corpo.Length) * 2L;
                if (r.Anexos != null)
                    foreach (Anexo a in r.Anexos)
                        total += a.ConteudoBase64 == null
                            ? 256 : a.ConteudoBase64.Length + 256L;
            }
            return total;
        }

        /// <summary>
        /// Funde o lote num estado candidato (nunca direto no publicado),
        /// preservando conta, favorita, categoria corrigida, spam local
        /// e leitura local. Devolve novas/já existentes.
        /// </summary>
        public static void MesclarLote(Estado candidato, LoteSincronizacao lote,
            out int novas, out int jaExistentes)
        {
            novas = 0; jaExistentes = 0;
            candidato.GarantirListas();
            // Isolamento: lote de uma caixa nunca carrega entidade de outra.
            if (lote.Pasta != null && lote.Pasta.ContaId != lote.ContaId)
                throw new InvalidOperationException(
                    "pasta de outra conta em lote isolado");
            foreach (Mensagem baixada in lote.Mensagens)
                if (baixada.ContaId != lote.ContaId)
                    throw new InvalidOperationException(
                        "mensagem de outra conta em lote isolado");
            if (lote.Pasta != null)
            {
                Pasta existentePasta = candidato.Pastas.FirstOrDefault(p =>
                    p.ContaId == lote.Pasta.ContaId &&
                    string.Equals(p.NomeServidor, lote.Pasta.NomeServidor,
                        StringComparison.OrdinalIgnoreCase));
                Pasta destino = existentePasta ?? lote.Pasta;
                if (existentePasta == null) candidato.Pastas.Add(destino);
                else
                {
                    destino.NomeExibicao = lote.Pasta.NomeExibicao;
                    destino.TotalServidor = lote.Pasta.TotalServidor;
                    if (destino.UidValidade == lote.Pasta.UidValidade)
                        destino.MaiorUid = Math.Max(destino.MaiorUid,
                            lote.Pasta.MaiorUid);
                    else
                    {
                        destino.UidValidade = lote.Pasta.UidValidade;
                        destino.MaiorUid = lote.Pasta.MaiorUid;
                    }
                    destino.EscopoConfigurado = lote.Pasta.EscopoConfigurado;
                    destino.TotalEscopoServidor = lote.Pasta.TotalEscopoServidor;
                    destino.CompletasLocaisEscopo =
                        lote.Pasta.CompletasLocaisEscopo;
                    destino.PendentesEscopo = lote.Pasta.PendentesEscopo;
                    destino.UltimaConferenciaUtc =
                        lote.Pasta.UltimaConferenciaUtc;
                }
                destino.Revisao = candidato.Revisao + 1;
            }

            foreach (Mensagem baixada in lote.Mensagens)
            {
                Mensagem existente = candidato.Mensagens.FirstOrDefault(m =>
                    m.ContaId == baixada.ContaId &&
                    m.PastaServidor == baixada.PastaServidor &&
                    !string.IsNullOrEmpty(baixada.IdServidor) &&
                    m.IdServidor == baixada.IdServidor);
                if (existente == null)
                {
                    Classificador.Aplicar(baixada, candidato);
                    baixada.Revisao = candidato.Revisao + 1;
                    baixada.AtualizadoLocalUtc = DateTime.UtcNow;
                    candidato.Mensagens.Add(baixada);
                    novas++;
                }
                else
                {
                    jaExistentes++;
                    bool favorita = existente.Favorita;
                    bool spamLocal = existente.SpamLocal;
                    bool lidaLocal = existente.Lida;
                    string categoria = existente.Categoria;
                    bool corrigida = existente.CategoriaCorrigida;
                    string idLocal = existente.IdLocal;
                    List<Anexo> anexosAntigos = existente.Anexos;

                    existente.Remetente = baixada.Remetente;
                    existente.RemetenteEmail = baixada.RemetenteEmail;
                    existente.Destinatarios = baixada.Destinatarios;
                    existente.Assunto = baixada.Assunto;
                    existente.DataUtc = baixada.DataUtc;
                    existente.Previa = baixada.Previa;
                    existente.CorpoTexto = baixada.CorpoTexto;
                    existente.CorpoHtml = baixada.CorpoHtml;
                    existente.CorpoBaixado = baixada.CorpoBaixado;
                    existente.IdMensagem = string.IsNullOrEmpty(baixada.IdMensagem)
                        ? existente.IdMensagem : baixada.IdMensagem;
                    existente.ResponderPara = baixada.ResponderPara;
                    existente.CabecalhosSeguranca = baixada.CabecalhosSeguranca;
                    existente.TemAnexo = baixada.TemAnexo;
                    existente.TamanhoServidor = baixada.TamanhoServidor;
                    existente.Anexos = MesclarAnexos(anexosAntigos, baixada.Anexos);
                    existente.Favorita = favorita;
                    existente.SpamLocal = spamLocal;
                    existente.Lida = lidaLocal || baixada.Lida;
                    existente.IdLocal = idLocal;
                    if (corrigida)
                    {
                        existente.Categoria = categoria;
                        existente.CategoriaCorrigida = true;
                    }
                    else
                    {
                        Classificador.Aplicar(existente, candidato);
                    }
                    existente.Revisao = candidato.Revisao + 1;
                    existente.AtualizadoLocalUtc = DateTime.UtcNow;
                }
            }
            Consistencia.Reparar(candidato);
        }

        private static List<Anexo> MesclarAnexos(List<Anexo> antigos,
            List<Anexo> novos)
        {
            if (novos == null || novos.Count == 0)
                return antigos ?? new List<Anexo>();
            foreach (Anexo novo in novos)
            {
                if (!string.IsNullOrEmpty(novo.ConteudoBase64)) continue;
                if (antigos == null) continue;
                Anexo antigo = antigos.FirstOrDefault(a =>
                    !string.IsNullOrEmpty(a.ConteudoBase64) &&
                    ((!string.IsNullOrEmpty(novo.ParteServidor) &&
                      a.ParteServidor == novo.ParteServidor) ||
                     string.Equals(a.Nome, novo.Nome,
                         StringComparison.OrdinalIgnoreCase)));
                if (antigo != null) novo.ConteudoBase64 = antigo.ConteudoBase64;
            }
            return novos;
        }

        /// <summary>
        /// Confere no estado relido: conta presente, pasta presente e
        /// cada mensagem do lote presente e completa. Sem isso, o lote
        /// não pode ser publicado nem contado como sincronizado.
        /// </summary>
        public static string ConferirRelido(Estado relido, LoteSincronizacao lote)
        {
            if (relido == null) return "espelho relido veio vazio";
            relido.GarantirListas();
            if (!relido.Contas.Any(c => c.Id == lote.ContaId))
                return "conta ausente no espelho relido";
            if (lote.Pasta != null &&
                !relido.Pastas.Any(p => p.ContaId == lote.Pasta.ContaId &&
                    string.Equals(p.NomeServidor, lote.Pasta.NomeServidor,
                        StringComparison.OrdinalIgnoreCase)))
                return "pasta ausente no espelho relido";
            foreach (Mensagem baixada in lote.Mensagens)
            {
                Mensagem gravada = relido.Mensagens.FirstOrDefault(m =>
                    m.ContaId == baixada.ContaId &&
                    m.PastaServidor == baixada.PastaServidor &&
                    m.IdServidor == baixada.IdServidor);
                if (gravada == null)
                    return "mensagem " + baixada.IdServidor +
                           " ausente no espelho relido";
                if (!gravada.CorpoBaixado)
                    return "mensagem " + baixada.IdServidor +
                           " relida sem corpo completo";
                int anexosEsperados = baixada.Anexos == null
                    ? 0 : baixada.Anexos.Count;
                int anexosGravados = gravada.Anexos == null
                    ? 0 : gravada.Anexos.Count;
                if (anexosGravados < anexosEsperados)
                    return "metadados de anexo da mensagem " +
                           baixada.IdServidor + " nao conferem no espelho";
            }
            return "";
        }

        // Transação do lote nesta ordem, sem atalho: candidato, gravar cifrado,
        // reler, conferir presença/completude e só então publicar a fatia.
        /// <summary>
        /// Transação do lote: candidato -> gravar criptografado ->
        /// reler -> conferir -> publicar no estado da tela.
        /// Se qualquer etapa falhar, o estado publicado fica como
        /// estava (último estado válido) e a exceção sobe com a etapa.
        /// </summary>
        public static async Task<ResultadoConfirmacaoLote> ConfirmarAsync(
            Estado publicado, LoteSincronizacao lote,
            Func<Estado, Task> gravarCriptografado,
            Func<Task<Estado>> relerEspelho, long limiteEspelho = 0)
        {
            Estado candidato = await IsolamentoConta.ComEstadoAsync(() =>
            {
                Conta contaPublicada = publicado.Contas
                    .FirstOrDefault(c => c.Id == lote.ContaId);
                if (contaPublicada == null ||
                    IdentidadeConta.FoiExcluida(publicado, contaPublicada))
                    throw new ErroPersistencia("conta-ausente",
                        "correiox-estado.bin",
                        "a conta do lote nao esta mais configurada neste aparelho.",
                        "Nada foi publicado; abra Ajustes e confira a conta.", null);
                return FusaoEstado.Clonar(publicado);
            });
            int novas, jaExistentes;
            MesclarLote(candidato, lote, out novas, out jaExistentes);

            long estimativa = EstimativaBytes(candidato);
            long limite = limiteEspelho > 0 ? limiteEspelho
                : LimitesSincronizacao.EspelhoLocal;
            if (estimativa > limite)
                throw new ErroPersistencia("limite-espelho",
                    "correiox-estado.bin",
                    "o espelho local atingiu o limite seguro de " +
                    (limite / (1024 * 1024)) +
                    " MB neste aparelho; o lote baixado nao foi publicado " +
                    "e as pendentes retomam depois.",
                    "Libere espaco ou reduza o escopo em Ajustes e " +
                    "sincronize de novo. Conta e mensagens ja gravadas " +
                    "ficaram intactas; nada foi apagado em silencio.", null);

            await gravarCriptografado(candidato);
            Estado relido = await relerEspelho();
            string problema = ConferirRelido(relido, lote);
            if (!string.IsNullOrEmpty(problema))
                throw new ErroPersistencia("conferencia",
                    "correiox-estado.bin",
                    "gravei o espelho, mas a releitura nao confirmou: " +
                    problema + ".",
                    "O lote nao foi publicado na tela; toque em " +
                    "sincronizar de novo para retomar sem duplicar.", null);

            // Publicação por fatia: só agora, a partir do relido
            // conferido, e somente as entidades desta conta. As outras
            // caixas ficam intocadas mesmo se o espelho mudou no meio.
            await IsolamentoConta.ComEstadoAsync(() =>
            {
                IsolamentoConta.AplicarFatia(publicado, relido, lote.ContaId);
                Consistencia.Reparar(publicado);
            });
            return new ResultadoConfirmacaoLote
            {
                Novas = novas,
                JaExistentes = jaExistentes,
                Gravadas = lote.Mensagens.Count,
                Relidas = lote.Mensagens.Count,
                VisiveisRecentes =
                    Consistencia.TotalVisivel(publicado, "recentes", "", "")
            };
        }

        /// <summary>
        /// Grava e relê um candidato de metadados (marca de sincronizado,
        /// último erro, diagnóstico) e só então publica.
        /// </summary>
        public static async Task PublicarCandidatoAsync(Estado publicado,
            Estado candidato, Func<Estado, Task> gravarCriptografado,
            Func<Task<Estado>> relerEspelho, string contaId,
            DateTime sincronizacaoEsperada)
        {
            await gravarCriptografado(candidato);
            Estado relido = await relerEspelho();
            Conta conta = relido == null ? null :
                relido.Contas.FirstOrDefault(c => c.Id == contaId);
            if (conta == null)
                throw new ErroPersistencia("conferencia",
                    "correiox-estado.bin",
                    "conta ausente no espelho relido apos gravar.",
                    "Nada foi publicado; sincronize de novo.", null);
            if (sincronizacaoEsperada != DateTime.MinValue &&
                conta.UltimaSincronizacaoUtc < sincronizacaoEsperada)
                throw new ErroPersistencia("conferencia",
                    "correiox-estado.bin",
                    "marca de sincronizado nao confirmou na releitura.",
                    "Nada foi publicado; sincronize de novo.", null);
            await IsolamentoConta.ComEstadoAsync(() =>
            {
                IsolamentoConta.AplicarFatia(publicado, relido, contaId);
                Consistencia.Reparar(publicado);
            });
        }
    }
}
