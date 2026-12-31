// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: registro durável e separado das contas e lápides, pequeno, cifrado
// e atômico próprio.
// Entradas: Estado completo para extrair e registros vindos de
// principal/reserva/temporários para fundir.
// Saídas: RegistroContasEstado clonado/fundido e aplicação dele de volta a
// um Estado, mesmo sem mensagens.
// Invariantes: conta recuperada do registro entra mesmo se o espelho grande
// estiver ilegível; lápide explícita continua vencendo cópia antiga.
// Limites: não guarda mensagem, rascunho nem senha; senha continua só no
// cofre e mensagens no espelho grande.
// Falhas: fusão usa as mesmas regras do espelho: duplicata da mesma caixa
// vira uma só e readição com revisão maior vive.
//
// Registro durável e separado das contas configuradas (0.2.7).
//
// Até a 0.2.6 a conta só existia dentro do espelho grande de mensagens.
// Se o Windows matasse o processo durante a sincronização e a abertura
// não conseguisse ler/decifrar nenhuma cópia desse espelho, a leitura
// devolvia um Estado vazio indistinguível de "nunca houve conta" e a
// tela publicava "nenhuma conta". Aqui contas e lápides de exclusão
// também moram num registro pequeno, cifrado e atômico próprio, gravado
// ANTES do espelho grande em todo salvamento: processo morto em qualquer
// ponto depois disso ainda encontra a conta na abertura, mesmo que o
// espelho de mensagens esteja ilegível. A senha continua só no cofre.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    [DataContract]
    public sealed class RegistroContasEstado
    {
        [DataMember] public List<Conta> Contas { get; set; }
        [DataMember] public List<ExclusaoRegistro> ContasExcluidas { get; set; }
        [DataMember] public long Revisao { get; set; }
        [DataMember] public DateTime AtualizadoUtc { get; set; }
        [DataMember] public int VersaoRegistro { get; set; }

        public RegistroContasEstado()
        {
            Contas = new List<Conta>();
            ContasExcluidas = new List<ExclusaoRegistro>();
            AtualizadoUtc = DateTime.UtcNow;
            VersaoRegistro = 1;
        }

        public void GarantirListas()
        {
            if (Contas == null) Contas = new List<Conta>();
            if (ContasExcluidas == null)
                ContasExcluidas = new List<ExclusaoRegistro>();
        }
    }

    public static class RegistroContas
    {
        // Extrai só contas e lápides, clonando para não compartilhar objeto
        // com a tela; revisão e atualização acompanham o registro.
        public static RegistroContasEstado Extrair(Estado estado)
        {
            RegistroContasEstado registro = new RegistroContasEstado();
            if (estado == null) return registro;
            estado.GarantirListas();
            // Só contas e lápides (acerto da 0.2.8, mantido): clonar
            // mensagens e rede neural aqui custava memória à toa no
            // Lumia de 1 GB a cada salvamento. O clone via Estado
            // continua, mas de um Estado só com contas/lápides.
            Estado copia = FusaoEstado.Clonar(new Estado
            {
                Contas = estado.Contas,
                ContasExcluidas = estado.ContasExcluidas,
                Revisao = estado.Revisao,
                AtualizadoUtc = estado.AtualizadoUtc
            });
            registro.Contas = copia.Contas;
            registro.ContasExcluidas = copia.ContasExcluidas;
            registro.Revisao = copia.Revisao;
            registro.AtualizadoUtc = copia.AtualizadoUtc;
            return registro;
        }

        public static RegistroContasEstado Clonar(RegistroContasEstado registro)
        {
            if (registro == null) return new RegistroContasEstado();
            Estado temporario = new Estado();
            registro.GarantirListas();
            temporario.Contas = registro.Contas;
            temporario.ContasExcluidas = registro.ContasExcluidas;
            temporario.Revisao = registro.Revisao;
            temporario.AtualizadoUtc = registro.AtualizadoUtc;
            RegistroContasEstado copia = Extrair(temporario);
            copia.Revisao = registro.Revisao;
            copia.AtualizadoUtc = registro.AtualizadoUtc;
            copia.VersaoRegistro = registro.VersaoRegistro <= 0
                ? 1 : registro.VersaoRegistro;
            return copia;
        }

        /// <summary>
        /// Funde registros sem descartar conta: lápides fundem primeiro e
        /// duplicatas da mesma caixa viram uma só, como no espelho grande.
        /// </summary>
        public static RegistroContasEstado Mesclar(
            RegistroContasEstado a, RegistroContasEstado b)
        {
            Estado estado = new Estado();
            MesclarEm(estado, a);
            MesclarEm(estado, b);
            RegistroContasEstado resultado = Extrair(estado);
            resultado.Revisao = Math.Max(
                a == null ? 0 : a.Revisao, b == null ? 0 : b.Revisao);
            DateTime atualizado = DateTime.MinValue;
            if (a != null && a.AtualizadoUtc > atualizado)
                atualizado = a.AtualizadoUtc;
            if (b != null && b.AtualizadoUtc > atualizado)
                atualizado = b.AtualizadoUtc;
            if (atualizado != DateTime.MinValue)
                resultado.AtualizadoUtc = atualizado;
            return resultado;
        }

        /// <summary>
        /// Aplica o registro a um Estado: conta recuperada do registro
        /// entra mesmo sem mensagens; lápide explícita continua vencendo
        /// cópia antiga, e readição com revisão maior continua viva.
        /// </summary>
        public static void MesclarEm(Estado estado, RegistroContasEstado registro)
        {
            if (estado == null || registro == null) return;
            registro.GarantirListas();
            // Um clone só (0.2.9): antes Clonar rodava duas vezes, uma
            // para contas e outra para lápides, no caminho de toda fusão.
            RegistroContasEstado copia = Clonar(registro);
            Estado fonte = new Estado();
            fonte.Contas = copia.Contas;
            fonte.ContasExcluidas = copia.ContasExcluidas;
            fonte.Revisao = registro.Revisao;
            fonte.AtualizadoUtc = registro.AtualizadoUtc;
            FusaoEstado.MesclarEm(estado, fonte);
        }

        /// <summary>
        /// Assinatura só do conteúdo que importa (contas e lápides, com
        /// revisão/atualização de cada entidade), ignorando revisão e
        /// relógio do registro como um todo. A Persistência usa isto
        /// para não regravar o registro a cada lote quando nenhuma
        /// conta/lápide mudou (0.2.9): lote de mensagens não toca conta.
        /// Não é prova criptográfica; é detecção barata de mudança.
        /// </summary>
        public static string AssinaturaConteudo(RegistroContasEstado registro)
        {
            if (registro == null) return "";
            registro.GarantirListas();
            System.Text.StringBuilder texto = new System.Text.StringBuilder();
            foreach (Conta conta in registro.Contas
                         .OrderBy(c => c.Id, StringComparer.Ordinal))
            {
                texto.Append(conta.Id).Append('|')
                    .Append(conta.Email).Append('|')
                    .Append(conta.Usuario).Append('|')
                    .Append(conta.ServidorRecebimento).Append('|')
                    .Append(conta.PortaRecebimento).Append('|')
                    .Append(conta.ProtocoloRecebimento).Append('|')
                    .Append(conta.ServidorEnvio).Append('|')
                    .Append(conta.PortaEnvio).Append('|')
                    .Append(conta.Nome).Append('|')
                    .Append(conta.Provedor).Append('|')
                    .Append(conta.TlsImplicitoRecebimento).Append('|')
                    .Append(conta.TlsImplicitoEnvio).Append('|')
                    .Append(conta.ChaveCanonica).Append('|')
                    .Append(conta.Revisao).Append('|')
                    .Append(conta.AtualizadoUtc.Ticks).Append('|')
                    .Append(conta.UltimaSincronizacaoUtc.Ticks).Append('|')
                    .Append(conta.UltimoErro).Append(';');
            }
            foreach (ExclusaoRegistro lapide in registro.ContasExcluidas
                         .OrderBy(l => l.Id, StringComparer.Ordinal))
            {
                texto.Append("x|").Append(lapide.Id).Append('|')
                    .Append(lapide.Revisao).Append(';');
            }
            ulong hash = 14695981039346656037UL;
            string conteudo = texto.ToString();
            foreach (char c in conteudo)
            {
                hash ^= c;
                hash *= 1099511628211UL;
            }
            return conteudo.Length + ":" + hash.ToString("x16");
        }

        // Conferência de cobertura: o registro relido precisa conter toda conta
        // e lápide do Estado, senão o salvamento não pode ser dado como completo.
        public static bool ContemTodas(RegistroContasEstado registro, Estado estado)
        {
            if (estado == null) return true;
            estado.GarantirListas();
            if (registro == null)
                return estado.Contas.Count == 0 &&
                       estado.ContasExcluidas.Count == 0;
            // Conferência direta (0.2.9), sem fundir/clonar tudo de novo:
            // toda conta do estado tem a mesma caixa no registro e toda
            // lápide está coberta com revisão maior ou igual.
            registro.GarantirListas();
            return estado.Contas.All(c => registro.Contas.Any(r =>
                       IdentidadeConta.MesmaCaixa(r, c))) &&
                   estado.ContasExcluidas.All(l =>
                       registro.ContasExcluidas.Any(r =>
                           r.Id == l.Id && r.Revisao >= l.Revisao));
        }
    }
}
