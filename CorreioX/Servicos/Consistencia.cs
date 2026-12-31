// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: fonte única do que está visível: lista, contador, Recentes, conta e
// categoria usam exatamente o mesmo filtro.
// Entradas: Estado publicado e o filtro pedido (tipo, conta, chave).
// Saídas: mensagens visíveis deduplicadas e ordenadas, totais, não lidas e
// reparos contados.
// Invariantes: contador é o total visível do filtro; não lidas vão no
// detalhe, nunca escondidas no número principal.
// Limites: não baixa, não grava e não classifica: só lê o espelho publicado
// e repara inconsistência local conhecida.
// Falhas: duplicata pela mesma chave aparece uma vez; reparo devolve quantos
// ajustes fez para a tela decidir salvar.
//
// Fonte única de verdade para o que está visível: lista, contador,
// Recentes, conta e categoria usam EXATAMENTE o mesmo filtro.
// Até a 0.2.1 o contador contava só não lidas (sem dizer), a enviada
// local morava numa pasta sem item na tela e aparecia só na categoria:
// a tela dizia 0 com mensagem dentro. Aqui contador = total visível
// do filtro, e não lidas vai no detalhe.
using System;
using System.Collections.Generic;
using System.Linq;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public static class Consistencia
    {
        public const string PastaEnviadosLocais = "Enviados locais";

        private static string ChaveMensagem(Mensagem m)
        {
            if (!string.IsNullOrEmpty(m.IdMensagem))
                return m.ContaId + "|mid|" + m.IdMensagem.Trim().Trim('<', '>').ToLowerInvariant();
            if (!string.IsNullOrEmpty(m.IdServidor))
                return m.ContaId + "|" + m.PastaServidor + "|uid|" + m.IdServidor;
            return m.ContaId + "|local|" + m.IdLocal;
        }

        /// <summary>Mensagens visíveis de um filtro, deduplicadas e ordenadas.</summary>
        public static List<Mensagem> Visiveis(Estado estado, string tipo,
            string contaId, string chave)
        {
            IEnumerable<Mensagem> consulta;
            switch (tipo)
            {
                case "categoria":
                    consulta = estado.Mensagens.Where(m => m.Categoria == chave && !m.SpamLocal);
                    break;
                case "spam":
                    consulta = estado.Mensagens.Where(m => m.SpamLocal);
                    break;
                case "favoritas":
                    consulta = estado.Mensagens.Where(m => m.Favorita);
                    break;
                case "recentes":
                    consulta = estado.Mensagens.Where(m => !m.SpamLocal);
                    break;
                case "conta":
                    consulta = estado.Mensagens.Where(m => m.ContaId == contaId &&
                        m.PastaServidor == "INBOX");
                    break;
                default: // pasta
                    consulta = estado.Mensagens.Where(m => m.ContaId == contaId &&
                        m.PastaServidor == chave);
                    break;
            }
            List<Mensagem> ordenadas = consulta
                .OrderByDescending(m => m.DataUtc).ToList();
            HashSet<string> vistos = new HashSet<string>();
            return ordenadas.Where(m => vistos.Add(ChaveMensagem(m))).ToList();
        }

        public static int TotalVisivel(Estado estado, string tipo, string contaId, string chave)
        {
            return Visiveis(estado, tipo, contaId, chave).Count;
        }

        public static int NaoLidasVisiveis(Estado estado, string tipo, string contaId, string chave)
        {
            return Visiveis(estado, tipo, contaId, chave).Count(m => !m.Lida);
        }

        // Reparo local contado: preenche vazios, garante pasta navegável da
        // enviada local e devolve quantos ajustes fez; quem chama decide salvar.
        /// <summary>
        /// Repara estado gravado por versões anteriores sem apagar conta,
        /// mensagem real nem rascunho: preenche conta/pasta/categoria
        /// vazias, garante a pasta de enviados locais e funde a cópia
        /// local de enviada com a cópia do servidor quando ela chega.
        /// Devolve quantos reparos fez.
        /// </summary>
        public static int Reparar(Estado estado)
        {
            int reparos = 0;
            estado.GarantirListas();
            // Duplicatas antigas da mesma caixa viram uma conta só,
            // sem perder mensagem/rascunho (0.2.6).
            reparos += IdentidadeConta.NormalizarDuplicadas(estado);
            string contaUnica = estado.Contas.Count == 1 ? estado.Contas[0].Id : null;
            foreach (Mensagem m in estado.Mensagens)
            {
                if (string.IsNullOrEmpty(m.ContaId) && contaUnica != null)
                { m.ContaId = contaUnica; reparos++; }
                if (string.IsNullOrEmpty(m.PastaServidor))
                { m.PastaServidor = "INBOX"; reparos++; }
                if (string.IsNullOrEmpty(m.Categoria) ||
                    Array.IndexOf(Classificador.Categorias, m.Categoria) < 0)
                { m.Categoria = "Gerais"; reparos++; }
                if (m.DataUtc == DateTime.MinValue)
                { m.DataUtc = DateTime.UtcNow; reparos++; }
                if (!m.CorpoBaixado && !string.IsNullOrEmpty(m.IdServidor) &&
                    string.IsNullOrEmpty(m.Previa))
                    m.Previa = "(corpo ainda nao baixado; sincronize para baixar)";
            }
            // Enviada local x cópia do servidor (mesma conta/assunto/
            // remetente em janela curta): fica a do servidor, com o
            // corpo/categoria da local se ela tiver mais informação.
            List<Mensagem> locais = estado.Mensagens
                .Where(m => m.PastaServidor == PastaEnviadosLocais &&
                            string.IsNullOrEmpty(m.IdServidor)).ToList();
            foreach (Mensagem local in locais)
            {
                Mensagem servidor = estado.Mensagens.FirstOrDefault(m =>
                    m != local && m.ContaId == local.ContaId &&
                    m.PastaServidor != PastaEnviadosLocais &&
                    !string.IsNullOrEmpty(m.IdServidor) &&
                    ((!string.IsNullOrEmpty(local.IdMensagem) &&
                      m.IdMensagem == local.IdMensagem) ||
                     (string.Equals(m.Assunto, local.Assunto, StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(m.RemetenteEmail, local.RemetenteEmail,
                          StringComparison.OrdinalIgnoreCase) &&
                      Math.Abs((m.DataUtc - local.DataUtc).TotalMinutes) <= 10)));
                if (servidor == null) continue;
                if (!servidor.CorpoBaixado && local.CorpoBaixado)
                {
                    servidor.CorpoTexto = local.CorpoTexto;
                    servidor.CorpoHtml = local.CorpoHtml;
                    servidor.Previa = local.Previa;
                    servidor.Anexos = local.Anexos;
                    servidor.CorpoBaixado = true;
                }
                if (local.Favorita) servidor.Favorita = true;
                FusaoEstado.RegistrarExclusao(estado.MensagensExcluidas,
                    FusaoEstado.ChaveMensagem(local), estado.Revisao + 1);
                FusaoEstado.RegistrarExclusao(estado.MensagensExcluidas,
                    local.IdLocal, estado.Revisao + 1);
                estado.Mensagens.Remove(local);
                reparos++;
            }
            // Pasta de enviados locais sempre navegável quando há enviada.
            foreach (Conta conta in estado.Contas)
            {
                bool temEnviadaLocal = estado.Mensagens.Any(m =>
                    m.ContaId == conta.Id && m.PastaServidor == PastaEnviadosLocais);
                bool temPasta = estado.Pastas.Any(p => p.ContaId == conta.Id &&
                    p.NomeServidor == PastaEnviadosLocais);
                if (temEnviadaLocal && !temPasta)
                {
                    estado.Pastas.Add(new Pasta
                    {
                        ContaId = conta.Id,
                        NomeServidor = PastaEnviadosLocais,
                        NomeExibicao = "Enviados (neste aparelho)",
                        SomenteLocal = true
                    });
                    reparos++;
                }
            }
            return reparos;
        }

        /// <summary>Resumo visível para conferir diagnóstico x tela.</summary>
        public static string ResumoVisivel(Estado estado, Conta conta)
        {
            int recentes = TotalVisivel(estado, "recentes", "", "");
            int caixa = conta == null ? 0 :
                TotalVisivel(estado, "conta", conta.Id, "INBOX");
            string sincronizou = conta == null ||
                conta.UltimaSincronizacaoUtc == DateTime.MinValue
                ? "nunca sincronizou"
                : "sincronizou " + conta.UltimaSincronizacaoUtc
                    .ToLocalTime().ToString("dd/MM HH:mm");
            int completas = conta == null ? 0 : estado.Mensagens.Count(m =>
                m.ContaId == conta.Id && m.CorpoBaixado);
            int pendentes = conta == null ? 0 : estado.Mensagens.Count(m =>
                m.ContaId == conta.Id && !m.CorpoBaixado &&
                !string.IsNullOrEmpty(m.IdServidor));
            return "visiveis em Recentes: " + recentes +
                   "; visiveis na caixa de entrada: " + caixa +
                   "; completas no espelho: " + completas +
                   "; pendentes de corpo: " + pendentes +
                   "; " + sincronizou;
        }
    }
}
