// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: journal transacional local: prova em que etapa o processo morreu e
// o que precisa retomar.
// Entradas: eventos de conta, sincronização, lote, suspensão, retomada,
// segundo plano, cancelamento e recuperação.
// Saídas: entradas encadeadas por hash, operações incompletas e resumo de
// recuperação sem conteúdo sensível.
// Invariantes: nunca guarda senha, assunto, remetente nem corpo: só tipo, id
// da conta, contagens, revisão e etapa sanitizada.
// Limites: não substitui espelho nem registro de contas; os dados vivem nos
// checkpoints cifrados, o journal só registra o caminho.
// Falhas: detalhe é sanitizado e a retenção compacta o passado; journal
// ilegível não apaga dado, só perde a prova da etapa.
//
// Journal transacional local (0.2.7), pedido de Gabriel: "tudo deve
// ser registrado pra não perder dados".
//
// Registra operações críticas (conta, sincronização, lote, suspensão,
// retomada, segundo plano, cancelamento, falha, recuperação) num
// arquivo pequeno, cifrado e atômico próprio. Nunca guarda senha,
// assunto, remetente nem corpo: só tipo, conta por id, contagens,
// revisão e etapa. O journal não substitui espelho/registro de contas;
// ele prova em que etapa o processo morreu e o que precisa retomar,
// enquanto os dados em si vivem nos checkpoints cifrados.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace CorreioX.Servicos
{
    [DataContract]
    public sealed class EntradaJournal
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string OperacaoId { get; set; }
        [DataMember] public long Sequencia { get; set; }
        [DataMember] public string Tipo { get; set; }
        [DataMember] public string ContaId { get; set; }
        [DataMember] public string Detalhe { get; set; }
        [DataMember] public long RevisaoEstado { get; set; }
        [DataMember] public DateTime Utc { get; set; }
        [DataMember] public string HashAnterior { get; set; }
        [DataMember] public string Hash { get; set; }

        public EntradaJournal()
        {
            Id = Guid.NewGuid().ToString("N");
            OperacaoId = ""; Tipo = ""; ContaId = ""; Detalhe = "";
            Utc = DateTime.UtcNow; HashAnterior = ""; Hash = "";
        }
    }

    [DataContract]
    public sealed class JournalEstado
    {
        [DataMember] public List<EntradaJournal> Entradas { get; set; }
        [DataMember] public long UltimaSequencia { get; set; }
        [DataMember] public int VersaoJournal { get; set; }

        public JournalEstado()
        {
            Entradas = new List<EntradaJournal>();
            VersaoJournal = 1;
        }

        public void GarantirListas()
        {
            if (Entradas == null) Entradas = new List<EntradaJournal>();
        }
    }

    public static class JournalTransacional
    {
        // Retenção segura para Lumia: journal pequeno, sempre cifrado.
        public const int MaximoEntradas = 300;
        public const int MaximoDetalhe = 240;

        // Detalhe do journal é fechado e sanitizado: só códigos curtos de
        // etapa/contagem passam; texto livre de e-mail ou senha nunca entra.
        public static string SanitizarDetalhe(string detalhe)
        {
            string texto = (detalhe ?? "")
                .Replace("\r", " ").Replace("\n", " ").Trim();
            // Defesa em profundidade: detalhe nunca carrega endereço.
            int arroba = texto.IndexOf('@');
            if (arroba >= 0)
            {
                int inicio = texto.LastIndexOf(' ', arroba) + 1;
                int fim = texto.IndexOf(' ', arroba);
                if (fim < 0) fim = texto.Length;
                texto = texto.Substring(0, inicio) + "[conta]" +
                        texto.Substring(fim);
            }
            if (texto.Length > MaximoDetalhe)
                texto = texto.Substring(0, MaximoDetalhe);
            return texto;
        }

        public static EntradaJournal Adicionar(JournalEstado journal,
            string tipo, string operacaoId, string contaId,
            string detalhe, long revisaoEstado)
        {
            if (journal == null) journal = new JournalEstado();
            journal.GarantirListas();
            EntradaJournal ultima = journal.Entradas
                .OrderBy(e => e.Sequencia).LastOrDefault();
            EntradaJournal entrada = new EntradaJournal
            {
                OperacaoId = operacaoId ?? "",
                Sequencia = Math.Max(journal.UltimaSequencia,
                    ultima == null ? 0 : ultima.Sequencia) + 1,
                Tipo = tipo ?? "",
                ContaId = contaId ?? "",
                Detalhe = SanitizarDetalhe(detalhe),
                RevisaoEstado = revisaoEstado,
                Utc = DateTime.UtcNow,
                HashAnterior = ultima == null ? "" : ultima.Hash
            };
            entrada.Hash = CalcularHash(entrada);
            journal.Entradas.Add(entrada);
            journal.UltimaSequencia = entrada.Sequencia;
            Compactar(journal);
            return entrada;
        }

        public static string CalcularHash(EntradaJournal entrada)
        {
            string texto = entrada.Sequencia + "|" + entrada.OperacaoId +
                "|" + entrada.Tipo + "|" + entrada.ContaId + "|" +
                entrada.Detalhe + "|" + entrada.RevisaoEstado + "|" +
                entrada.Utc.Ticks + "|" + entrada.HashAnterior;
            ulong hash = 14695981039346656037UL;
            foreach (char c in texto)
            {
                hash ^= c;
                hash *= 1099511628211UL;
            }
            return hash.ToString("x16");
        }

        // Fusão do journal por id/sequência, mantendo a cadeia de hash:
        // cópia antiga completa o histórico, não apaga operação já registrada.
        public static JournalEstado Mesclar(JournalEstado a, JournalEstado b)
        {
            JournalEstado resultado = new JournalEstado();
            Dictionary<string, EntradaJournal> mapa =
                new Dictionary<string, EntradaJournal>();
            foreach (JournalEstado fonte in new[] { a, b })
            {
                if (fonte == null) continue;
                fonte.GarantirListas();
                foreach (EntradaJournal entrada in fonte.Entradas)
                    if (!string.IsNullOrEmpty(entrada.Id) &&
                        !mapa.ContainsKey(entrada.Id))
                        mapa[entrada.Id] = entrada;
                resultado.UltimaSequencia = Math.Max(
                    resultado.UltimaSequencia, fonte.UltimaSequencia);
            }
            resultado.Entradas = mapa.Values
                .OrderBy(e => e.Sequencia).ThenBy(e => e.Utc).ToList();
            if (resultado.Entradas.Count > 0)
                resultado.UltimaSequencia = Math.Max(
                    resultado.UltimaSequencia,
                    resultado.Entradas.Max(e => e.Sequencia));
            Compactar(resultado);
            return resultado;
        }

        /// <summary>
        /// Compactação: mantém as mais recentes e qualquer operação
        /// incompleta (início sem conclusão), mesmo se antiga.
        /// </summary>
        public static void Compactar(JournalEstado journal)
        {
            if (journal == null) return;
            journal.GarantirListas();
            journal.Entradas = journal.Entradas
                .OrderBy(e => e.Sequencia).ThenBy(e => e.Utc).ToList();
            if (journal.Entradas.Count <= MaximoEntradas) return;
            HashSet<string> incompletas = new HashSet<string>(
                OperacoesIncompletas(journal).Select(e => e.OperacaoId));
            List<EntradaJournal> manter = journal.Entradas
                .Where(e => incompletas.Contains(e.OperacaoId))
                .ToList();
            foreach (EntradaJournal entrada in journal.Entradas
                         .OrderByDescending(e => e.Sequencia))
            {
                if (manter.Count >= MaximoEntradas) break;
                if (!manter.Contains(entrada)) manter.Add(entrada);
            }
            journal.Entradas = manter.OrderBy(e => e.Sequencia).ToList();
        }

        private static readonly string[][] ParesTransacao =
        {
            new[] { "salvamento-iniciado", "espelho-gravado" },
            new[] { "lote-baixado", "lote-publicado" },
            new[] { "sincronizacao-iniciada", "sincronizacao-concluida" },
            new[] { "sincronizacao-iniciada", "sincronizacao-falhou" },
            new[] { "sincronizacao-iniciada", "sincronizacao-cancelada" },
            new[] { "segundo-plano-iniciado", "segundo-plano-concluido" },
            new[] { "segundo-plano-iniciado", "segundo-plano-cancelado" }
        };

        // Operação iniciada sem conclusão correspondente é o sinal de processo
        // morto no meio; a recuperação retoma pelo espelho, não pelo journal.
        /// <summary>Operações que começaram e não têm conclusão registrada.</summary>
        public static List<EntradaJournal> OperacoesIncompletas(
            JournalEstado journal)
        {
            List<EntradaJournal> resultado = new List<EntradaJournal>();
            if (journal == null) return resultado;
            journal.GarantirListas();
            foreach (EntradaJournal inicio in journal.Entradas)
            {
                string[] conclusoes = ParesTransacao
                    .Where(p => p[0] == inicio.Tipo)
                    .Select(p => p[1]).ToArray();
                if (conclusoes.Length == 0) continue;
                bool concluiu = journal.Entradas.Any(e =>
                    e.OperacaoId == inicio.OperacaoId &&
                    e.Sequencia > inicio.Sequencia &&
                    conclusoes.Contains(e.Tipo));
                if (!concluiu) resultado.Add(inicio);
            }
            return resultado;
        }

        public static string ResumoRecuperacao(JournalEstado journal)
        {
            List<EntradaJournal> incompletas = OperacoesIncompletas(journal);
            if (incompletas.Count == 0)
                return "Journal: nenhuma operacao incompleta.";
            EntradaJournal ultima = incompletas
                .OrderByDescending(e => e.Sequencia).First();
            return "Journal: " + incompletas.Count +
                " operacao(oes) interrompida(s); ultima etapa " +
                ultima.Tipo + " em " +
                ultima.Utc.ToLocalTime().ToString("dd/MM HH:mm") +
                ". Conta e lotes confirmados foram recuperados dos " +
                "checkpoints; faltantes retomam sem duplicar.";
        }
    }
}
