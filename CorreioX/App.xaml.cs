// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Background;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace CorreioX
{
    /// <summary>
    /// Entrada do CorreioX. Uma pagina principal com sobreposicoes
    /// (leitura, composicao, conta, ajustes), como nos apps do Windows Phone.
    /// </summary>
    public sealed partial class App : Application
    {
        /// <summary>A pagina principal registra aqui como salvar o estado.</summary>
        public static Func<Task> SalvarEstadoPedido;
        /// <summary>A pagina principal recarrega o espelho ao voltar do segundo plano.</summary>
        public static Func<Task> RecarregarEstadoPedido;

        public App()
        {
            InitializeComponent();
            Suspending += AoSuspender;
            Resuming += AoRetomar;
        }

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

        private async void AoRetomar(object remetente, object argumentos)
        {
            try
            {
                if (RecarregarEstadoPedido != null)
                    await RecarregarEstadoPedido();
            }
            catch (Exception) { }
        }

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
                // Tarefa em segundo plano nunca derruba o app; o diagnostico
                // fica gravado no estado quando a sincronizacao consegue salvar.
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
                if (SalvarEstadoPedido != null)
                    await SalvarEstadoPedido();
            }
            catch (Exception)
            {
                // Suspender nunca pode travar por causa do salvamento.
            }
            adiamento.Complete();
        }
    }
}
