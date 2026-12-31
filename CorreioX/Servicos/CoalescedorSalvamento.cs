// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: coalescência do salvamento de ciclo de vida (0.2.9): um
// salvamento em andamento por vez, pedidos concorrentes compartilham,
// estado sujo após o início gera no máximo um salvamento seguinte.
// Entradas: função de salvar (MainPage via App), pedidos de checkpoint
// (EnteredBackground/Suspending) e marcas de estado sujo (retomada,
// edição, recarga).
// Saídas: Task que completa quando um salvamento que cobre o pedido
// termina; exceção do salvamento sobe para quem pediu.
// Invariantes: EnteredBackground+Suspending do mesmo episódio geram um
// único salvamento; Suspending sozinho salva; salvamento antigo
// concluído nunca impede salvar estado novo; pedido durante o
// salvamento não se perde nem vira fila de salvamentos repetidos.
// Limites: não sabe o que é o estado nem grava nada por si; quem salva
// continua sendo Persistência/MainPage. Não substitui a trava do
// GravadorEstado contra sincronização/segundo plano concorrentes.
// Falhas: se salvar lançar, a versão não é dada como salva e o próximo
// pedido tenta de novo; ninguém fica preso numa Task velha.
//
// Origem: a 0.2.8 (de terceiros) guardava _salvamentoPendente sem nunca
// limpar: Suspending sem EnteredBackground não salvava, salvamento
// antigo concluído bloqueava estado novo e o evento de suspensão sumia.
// Aqui a coalescência é por versão do estado, testável sem WinRT.
using System;
using System.Threading.Tasks;

namespace CorreioX.Servicos
{
    /// <summary>
    /// Coalescedor de salvamento por versão. PedirSalvarAsync marca uma
    /// versão nova e espera um salvamento que a cubra; pedidos durante um
    /// salvamento colapsam num único salvamento seguinte.
    /// PedirCheckpointAsync (apagar a tela/trocar de app/suspender)
    /// compartilha o salvamento em andamento e, se o estado já foi salvo
    /// e nada sujou desde então, não salva de novo o mesmo estado.
    /// </summary>
    public sealed class CoalescedorSalvamento
    {
        private readonly Func<Task> _salvar;
        private readonly object _trava = new object();
        // Versão do estado: sobe a cada pedido explícito e a cada
        // MarcarSujo. Um salvamento cobre a versão vigente no seu início.
        private long _versaoEstado;
        private long _versaoSalva;
        private bool _jaSalvou;
        // Laço de salvamento em andamento; null quando ocioso. É limpo ao
        // terminar (sucesso ou falha): Task velha nunca bloqueia pedido novo.
        private Task _lacoAtual;
        // Contagem para diagnóstico/teste: salvamentos de verdade feitos.
        private int _salvamentosFeitos;

        public CoalescedorSalvamento(Func<Task> salvar)
        {
            if (salvar == null) throw new ArgumentNullException("salvar");
            _salvar = salvar;
        }

        public int SalvamentosFeitos
        {
            get { lock (_trava) return _salvamentosFeitos; }
        }

        /// <summary>Estado mudou fora de um pedido de salvamento (retomada,
        /// recarga, edição): o próximo checkpoint precisa salvar de novo.</summary>
        public void MarcarSujo()
        {
            lock (_trava) _versaoEstado++;
        }

        /// <summary>
        /// Pedido explícito: garante um salvamento que cubra o estado
        /// atual. Se já há salvamento em andamento, este pedido colapsa
        /// com os demais num único salvamento seguinte (o estado pode ter
        /// mudado depois do início do atual, então compartilhar só o
        /// atual não bastaria).
        /// </summary>
        public Task PedirSalvarAsync()
        {
            lock (_trava)
            {
                _versaoEstado++;
                return GarantirLaco();
            }
        }

        /// <summary>
        /// Checkpoint de ciclo de vida (EnteredBackground/Suspending).
        /// Se um salvamento já está em andamento, compartilha ele (e o
        /// salvamento seguinte, se algo sujou no meio). Se o estado já
        /// foi salvo e nada sujou desde então, é o mesmo episódio de
        /// apagar a tela: não gera segundo salvamento do mesmo estado.
        /// Sozinho (Suspending sem EnteredBackground, ou primeiro
        /// checkpoint), inicia o salvamento.
        /// </summary>
        public Task PedirCheckpointAsync()
        {
            lock (_trava)
            {
                if (_lacoAtual != null && !_lacoAtual.IsCompleted)
                    return _lacoAtual;
                if (_jaSalvou && _versaoSalva >= _versaoEstado)
                    return Task.FromResult(0);
                return GarantirLaco();
            }
        }

        // Chamado sob _trava. Devolve o laço que cobre a versão vigente.
        private Task GarantirLaco()
        {
            if (_lacoAtual != null && !_lacoAtual.IsCompleted)
                return _lacoAtual;
            Task laco = ExecutarLacoAsync();
            _lacoAtual = laco;
            return laco;
        }

        private async Task ExecutarLacoAsync()
        {
            try
            {
                while (true)
                {
                    long alvo;
                    lock (_trava)
                    {
                        if (_jaSalvou && _versaoSalva >= _versaoEstado)
                            return;
                        alvo = _versaoEstado;
                    }
                    await _salvar();
                    lock (_trava)
                    {
                        _salvamentosFeitos++;
                        _jaSalvou = true;
                        if (alvo > _versaoSalva) _versaoSalva = alvo;
                        // Se pedidos/sujeira chegaram durante este
                        // salvamento, o laço faz no máximo um salvamento
                        // seguinte cobrindo todos eles de uma vez; se
                        // nada chegou, termina e libera o próximo pedido.
                        if (_versaoSalva >= _versaoEstado)
                            return;
                    }
                }
            }
            finally
            {
                // Limpa sempre, inclusive em falha: salvamento antigo
                // (concluído ou falho) nunca impede salvar estado novo.
                lock (_trava)
                {
                    if (_lacoAtual != null && _lacoAtual.IsCompleted)
                        _lacoAtual = null;
                }
            }
        }
    }
}
