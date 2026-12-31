// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: isolamento por caixa sobre o espelho único cifrado: trava, fatia e
// publicação por conta.
// Entradas: Estado publicado, conta e fatia candidata já
// gravada/relida/conferida.
// Saídas: fatia isolada da conta e publicação que não toca nas outras
// contas, objeto a objeto.
// Invariantes: a mesma caixa nunca sincroniza duas vezes ao mesmo tempo;
// fatia sem a conta nunca apaga a conta publicada.
// Limites: trava curta do estado só para clonar/fundir/publicar, nunca
// durante a rede; caixa lenta não bloqueia as outras.
// Falhas: fatia inválida ou de conta excluída lança exceção e nada é
// publicado; o estado anterior continua valendo.
//
// Isolamento por caixa/conta (0.2.6), pedido por Gabriel: "cada caixa
// também pode ter seu isolamento".
//
// O espelho continua único e criptografado (a fusão por entidade é
// segura e evita migração arriscada no Lumia), mas a operação é por
// conta:
//  - trava de sincronização por chave canônica: a mesma caixa nunca
//    sincroniza duas vezes ao mesmo tempo (manual x segundo plano),
//    e uma caixa travada/lenta não bloqueia as outras;
//  - trava curta do estado publicado só para clonar/fundir/publicar,
//    nunca durante a rede: suspensão, retomada e salvamento não
//    mutam as listas no meio de outra operação;
//  - publicação por fatia: lote/marca de uma conta só substitui as
//    entidades daquela conta no estado publicado; as outras contas
//    ficam intocadas, objeto a objeto;
//  - invariante conferida na publicação: fatia sem a conta nunca
//    apaga a conta publicada (só exclusão explícita confirmada, com
//    lápide, remove).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public static class IsolamentoConta
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim>
            TravasPorCaixa = new ConcurrentDictionary<string, SemaphoreSlim>();

        /// <summary>Trava curta do estado publicado em memória.</summary>
        public static readonly SemaphoreSlim TravaEstado = new SemaphoreSlim(1, 1);

        // Uma trava por chave canônica, criada sob demanda e reutilizada:
        // manual e segundo plano da mesma caixa esperam; caixas distintas não.
        public static SemaphoreSlim TravaDaCaixa(Conta conta)
        {
            string chave = IdentidadeConta.ChaveCanonica(conta);
            if (chave.Length == 0) chave = "id|" + (conta == null ? "" : conta.Id);
            return TravasPorCaixa.GetOrAdd(chave, k => new SemaphoreSlim(1, 1));
        }

        /// <summary>Roda trabalho curto sobre o estado publicado com exclusão mútua.</summary>
        public static async Task<T> ComEstadoAsync<T>(Func<T> trabalho)
        {
            await TravaEstado.WaitAsync();
            try { return trabalho(); }
            finally { TravaEstado.Release(); }
        }

        public static async Task ComEstadoAsync(Action trabalho)
        {
            await TravaEstado.WaitAsync();
            try { trabalho(); }
            finally { TravaEstado.Release(); }
        }

        /// <summary>
        /// Fatia isolada de uma conta: a conta e somente pastas,
        /// mensagens e rascunhos dela. Ajustes/classificador são do
        /// aparelho e vão junto só como referência de leitura.
        /// </summary>
        public static Estado ExtrairFatia(Estado estado, string contaId)
        {
            Estado clone = FusaoEstado.Clonar(estado);
            clone.Contas = clone.Contas.Where(c => c.Id == contaId).ToList();
            clone.Pastas = clone.Pastas.Where(p => p.ContaId == contaId).ToList();
            clone.Mensagens = clone.Mensagens
                .Where(m => m.ContaId == contaId).ToList();
            clone.Rascunhos = clone.Rascunhos
                .Where(r => r.ContaId == contaId).ToList();
            return clone;
        }

        /// <summary>
        /// Publica a fatia de uma conta no estado da tela sem tocar nas
        /// outras contas. Fatia sem a conta e recusada: conta publicada
        /// nunca some por lote, suspensão, falha ou recuperação.
        /// </summary>
        public static void AplicarFatia(Estado destino, Estado fatia,
            string contaId)
        {
            if (destino == null || fatia == null)
                throw new InvalidOperationException(
                    "fatia de conta vazia nao pode ser publicada");
            destino.GarantirListas();
            fatia.GarantirListas();
            Conta contaFatia = fatia.Contas.FirstOrDefault(c => c.Id == contaId);
            Conta contaDestino = destino.Contas.FirstOrDefault(c => c.Id == contaId);
            if (contaFatia == null)
                throw new InvalidOperationException(
                    "fatia sem a conta nao apaga a conta publicada");
            if (IdentidadeConta.FoiExcluida(destino, contaFatia) &&
                contaDestino == null)
                throw new InvalidOperationException(
                    "conta excluida explicitamente nao ressuscita por lote");

            // Outras contas: objetos preservados, sem clone nem troca.
            List<Conta> outrasContas = destino.Contas
                .Where(c => c.Id != contaId).ToList();
            List<Pasta> outrasPastas = destino.Pastas
                .Where(p => p.ContaId != contaId).ToList();
            List<Mensagem> outrasMensagens = destino.Mensagens
                .Where(m => m.ContaId != contaId).ToList();
            List<Rascunho> outrosRascunhos = destino.Rascunhos
                .Where(r => r.ContaId != contaId).ToList();

            // Dentro da fatia, funde com o que já estava publicado da
            // mesma conta: lote parcial não apaga mensagem/rascunho.
            Estado antes = ExtrairFatia(destino, contaId);
            Estado fundida = FusaoEstado.Mesclar(antes, fatia);
            IdentidadeConta.NormalizarDuplicadas(fundida);
            Conta contaFinal = fundida.Contas.FirstOrDefault(c => c.Id == contaId);
            if (contaFinal == null)
                throw new InvalidOperationException(
                    "fusao da fatia perdeu a conta; nada foi publicado");

            outrasContas.Add(contaFinal);
            destino.Contas = outrasContas.OrderBy(c => c.Email).ToList();
            destino.Pastas = outrasPastas.Concat(
                fundida.Pastas.Where(p => p.ContaId == contaId)).ToList();
            destino.Mensagens = outrasMensagens.Concat(
                fundida.Mensagens.Where(m => m.ContaId == contaId))
                .OrderByDescending(m => m.DataUtc).ToList();
            destino.Rascunhos = outrosRascunhos.Concat(
                fundida.Rascunhos.Where(r => r.ContaId == contaId))
                .OrderByDescending(r => r.AtualizadoUtc).ToList();
            destino.ContasExcluidas = FusaoEstado.MesclarLapidesPublico(
                destino.ContasExcluidas, fatia.ContasExcluidas);
            destino.MensagensExcluidas = FusaoEstado.MesclarLapidesPublico(
                destino.MensagensExcluidas, fatia.MensagensExcluidas);
            destino.RascunhosExcluidos = FusaoEstado.MesclarLapidesPublico(
                destino.RascunhosExcluidos, fatia.RascunhosExcluidos);
            if (fatia.Revisao > destino.Revisao) destino.Revisao = fatia.Revisao;
            if (fatia.AtualizadoUtc > destino.AtualizadoUtc)
                destino.AtualizadoUtc = fatia.AtualizadoUtc;
            if (!string.IsNullOrEmpty(fatia.DiagnosticoUltimaSincronizacao))
                destino.DiagnosticoUltimaSincronizacao =
                    fatia.DiagnosticoUltimaSincronizacao;
            destino.GarantirListas();
        }

        /// <summary>Invariante dura conferida antes/depois de publicar.</summary>
        public static bool ContaPresente(Estado estado, Conta conta)
        {
            if (estado == null || conta == null) return false;
            estado.GarantirListas();
            return estado.Contas.Any(c => IdentidadeConta.MesmaCaixa(c, conta));
        }
    }
}
