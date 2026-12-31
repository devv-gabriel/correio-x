// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: ponto de entrada UWP; liga ciclo de vida (lançamento, suspensão,
// retomada, segundo plano) à página principal.
// Entradas: eventos do Windows e os delegados que a MainPage registra
// (salvar, recarregar, registrar evento).
// Saídas: quadro de navegação com a MainPage; checkpoint ao suspender/entrar
// em segundo plano; tarefa de fundo delegada à Sincronização.
// Invariantes: suspender/trocar de app nunca apaga conta nem lote
// confirmado; voltar republica a partir do espelho relido.
// Coalescência (0.2.9): EnteredBackground+Suspending do mesmo episódio
// geram um único salvamento; Suspending sozinho salva e espera com
// prazo; estado sujo após o início gera no máximo um salvamento
// seguinte; salvamento antigo concluído nunca bloqueia estado novo.
// (A 0.2.8 guardava a Task pendente sem limpar e perdia o Suspending
// sem EnteredBackground; aqui quem decide é CoalescedorSalvamento.)
// Limites: não decide regra de correio: quem sabe salvar/sincronizar é
// MainPage/Sincronização/Persistência.
// Falhas: exceção no checkpoint é engolida para não travar a suspensão; o
// journal e a próxima abertura recuperam o estado.
//
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Background;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace CorreioX
{
    /// <summary>
    /// Entrada do CorreioX. Uma página principal com sobreposições
    /// (leitura, composição, conta, ajustes), como nos apps do Windows Phone.
    /// </summary>
    public sealed partial class App : Application
    {
        /// <summary>A página principal registra aqui como salvar o estado.</summary>
        public static Func<Task> SalvarEstadoPedido;
        /// <summary>A página principal recarrega o espelho ao voltar do segundo plano.</summary>
        public static Func<Task> RecarregarEstadoPedido;
        public static Func<string, Task> RegistrarEventoPedido;

        // Coalescedor do checkpoint de ciclo de vida. A função de salvar
        // é o delegado da MainPage no momento do salvamento (ela captura
        // o rascunho da tela antes de gravar).
        private static readonly CorreioX.Servicos.CoalescedorSalvamento
            Coalescedor = new CorreioX.Servicos.CoalescedorSalvamento(
                async () =>
                {
                    if (SalvarEstadoPedido != null)
                        await SalvarEstadoPedido();
                });

        /// <summary>Estado mudou (retomada/recarga/edição): o próximo
        /// checkpoint precisa salvar de novo, mesmo já tendo salvo.</summary>
        public static void MarcarEstadoSujo()
        {
            Coalescedor.MarcarSujo();
        }

        public App()
        {
            InitializeComponent();
            Suspending += AoSuspender;
            Resuming += AoRetomar;
            EnteredBackground += AoEntrarSegundoPlano;
            LeavingBackground += AoSairSegundoPlano;
        }

        // Lançamento: reaproveita o quadro se o processo já existia (retomada/
        // segundo plano) e só navega na primeira vez; pré-lançamento não ativa a janela.
        protected override void OnLaunched(LaunchActivatedEventArgs argumentos)
        {
            Frame quadro = Window.Current.Content as Frame;

            if (quadro == null)
            {
                quadro = new Frame();
                quadro.NavigationFailed += AoFalharNavegacao;
                Window.Current.Content = quadro;
            }

            if (argumentos.PrelaunchActivated == false)
            {
                if (quadro.Content == null)
                    quadro.Navigate(typeof(MainPage), argumentos.Arguments);
                Window.Current.Activate();
            }
        }

        private void AoFalharNavegacao(object remetente, NavigationFailedEventArgs argumentos)
        {
            throw new Exception("Falha ao carregar a pagina: " + argumentos.SourcePageType.FullName);
        }

        private async void AoEntrarSegundoPlano(object remetente,
            EnteredBackgroundEventArgs argumentos)
        {
            // Trocar de app/apagar a tela: checkpoint durável antes de
            // qualquer suspensão/morte. A sincronização em andamento
            // continua pela execução estendida; salvar aqui funde com o
            // disco e nunca apaga conta/lote confirmado.
            Deferral adiamento = argumentos.GetDeferral();
            try
            {
                if (RegistrarEventoPedido != null)
                    await RegistrarEventoPedido("segundo-plano-app");
                // Checkpoint coalescido: se Suspending vier logo depois,
                // compartilha este salvamento em vez de salvar de novo.
                await Coalescedor.PedirCheckpointAsync();
            }
            catch (Exception) { }
            adiamento.Complete();
        }

        private async void AoSairSegundoPlano(object remetente,
            LeavingBackgroundEventArgs argumentos)
        {
            // Voltar ao app republica conta/progresso a partir do
            // espelho, sem cancelar nem duplicar sincronização.
            try
            {
                // Voltou ao primeiro plano: o estado pode mudar a partir
                // daqui; próximo checkpoint salva de novo.
                MarcarEstadoSujo();
                if (RegistrarEventoPedido != null)
                    await RegistrarEventoPedido("retomada");
                if (RecarregarEstadoPedido != null)
                    await RecarregarEstadoPedido();
            }
            catch (Exception) { }
        }

        private async void AoRetomar(object remetente, object argumentos)
        {
            try
            {
                MarcarEstadoSujo();
                if (RecarregarEstadoPedido != null)
                    await RecarregarEstadoPedido();
            }
            catch (Exception) { }
        }

        // Tarefa em segundo plano no mesmo processo: o cancelamento do Windows
        // vira token para a sincronização parar limpo no checkpoint do lote;
        // o adiamento só completa depois que ela termina ou falha.
        protected override async void OnBackgroundActivated(BackgroundActivatedEventArgs argumentos)
        {
            base.OnBackgroundActivated(argumentos);
            BackgroundTaskDeferral adiamento = argumentos.TaskInstance.GetDeferral();
            CancellationTokenSource cancelamento = new CancellationTokenSource();
            argumentos.TaskInstance.Canceled += (remetente, motivo) =>
            {
                try { cancelamento.Cancel(); } catch (Exception) { }
            };
            try
            {
                if (argumentos.TaskInstance.Task.Name == CorreioX.Servicos.Sincronizacao.NomeTarefa)
                    await CorreioX.Servicos.Sincronizacao.ExecutarSegundoPlanoAsync(cancelamento.Token);
            }
            catch (Exception)
            {
                // Tarefa em segundo plano nunca derruba o app; o diagnóstico
                // fica gravado no estado quando a sincronização consegue salvar.
            }
            finally
            {
                adiamento.Complete();
            }
        }

        private async void AoSuspender(object remetente, SuspendingEventArgs argumentos)
        {
            SuspendingDeferral adiamento = argumentos.SuspendingOperation.GetDeferral();
            try
            {
                if (RegistrarEventoPedido != null)
                    await RegistrarEventoPedido("suspensao");
                // Suspending inicia o salvamento se necessário (sem
                // EnteredBackground antes) e compartilha o checkpoint
                // já em andamento/concluído do mesmo episódio, esperando
                // com prazo curto para não travar a suspensão. Se o
                // prazo estourar, o salvamento continua se o processo
                // viver; journal e checkpoints protegem se ele morrer.
                Task checkpoint = Coalescedor.PedirCheckpointAsync();
                await Task.WhenAny(checkpoint, Task.Delay(4000));
            }
            catch (Exception)
            {
                // Suspender nunca pode travar por causa do salvamento.
            }
            adiamento.Complete();
        }
    }
}
