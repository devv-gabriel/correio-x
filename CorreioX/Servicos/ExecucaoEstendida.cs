// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: pede ao Windows para não suspender o processo durante a
// sincronização ao trocar de app ou apagar a tela.
// Entradas: descrição da sessão e o ciclo da sincronização em andamento.
// Saídas: token de cancelamento limpo, estado Ativa e UltimoEvento legível
// para o diagnóstico.
// Invariantes: negado ou revogado não é erro da conta: para no checkpoint, o
// gravado/relido fica e o faltante retoma depois.
// Limites: ExtendedExecutionSession Reason=Unspecified (piso 14393); o
// Windows pode negar/revogar por bateria, memória ou política.
// Falhas: exceção ao pedir vira UltimoEvento e retorno falso; a
// sincronização segue em primeiro plano sem perder lote.
//
// Execução estendida da sincronização (0.2.7), pedido de Gabriel:
// "o app deve continuar com atividades em segundo plano quando está
// fazendo sincronização e também quando tiver aberto ou trocas entre
// app".
//
// Mecanismo oficial UWP desde 10240 (vale no piso 14393):
// ExtendedExecutionSession com Reason=Unspecified pede ao Windows para
// não suspender o processo ao trocar de app/apagar a tela enquanto a
// sincronização termina. Não exige capacidade restrita; a capacidade
// extendedExecutionUnconstrained é de outra API mais nova e não é
// declarada. O Windows pode negar ou revogar a qualquer momento
// (bateria, memória, política): nesse caso cancelamos limpo no próximo
// checkpoint de lote, o já gravado/relido fica, conta nunca some e os
// faltantes retomam na próxima sincronização/tarefa em segundo plano.
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.ExtendedExecution;

namespace CorreioX.Servicos
{
    public static class ExecucaoEstendida
    {
        private static ExtendedExecutionSession _sessao;
        private static CancellationTokenSource _cancelamento;

        public static bool Ativa { get; private set; }
        public static string UltimoEvento { get; private set; }

        public static CancellationToken Token
        {
            get
            {
                return _cancelamento == null
                    ? CancellationToken.None : _cancelamento.Token;
            }
        }

        /// <summary>
        /// Pede execução estendida para a sincronização atual. Devolve
        /// true se o Windows permitiu; false se negou (a sincronização
        /// continua em primeiro plano e retoma faltantes depois).
        /// </summary>
        public static async Task<bool> IniciarAsync(string descricao)
        {
            if (Ativa) return true;
            UltimoEvento = "";
            _cancelamento = new CancellationTokenSource();
            try
            {
                _sessao = new ExtendedExecutionSession();
                _sessao.Reason = ExtendedExecutionReason.Unspecified;
                _sessao.Description = descricao;
                _sessao.Revoked += AoRevogar;
                ExtendedExecutionResult resultado =
                    await _sessao.RequestExtensionAsync();
                if (resultado == ExtendedExecutionResult.Allowed)
                {
                    Ativa = true;
                    UltimoEvento = "Execucao estendida permitida pelo " +
                        "Windows: sincronizacao continua ao trocar de " +
                        "app ou apagar a tela.";
                    return true;
                }
                UltimoEvento = "O Windows negou execucao estendida " +
                    "nesta sincronizacao; ela continua com o app aberto " +
                    "e os faltantes retomam depois, sem perder conta " +
                    "nem lote ja gravado.";
                LimparSessao();
                return false;
            }
            catch (Exception excecao)
            {
                UltimoEvento = "Nao consegui pedir execucao estendida (" +
                    excecao.Message + "); sincronizacao continua com o " +
                    "app aberto e retoma faltantes depois.";
                LimparSessao();
                return false;
            }
        }

        private static void AoRevogar(object remetente,
            ExtendedExecutionRevokedEventArgs argumentos)
        {
            // Revogação não é erro da conta: parar limpo no checkpoint,
            // preservar confirmado e retomar faltantes depois.
            UltimoEvento = "O Windows revogou a execucao estendida (" +
                argumentos.Reason + ") durante a sincronizacao; lotes " +
                "ja gravados e relidos ficaram, conta preservada e os " +
                "faltantes retomam na proxima sincronizacao.";
            Ativa = false;
            try
            {
                if (_cancelamento != null) _cancelamento.Cancel();
            }
            catch (Exception) { }
        }

        // Encerrar libera a sessão e o token ao fim da sincronização; chamar
        // de novo sem sessão ativa é seguro e não cancela trabalho futuro.
        public static void Encerrar()
        {
            Ativa = false;
            LimparSessao();
            if (_cancelamento != null)
            {
                _cancelamento.Dispose();
                _cancelamento = null;
            }
        }

        private static void LimparSessao()
        {
            if (_sessao != null)
            {
                try { _sessao.Revoked -= AoRevogar; } catch (Exception) { }
                try { _sessao.Dispose(); } catch (Exception) { }
                _sessao = null;
            }
        }
    }
}
