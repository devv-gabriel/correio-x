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
            // Clona via Estado para não compartilhar objetos com a tela.
            Estado copia = FusaoEstado.Clonar(estado);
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
            Estado fonte = new Estado();
            fonte.Contas = Clonar(registro).Contas;
            fonte.ContasExcluidas = Clonar(registro).ContasExcluidas;
            fonte.Revisao = registro.Revisao;
            fonte.AtualizadoUtc = registro.AtualizadoUtc;
            FusaoEstado.MesclarEm(estado, fonte);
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
            RegistroContasEstado fundido = Mesclar(registro, Extrair(estado));
            return fundido.Contas.Count == registro.Contas.Count &&
                   estado.Contas.All(c => registro.Contas.Any(r =>
                       IdentidadeConta.MesmaCaixa(r, c))) &&
                   estado.ContasExcluidas.All(l =>
                       registro.ContasExcluidas.Any(r =>
                           r.Id == l.Id && r.Revisao >= l.Revisao));
        }
    }
}
