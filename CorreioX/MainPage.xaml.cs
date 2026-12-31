// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: tela única Metro (início, lista, leitura, composição, conta,
// ajustes) e orquestração do que o usuário toca.
// Entradas: toques/busca/formulários, Estado publicado em memória, progresso
// da sincronização e resultados da rede.
// Saídas: vistas atualizadas só a partir de estado gravado e relido; pedidos
// de salvar/sincronizar/enviar/diagnosticar.
// Invariantes: lista, contador, Recentes, conta e categoria vêm do mesmo
// filtro (Consistência); leitura parcial nunca vira “nenhuma conta”.
// Limites: não fala protocolo nem cifra direto: rede é Rede.cs, disco/cofre
// é Persistência.cs, ordem do lote é OrdemSincronização.cs.
// Falhas: erro vira texto com etapa e próximo passo; sincronização parcial
// mantém o espelho e as pendentes retomam depois.
//
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Popups;
using Windows.System;
using Windows.Web.Http;
using Windows.Web.Http.Filters;
using CorreioX.Dominio;
using CorreioX.Servicos;

namespace CorreioX
{
    /// <summary>Mostra o ponto azul somente em mensagem não lida.</summary>
    public sealed class ConversorNaoLida : IValueConverter
    {
        public object Convert(object valor, Type tipoDestino, object parametro, string idioma)
        {
            bool lida = valor is bool && (bool)valor;
            return lida ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(object valor, Type tipoDestino, object parametro, string idioma)
        {
            return !(valor is Visibility && (Visibility)valor == Visibility.Visible);
        }
    }

    public sealed class ItemNavegacao
    {
        public string Titulo { get; set; }
        public string Detalhe { get; set; }
        public string Contador { get; set; }
        public string Tipo { get; set; }      // pasta, categoria, spam, favoritas, recentes, rascunhos, conta
        public string ContaId { get; set; }
        public string Chave { get; set; }     // nome da pasta ou da categoria
    }

    public sealed partial class MainPage : Page
    {
        private readonly Persistencia _persistencia = new Persistencia();
        private Estado _estado = new Estado();
        private bool _carregado;
        private bool _sincronizando;
        private bool _sincronizarNovamente;
        private bool _recarregarAoTerminar;
        private bool _salvandoConta;
        private string _ultimoProgressoSincronizacao = "";
        private string _filtroTipo = "pasta";
        private string _filtroContaId = "";
        private string _filtroChave = "INBOX";
        private string _tituloListaAtual = "Caixa de entrada";
        private Mensagem _mensagemAberta;
        private Rascunho _rascunhoAtual;
        private Conta _contaEmEdicao;
        private bool _preenchendoConta;
        private bool _atualizandoCategoria;
        private DispatcherTimer _temporizadorRascunho;
        private CancellationTokenSource _pausaSincronizacao;

        public MainPage()
        {
            InitializeComponent();
            NavegadorHtml.Settings.IsJavaScriptEnabled = false;
            NavegadorHtml.NavigationStarting += async (s2, e2) =>
            {
                // Link de e-mail nunca navega dentro do app: abre fora,
                // só http/https/mailto, após o toque da pessoa.
                if (e2.Uri == null) return;
                e2.Cancel = true;
                string esquema = e2.Uri.Scheme;
                if (esquema == "https" || esquema == "http" || esquema == "mailto")
                    await Launcher.LaunchUriAsync(e2.Uri);
            };
            ComboCategoria.ItemsSource = Classificador.Categorias
                .Select(c => NomeCategoria(c)).ToList();
            ComboProvedor.ItemsSource = new List<string> { "Gmail", "Outlook", "Yahoo", "iCloud", "Manual" };
            ComboProtocolo.ItemsSource = new List<string> { "IMAP", "POP3" };
            ComboIntervaloSegundoPlano.ItemsSource = new List<string>
                { "15 minutos", "30 minutos", "1 hora", "2 horas" };

            _temporizadorRascunho = new DispatcherTimer();
            _temporizadorRascunho.Interval = TimeSpan.FromSeconds(2);
            _temporizadorRascunho.Tick += async (s, e) =>
            {
                _temporizadorRascunho.Stop();
                await SalvarRascunhoAutomaticoAsync();
            };
            CampoPara.TextChanged += AoEditarComposicao;
            CampoCc.TextChanged += AoEditarComposicao;
            CampoAssunto.TextChanged += AoEditarComposicao;
            CampoCorpo.TextChanged += AoEditarComposicao;

            App.RegistrarEventoPedido = async tipo =>
            {
                try
                {
                    await _persistencia.RegistrarEventoAsync(tipo, "",
                        "", "contas=" + _estado.Contas.Count,
                        _estado.Revisao);
                }
                catch (Exception) { }
            };
            App.SalvarEstadoPedido = async () =>
            {
                CapturarRascunhoDaTela();
                await SalvarAsync();
            };
            App.RecarregarEstadoPedido = async () =>
            {
                if (!_carregado) return;
                if (_sincronizando)
                {
                    // Tela apagou no meio da sincronização: a conta
                    // continua visível agora e o espelho é relido/
                    // republicado assim que a sincronização terminar.
                    // Até a 0.2.5 a retomada era ignorada neste caso e
                    // a tela podia ficar sem a conta já gravada.
                    _recarregarAoTerminar = true;
                    AtualizarInicio();
                    AplicarAjustesNaTela();
                    if (!string.IsNullOrEmpty(_ultimoProgressoSincronizacao))
                    {
                        PainelProgressoSincronizacao.Visibility =
                            Visibility.Visible;
                        TextoProgressoSincronizacao.Text =
                            _ultimoProgressoSincronizacao;
                    }
                    return;
                }
                await RecarregarAposRetomadaAsync();
            };
            Loaded += AoCarregar;
        }

        // Retomada republica contas a partir do disco fundido antes de qualquer
        // salvamento; durante sincronização, a recarga espera o fim do lote.
        private async Task RecarregarAposRetomadaAsync()
        {
            // Retomar funde disco e memória e republica as contas antes
            // de qualquer salvamento: estado sem conta conhecida nunca
            // sobrescreve conta existente.
            CapturarRascunhoDaTela();
            string rascunhoId = _rascunhoAtual == null ? null : _rascunhoAtual.Id;
            await _persistencia.RecarregarMesclandoAsync(_estado);
            await IsolamentoConta.ComEstadoAsync(() =>
            {
                Sincronizacao.LimparDemonstracao(_estado);
                Consistencia.Reparar(_estado);
            });
            if (rascunhoId != null)
            {
                Rascunho fundido = _estado.Rascunhos.FirstOrDefault(
                    r => r.Id == rascunhoId);
                if (fundido != null) _rascunhoAtual = fundido;
            }
            if (_mensagemAberta != null)
            {
                Mensagem fundida = _estado.Mensagens.FirstOrDefault(
                    m => m.IdLocal == _mensagemAberta.IdLocal);
                if (fundida != null) _mensagemAberta = fundida;
            }
            if (_contaEmEdicao != null)
            {
                Conta contaFundida = _estado.Contas.FirstOrDefault(
                    c => c.Id == _contaEmEdicao.Id) ??
                    IdentidadeConta.EncontrarExistente(
                        _estado, _contaEmEdicao, null);
                if (contaFundida != null) _contaEmEdicao = contaFundida;
            }
            AplicarAjustesNaTela();
            AtualizarInicio();
            if (VistaLista.Visibility == Visibility.Visible) AtualizarLista();
        }

        private static string NomeCategoria(string categoria)
        {
            switch (categoria)
            {
                case "Cobrancas": return "Cobranças";
                case "Seguranca": return "Segurança";
                case "Verificacao": return "Verificação de contas";
                case "Promocoes": return "Promoções";
                default: return categoria;
            }
        }

        private async void AoCarregar(object remetente, RoutedEventArgs argumentos)
        {
            if (_carregado) return;
            _carregado = true;
            try
            {
                _estado = await _persistencia.CarregarAsync();
                _estado.GarantirListas();
                int demonstracaoRemovida = Sincronizacao.LimparDemonstracao(_estado);
                int reparos = Consistencia.Reparar(_estado);
                if (demonstracaoRemovida > 0 || reparos > 0) await SalvarAsync();
                AplicarAjustesNaTela();
                AtualizarInicio();
                MostrarVista("inicio");
                if (!string.IsNullOrEmpty(_persistencia.UltimoAviso))
                    TextoEstadoInicio.Text = _persistencia.UltimoAviso;
                TextoSegundoPlano.Text = await Sincronizacao.RegistrarTarefaAsync(_estado);
                if (_estado.Contas.Count > 0)
                    await SincronizarAsync(false);
            }
            catch (Exception excecao)
            {
                // Leitura parcial nunca vira "nenhuma conta": tenta reler
                // fundindo antes de mostrar a tela inicial.
                try { await RecarregarAposRetomadaAsync(); }
                catch (Exception) { }
                TextoEstadoInicio.Text = _estado.Contas.Count > 0
                    ? "Conta recuperada do espelho local apos falha de leitura: " +
                      ConexaoSegura.Descrever(excecao)
                    : "Nao consegui confirmar as contas no espelho local: " +
                      ConexaoSegura.Descrever(excecao) +
                      " Nao adicione a conta de novo ainda; feche e abra o app.";
                AtualizarInicio();
                MostrarVista("inicio");
            }
        }

        private async Task<bool> SalvarAsync()
        {
            try
            {
                await _persistencia.SalvarAsync(_estado);
                return true;
            }
            catch (Exception excecao)
            {
                TextoEstadoInicio.Text = excecao is ErroPersistencia
                    ? excecao.Message
                    : "Nao consegui salvar o espelho local: " +
                      ConexaoSegura.Descrever(excecao);
                return false;
            }
        }

        private static void TocarMensagem(Mensagem mensagem, Estado estado)
        {
            mensagem.Revisao = estado.Revisao + 1;
            mensagem.AtualizadoLocalUtc = DateTime.UtcNow;
        }

        private void MostrarVista(string vista)
        {
            VistaInicio.Visibility = vista == "inicio" ? Visibility.Visible : Visibility.Collapsed;
            VistaLista.Visibility = vista == "lista" ? Visibility.Visible : Visibility.Collapsed;
            VistaLeitura.Visibility = vista == "leitura" ? Visibility.Visible : Visibility.Collapsed;
            VistaComposicao.Visibility = vista == "composicao" ? Visibility.Visible : Visibility.Collapsed;
            VistaConta.Visibility = vista == "conta" ? Visibility.Visible : Visibility.Collapsed;
            VistaAjustes.Visibility = vista == "ajustes" ? Visibility.Visible : Visibility.Collapsed;
            SubtituloCabecalho.Text = vista == "inicio" ? "local e cifrado" : _tituloListaAtual;
        }

        // ---------------- início / navegação ----------------

        private string DetalheNaoLidas(string tipo, string contaId, string chave)
        {
            int naoLidas = Consistencia.NaoLidasVisiveis(_estado, tipo, contaId, chave);
            return naoLidas > 0 ? " - " + naoLidas + " nao lida(s)" : "";
        }

        private void AtualizarInicio()
        {
            List<ItemNavegacao> itens = new List<ItemNavegacao>();
            foreach (Conta conta in _estado.Contas)
            {
                itens.Add(new ItemNavegacao
                {
                    Titulo = conta.Email,
                    Detalhe = conta.Provedor + " - " + conta.ProtocoloRecebimento.ToUpperInvariant() +
                        (conta.UltimaSincronizacaoUtc == DateTime.MinValue
                            ? " - nunca sincronizou"
                            : " - sincronizou " + conta.UltimaSincronizacaoUtc.ToLocalTime().ToString("dd/MM HH:mm")) +
                        DetalheNaoLidas("conta", conta.Id, "INBOX"),
                    Contador = Consistencia.TotalVisivel(_estado, "conta", conta.Id, "INBOX").ToString(),
                    Tipo = "conta", ContaId = conta.Id, Chave = "INBOX"
                });
                foreach (Pasta pasta in _estado.Pastas.Where(p => p.ContaId == conta.Id))
                {
                    itens.Add(new ItemNavegacao
                    {
                        Titulo = "    " + pasta.NomeExibicao,
                        Detalhe = conta.Email,
                        Contador = Consistencia.TotalVisivel(_estado, "pasta", conta.Id,
                            pasta.NomeServidor).ToString(),
                        Tipo = "pasta", ContaId = conta.Id, Chave = pasta.NomeServidor
                    });
                }
            }
            itens.Add(new ItemNavegacao
            {
                Titulo = "Recentes", Detalhe = "Todas as contas, neste aparelho",
                Contador = Consistencia.TotalVisivel(_estado, "recentes", "", "").ToString(),
                Tipo = "recentes", ContaId = "", Chave = ""
            });
            itens.Add(new ItemNavegacao
            {
                Titulo = "Favoritas", Detalhe = "Marcadas por voce",
                Contador = Consistencia.TotalVisivel(_estado, "favoritas", "", "").ToString(),
                Tipo = "favoritas", ContaId = "", Chave = ""
            });
            foreach (string categoria in Classificador.Categorias)
            {
                itens.Add(new ItemNavegacao
                {
                    Titulo = NomeCategoria(categoria),
                    Detalhe = "Categoria local",
                    Contador = Consistencia.TotalVisivel(_estado, "categoria", "", categoria).ToString(),
                    Tipo = "categoria", ContaId = "", Chave = categoria
                });
            }
            itens.Add(new ItemNavegacao
            {
                Titulo = "Spam local", Detalhe = "So neste aparelho; nada apagado no servidor",
                Contador = Consistencia.TotalVisivel(_estado, "spam", "", "").ToString(),
                Tipo = "spam", ContaId = "", Chave = ""
            });
            itens.Add(new ItemNavegacao
            {
                Titulo = "Rascunhos", Detalhe = "Salvos automaticamente neste aparelho",
                Contador = _estado.Rascunhos.Count.ToString(),
                Tipo = "rascunhos", ContaId = "", Chave = ""
            });
            ListaInicio.ItemsSource = itens;

            if (_estado.Contas.Count == 0)
            {
                // Leitura incompleta/credencial no cofre nunca vira
                // "nenhuma conta": é recuperação, não estado vazio.
                TextoEstadoInicio.Text =
                    _persistencia.LeituraIncompleta ||
                    _persistencia.EvidenciaContaSemMetadados
                        ? (_persistencia.UltimoAviso ??
                           "Nao consegui confirmar as contas locais; " +
                           "nao adicione de novo ainda.")
                        : "Nenhuma conta ainda. Toque em Adicionar conta para sincronizar suas mensagens.";
            }
            else if (!_sincronizando)
            {
                TextoEstadoInicio.Text = _estado.Contas.Count + " conta(s) - espelho local pronto, mesmo sem rede.";
            }
            AtualizarBloco();
        }

        private void AtualizarBloco()
        {
            List<Mensagem> naoLidas = _estado.Mensagens
                .Where(m => !m.Lida && m.CorpoBaixado)
                .OrderByDescending(m => m.DataUtc).ToList();
            Notificacoes.AtualizarBloco(naoLidas.Count,
                naoLidas.Count > 0 ? naoLidas[0] : null);
        }

        private void AoTocarItemInicio(object remetente, ItemClickEventArgs argumentos)
        {
            ItemNavegacao item = argumentos.ClickedItem as ItemNavegacao;
            if (item == null) return;
            _filtroTipo = item.Tipo == "conta" ? "pasta" : item.Tipo;
            _filtroContaId = item.ContaId;
            _filtroChave = item.Chave;
            _tituloListaAtual = item.Titulo.Trim();
            CampoBusca.Text = "";
            AtualizarLista();
            MostrarVista("lista");
        }

        private List<Mensagem> MensagensDoFiltro()
        {
            if (_filtroTipo == "rascunhos")
            {
                return _estado.Rascunhos.OrderByDescending(r => r.AtualizadoUtc)
                    .Select(r => new Mensagem
                    {
                        IdLocal = r.Id,
                        ContaId = r.ContaId,
                        Remetente = string.IsNullOrEmpty(r.Para) ? "(sem destinatario)" : r.Para,
                        Assunto = string.IsNullOrEmpty(r.Assunto) ? "(sem assunto)" : r.Assunto,
                        Previa = r.Corpo,
                        DataUtc = r.AtualizadoUtc,
                        Lida = true,
                        Categoria = "Rascunho"
                    }).ToList();
            }
            List<Mensagem> visiveis = Consistencia.Visiveis(
                _estado, _filtroTipo, _filtroContaId, _filtroChave);
            string busca = Classificador.Normalizar(CampoBusca.Text ?? "");
            if (busca.Length > 0)
            {
                visiveis = visiveis.Where(m => Classificador.Normalizar(
                    m.Remetente + " " + m.RemetenteEmail + " " + m.Assunto + " " +
                    m.Previa + " " + m.CorpoTexto).Contains(busca)).ToList();
            }
            return visiveis.Take(300).ToList();
        }

        private void AtualizarLista()
        {
            TituloLista.Text = _tituloListaAtual;
            List<Mensagem> mensagens = MensagensDoFiltro();
            ListaMensagens.ItemsSource = mensagens;
            if (mensagens.Count == 0)
            {
                TextoVazioLista.Visibility = Visibility.Visible;
                TextoVazioLista.Text = !string.IsNullOrEmpty(CampoBusca.Text)
                    ? "Nada encontrado para \"" + CampoBusca.Text + "\" no espelho local. Sincronize ou limpe a busca."
                    : "Nenhuma mensagem aqui ainda. Toque no botao de sincronizar no topo.";
            }
            else
            {
                TextoVazioLista.Visibility = Visibility.Collapsed;
            }
        }

        private void AoBuscar(object remetente, TextChangedEventArgs argumentos)
        {
            if (_carregado) AtualizarLista();
        }

        private void AoIrInicio(object remetente, RoutedEventArgs argumentos)
        {
            AtualizarInicio();
            MostrarVista("inicio");
        }

        private void AoIrCaixa(object remetente, RoutedEventArgs argumentos)
        {
            if (_estado.Contas.Count > 0)
            {
                _filtroTipo = "pasta";
                _filtroContaId = _estado.Contas[0].Id;
                _filtroChave = "INBOX";
                _tituloListaAtual = "Caixa de entrada";
            }
            else
            {
                _filtroTipo = "recentes";
                _filtroContaId = "";
                _filtroChave = "";
                _tituloListaAtual = "Recentes";
            }
            AtualizarLista();
            MostrarVista("lista");
        }

        private void AoIrAjustes(object remetente, RoutedEventArgs argumentos)
        {
            AplicarAjustesNaTela();
            MostrarVista("ajustes");
        }

        private void AoVoltarLista(object remetente, RoutedEventArgs argumentos)
        {
            AtualizarLista();
            MostrarVista("lista");
        }

        // ---------------- sincronização ----------------

        private async void AoSincronizar(object remetente, RoutedEventArgs argumentos)
        {
            await SincronizarAsync(true);
        }

        // Sincronização da tela: execução estendida, progresso com números reais
        // e lista/contadores só quando o lote já foi gravado, relido e publicado.
        private async Task SincronizarAsync(bool manual)
        {
            if (_sincronizando)
            {
                // Toque manual durante sincronização automática não some:
                // roda de novo assim que a atual terminar.
                if (manual)
                {
                    _sincronizarNovamente = true;
                    TextoEstadoInicio.Text =
                        "Ja estou sincronizando; ao terminar, sincronizo de novo.";
                }
                return;
            }
            if (_estado.Contas.Count == 0)
            {
                if (manual)
                    TextoEstadoInicio.Text =
                        _persistencia.LeituraIncompleta ||
                        _persistencia.EvidenciaContaSemMetadados
                            ? "Nao consegui confirmar as contas locais; " +
                              "nao adicione de novo ainda. Feche e abra o app."
                            : "Nenhuma conta para sincronizar. Toque em Adicionar conta.";
                return;
            }
            _sincronizando = true;
            PainelProgressoSincronizacao.Visibility = Visibility.Visible;
            TextoProgressoSincronizacao.Text = "Sincronizando: preparando...";
            BarraProgressoSincronizacao.Value = 0;
            AnelProgresso.IsActive = true;
            AnelProgresso.Visibility = Visibility.Visible;
            BotaoSincronizar.IsEnabled = false;
            _pausaSincronizacao = new CancellationTokenSource();
            BotaoPausarSincronizacao.Visibility = Visibility.Visible;
            TextoEstadoInicio.Text =
                "Baixando mensagens completas, gravando no espelho " +
                "criptografado e relendo antes de mostrar...";
            ResultadoImportacao importacao = null;
            // Continuar ao trocar de app/apagar a tela, dentro do que o
            // Windows permite; negado/revogado cancela limpo no lote.
            string operacaoSync = Guid.NewGuid().ToString("N");
            bool syncCancelada = false;
            try
            {
                await _persistencia.RegistrarEventoAsync(
                    "sincronizacao-iniciada", operacaoSync, "",
                    "contas=" + _estado.Contas.Count, _estado.Revisao);
            }
            catch (Exception) { }
            await ExecucaoEstendida.IniciarAsync(
                "Sincronizando mensagens do CorreioX");
            try
            {
                CancellationTokenSource combinado =
                    CancellationTokenSource.CreateLinkedTokenSource(
                        ExecucaoEstendida.Token, _pausaSincronizacao.Token);
                importacao = await Sincronizacao.SincronizarTodasAsync(
                    _estado, _persistencia, false,
                    combinado.Token, prog =>
                    {
                        // Números reais, sem travar a tela: só atualiza o texto.
                        string texto = prog.Texto();
                        _ultimoProgressoSincronizacao = texto;
                        bool publicar = prog.Publicar;
                        double fracao = prog.ABaixar > 0
                            ? Math.Min(1.0, (double)prog.Relidas / prog.ABaixar)
                            : (publicar ? 1 : 0);
                        var ignorado = Dispatcher.RunAsync(
                            Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                            {
                                TextoProgressoSincronizacao.Text = texto;
                                BarraProgressoSincronizacao.Value = fracao;
                                // Lista/contadores só mudam quando o lote
                                // já foi gravado, relido e publicado.
                                if (publicar)
                                {
                                    AtualizarInicio();
                                    if (VistaLista.Visibility == Visibility.Visible)
                                        AtualizarLista();
                                }
                            });
                    });
            }
            catch (Exception excecao)
            {
                try
                {
                    await _persistencia.RegistrarEventoAsync(
                        "sincronizacao-falhou", operacaoSync, "",
                        "falha=" + excecao.GetType().Name,
                        _estado.Revisao);
                }
                catch (Exception) { }
                TextoEstadoInicio.Text = "Sincronizacao falhou: " + MensagemErro(excecao) +
                    " O espelho local continua aqui.";
                TextoProgressoSincronizacao.Text =
                    "Sincronizacao falhou: " + MensagemErro(excecao);
            }
            finally
            {
                syncCancelada =
                    ExecucaoEstendida.Token.IsCancellationRequested ||
                    (_pausaSincronizacao != null &&
                     _pausaSincronizacao.IsCancellationRequested);
                BotaoPausarSincronizacao.Visibility = Visibility.Collapsed;
                ExecucaoEstendida.Encerrar();
                _sincronizando = false;
                AnelProgresso.IsActive = false;
                AnelProgresso.Visibility = Visibility.Collapsed;
                BotaoSincronizar.IsEnabled = true;
            }
            if (_recarregarAoTerminar)
            {
                _recarregarAoTerminar = false;
                try { await RecarregarAposRetomadaAsync(); }
                catch (Exception excecaoRecarga)
                {
                    TextoEstadoInicio.Text =
                        "Sincronizacao terminou, mas nao consegui reler o " +
                        "espelho ao retomar: " +
                        ConexaoSegura.Descrever(excecaoRecarga) +
                        " A conta continua configurada; feche e abra o app.";
                }
            }
            Consistencia.Reparar(_estado);
            AtualizarInicio();
            AplicarAjustesNaTela();
            if (VistaLista.Visibility == Visibility.Visible) AtualizarLista();
            try
            {
                await _persistencia.RegistrarEventoAsync(
                    syncCancelada
                        ? "sincronizacao-cancelada"
                        : "sincronizacao-concluida",
                    operacaoSync, "",
                    "baixadas=" + (importacao == null ? 0 :
                        importacao.BaixadasCompletas) +
                    "; pendentes=" + (importacao == null ? 0 :
                        importacao.Pendentes),
                    _estado.Revisao);
            }
            catch (Exception) { }
            if (!string.IsNullOrEmpty(ExecucaoEstendida.UltimoEvento))
            {
                _estado.DiagnosticoUltimaSincronizacao =
                    ((_estado.DiagnosticoUltimaSincronizacao ?? "") +
                     "\n" + ExecucaoEstendida.UltimoEvento).Trim();
                await SalvarAsync();
            }
            if (_sincronizarNovamente)
            {
                _sincronizarNovamente = false;
                await SincronizarAsync(true);
                return;
            }
            if (importacao != null)
            {
                bool completo = importacao.CaixaEntradaCompleta &&
                                importacao.Pendentes == 0 &&
                                importacao.Avisos.Count == 0;
                BarraProgressoSincronizacao.Value = completo ? 1 : 0;
                string numeros = "baixadas completas " +
                    importacao.BaixadasCompletas +
                    "; gravadas criptografadas " + importacao.Gravadas +
                    "; relidas " + importacao.Relidas +
                    "; novas " + importacao.Novas +
                    "; ja existentes completadas " + importacao.JaExistentes +
                    "; pendentes " + importacao.Pendentes +
                    "; total visivel em Recentes " +
                    Consistencia.TotalVisivel(_estado, "recentes", "", "");
                TextoProgressoSincronizacao.Text = completo
                    ? "Sincronizado as " + DateTime.Now.ToString("HH:mm") +
                      ": " + numeros + "."
                    : "Terminou parcial as " +
                      DateTime.Now.ToString("HH:mm") + ": " + numeros +
                      ". Sincronize de novo para retomar as pendentes.";
                if (importacao.Avisos.Count > 0)
                    TextoEstadoInicio.Text =
                        string.Join("\n", importacao.Avisos.ToArray()) +
                        "\n" + importacao.Diagnostico;
                else if (manual || importacao.Novas > 0 || !completo)
                    TextoEstadoInicio.Text = (completo
                        ? "Sincronizado. "
                        : "Sincronizacao parcial. ") + numeros +
                        " as " + DateTime.Now.ToString("HH:mm") + ".\n" +
                        importacao.Diagnostico;
            }
        }

        private void AoPausarSincronizacao(object remetente, RoutedEventArgs argumentos)
        {
            if (_pausaSincronizacao != null) _pausaSincronizacao.Cancel();
            TextoProgressoSincronizacao.Text =
                "Pausando no proximo lote confirmado; o ja gravado fica e o restante retoma depois.";
        }

        // ---------------- leitura ----------------

        private Conta ContaDaMensagem(Mensagem mensagem)
        {
            return _estado.Contas.FirstOrDefault(c => c.Id == mensagem.ContaId);
        }

        private async void AoTocarMensagem(object remetente, ItemClickEventArgs argumentos)
        {
            Mensagem mensagem = argumentos.ClickedItem as Mensagem;
            if (mensagem == null) return;

            if (_filtroTipo == "rascunhos")
            {
                Rascunho rascunho = _estado.Rascunhos.FirstOrDefault(r => r.Id == mensagem.IdLocal);
                if (rascunho != null) AbrirComposicao(rascunho);
                return;
            }

            _mensagemAberta = mensagem;
            MostrarMensagemAberta();
            MostrarVista("leitura");

            if (!mensagem.Lida)
            {
                mensagem.Lida = true;
                TocarMensagem(mensagem, _estado);
                await SalvarAsync();
                AtualizarBloco();
                Conta conta = ContaDaMensagem(mensagem);
                if (conta != null && conta.ProtocoloRecebimento == "imap" &&
                    !string.IsNullOrEmpty(mensagem.IdServidor))
                {
                    try
                    {
                        await Protocolos.AcaoImapAsync(conta, _persistencia.LerSegredo(conta.Id),
                            mensagem, "lida", null);
                    }
                    catch (Exception excecao)
                    {
                        TextoAcaoLeitura.Text = "Marcada como lida neste aparelho; no servidor falhou: " +
                            MensagemErro(excecao);
                    }
                }
            }

            if (!mensagem.CorpoBaixado)
            {
                Conta conta = ContaDaMensagem(mensagem);
                if (conta == null)
                {
                    LeituraCorpo.Text = "Corpo ainda nao baixado e a conta nao existe mais neste aparelho.";
                    return;
                }
                LeituraCorpo.Text =
                    "Baixando a mensagem completa, gravando no espelho " +
                    "criptografado e relendo antes de mostrar...";
                try
                {
                    string segredo = _persistencia.LerSegredo(conta.Id);
                    Mensagem completa = conta.ProtocoloRecebimento == "pop3"
                        ? await Protocolos.BaixarCompletaPop3Async(
                            conta, segredo, mensagem)
                        : await Protocolos.BaixarCompletaImapAsync(
                            conta, segredo, mensagem);
                    Pasta pasta = _estado.Pastas.FirstOrDefault(p =>
                        p.ContaId == conta.Id &&
                        p.NomeServidor == mensagem.PastaServidor);
                    await OrdemSincronizacao.ConfirmarAsync(_estado,
                        new LoteSincronizacao
                        {
                            ContaId = conta.Id,
                            Pasta = pasta,
                            Mensagens = new List<Mensagem> { completa }
                        },
                        candidato => _persistencia.SalvarAsync(candidato),
                        () => _persistencia.CarregarAsync());
                    _mensagemAberta = _estado.Mensagens.FirstOrDefault(m =>
                        m.ContaId == completa.ContaId &&
                        m.PastaServidor == completa.PastaServidor &&
                        m.IdServidor == completa.IdServidor) ?? completa;
                    AtualizarInicio();
                    MostrarMensagemAberta();
                }
                catch (Exception excecao)
                {
                    LeituraCorpo.Text =
                        "Nao consegui baixar/gravar/reler a mensagem completa agora. " +
                        MensagemErro(excecao) +
                        "\n\nEla continua pendente no espelho; " +
                        "sincronize para retomar sem duplicar.";
                }
            }
        }

        private static string MensagemErro(Exception excecao)
        {
            ErroRede erro = excecao as ErroRede;
            if (erro != null) return "Parou na etapa " + erro.Etapa + ": " + erro.Message;
            return ConexaoSegura.Descrever(excecao);
        }

        private void MostrarMensagemAberta()
        {
            Mensagem m = _mensagemAberta;
            if (m == null) return;
            LeituraAssunto.Text = m.Assunto;
            LeituraRemetente.Text = m.RemetenteTexto +
                (string.IsNullOrEmpty(m.RemetenteEmail) ? "" : " <" + m.RemetenteEmail + ">");
            LeituraDetalhes.Text = "Para: " + m.Destinatarios + " - " +
                m.DataUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
            LeituraCategoria.Text = "Categoria local: " + NomeCategoria(m.Categoria) +
                " (sugestao da rede neural local, confianca interna " + (m.ConfiancaCategoria * 100).ToString("0") + "%; nao e protecao contra golpe; " +
                m.MotivosCategoria + ")" +
                (m.SpamLocal ? " - SPAM LOCAL (" + m.MotivosSpam + ")" : "");
            BotaoFavoritar.Content = m.Favorita ? "Desfavoritar" : "Favoritar";
            BotaoMarcarSpam.Visibility = m.SpamLocal ? Visibility.Collapsed : Visibility.Visible;
            BotaoNaoSpam.Visibility = m.SpamLocal ? Visibility.Visible : Visibility.Collapsed;
            BotaoVerHtml.Visibility = string.IsNullOrEmpty(m.CorpoHtml)
                ? Visibility.Collapsed : Visibility.Visible;
            NavegadorHtml.Visibility = Visibility.Collapsed;
            List<string> remotas = ImagensEmail.ExtrairRemotas(m.CorpoHtml);
            PainelImagens.Visibility = remotas.Count > 0 &&
                ImagensEmail.Decidir(_estado.Ajustes, m.RemetenteEmail) ==
                    PermissaoImagens.Perguntar
                ? Visibility.Visible : Visibility.Collapsed;
            TextoImagens.Text = remotas.Count + " imagem(ns) remota(s) desligada(s).";
            LeituraCorpo.Visibility = Visibility.Visible;
            LeituraCorpo.Text = m.CorpoBaixado
                ? (string.IsNullOrEmpty(m.CorpoTexto) ? "(mensagem sem texto)" : m.CorpoTexto)
                : "Corpo ainda nao baixado.";
            _atualizandoCategoria = true;
            ComboCategoria.SelectedIndex = Array.IndexOf(Classificador.Categorias, m.Categoria);
            _atualizandoCategoria = false;
            ListaAnexos.ItemsSource = m.Anexos;
            TituloAnexos.Visibility = m.Anexos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            TextoAcaoLeitura.Text = "";
        }

        private async void AoMudarCategoria(object remetente, SelectionChangedEventArgs argumentos)
        {
            if (_atualizandoCategoria || _mensagemAberta == null) return;
            int indice = ComboCategoria.SelectedIndex;
            if (indice < 0 || indice >= Classificador.Categorias.Length) return;
            string categoria = Classificador.Categorias[indice];
            if (categoria == _mensagemAberta.Categoria) return;
            _mensagemAberta.Categoria = categoria;
            _mensagemAberta.CategoriaCorrigida = true;
            TocarMensagem(_mensagemAberta, _estado);
            Classificador.Aprender(_mensagemAberta, categoria, _estado);
            await SalvarAsync();
            MostrarMensagemAberta();
            TextoAcaoLeitura.Text = "Categoria corrigida para " + NomeCategoria(categoria) +
                ". O CorreioX aprendeu com a correcao, so neste aparelho.";
        }

        private async void AoPerguntarImagens(object remetente, RoutedEventArgs argumentos)
        {
            if (_mensagemAberta == null) return;
            MessageDialog dialogo = new MessageDialog(
                "Permitir imagens nesta mensagem? Imagem remota pode revelar que voce abriu o e-mail.",
                "Imagens remotas");
            dialogo.Commands.Add(new UICommand("Nesta mensagem"));
            dialogo.Commands.Add(new UICommand("Sempre deste remetente"));
            dialogo.Commands.Add(new UICommand("Nunca deste remetente"));
            dialogo.Commands.Add(new UICommand("Cancelar"));
            dialogo.CancelCommandIndex = 3;
            IUICommand escolha = await dialogo.ShowAsync();
            if (escolha == null || escolha.Label == "Cancelar") return;
            if (escolha.Label == "Nunca deste remetente")
            {
                ImagensEmail.Registrar(_estado.Ajustes,
                    _mensagemAberta.RemetenteEmail, false);
                _estado.Ajustes.Revisao = _estado.Revisao + 1;
                await SalvarAsync();
                PainelImagens.Visibility = Visibility.Collapsed;
                await MostrarHtmlAsync(false);
                return;
            }
            if (escolha.Label == "Sempre deste remetente")
            {
                ImagensEmail.Registrar(_estado.Ajustes,
                    _mensagemAberta.RemetenteEmail, true);
                _estado.Ajustes.Revisao = _estado.Revisao + 1;
                await SalvarAsync();
            }
            PainelImagens.Visibility = Visibility.Collapsed;
            await MostrarHtmlAsync(true);
        }

        private async void AoVerHtml(object remetente, RoutedEventArgs argumentos)
        {
            if (_mensagemAberta == null || string.IsNullOrEmpty(_mensagemAberta.CorpoHtml)) return;
            PermissaoImagens permissao = ImagensEmail.Decidir(
                _estado.Ajustes, _mensagemAberta.RemetenteEmail);
            bool remotas = ImagensEmail.ExtrairRemotas(
                _mensagemAberta.CorpoHtml).Count > 0;
            if (remotas && permissao == PermissaoImagens.Perguntar)
            {
                PainelImagens.Visibility = Visibility.Visible;
                await MostrarHtmlAsync(false);
                return;
            }
            await MostrarHtmlAsync(permissao == PermissaoImagens.Permitidas);
        }

        // Baixa só após permissão, sem cookies, com teto por imagem e
        // cache dentro do espelho cifrado. WebView recebe data: e CSP
        // sem rede; script continua desligado e navegação é interceptada.
        private async Task MostrarHtmlAsync(bool permitirRemotas)
        {
            Mensagem m = _mensagemAberta;
            if (m == null) return;
            int baixadas = 0, falhas = 0;
            if (permitirRemotas)
            {
                List<string> urls = ImagensEmail.ExtrairRemotas(m.CorpoHtml);
                HttpBaseProtocolFilter filtro = new HttpBaseProtocolFilter();
                filtro.CookieUsageBehavior = HttpCookieUsageBehavior.NoCookies;
                filtro.AllowUI = false;
                using (HttpClient cliente = new HttpClient(filtro))
                {
                    cliente.DefaultRequestHeaders.UserAgent.ParseAdd("CorreioX/0.3.1");
                    foreach (string url in urls)
                    {
                        if (_estado.CacheImagens.Any(x => x.Url == url)) continue;
                        try
                        {
                            using (HttpResponseMessage resposta =
                                await cliente.GetAsync(new Uri(url)))
                            {
                                if (!resposta.IsSuccessStatusCode) { falhas++; continue; }
                                string tipo = resposta.Content.Headers.ContentType == null
                                    ? "" : resposta.Content.Headers.ContentType.MediaType;
                                IBuffer buffer = await resposta.Content.ReadAsBufferAsync();
                                if (buffer.Length > ImagensEmail.MaximoBytesImagem)
                                { falhas++; continue; }
                                byte[] bytes = new byte[buffer.Length];
                                using (DataReader leitor = DataReader.FromBuffer(buffer))
                                    leitor.ReadBytes(bytes);
                                if (!ImagensEmail.TipoImagemAceitavel(tipo, bytes))
                                { falhas++; continue; }
                                ImagensEmail.GuardarCache(_estado, url, tipo, bytes);
                                baixadas++;
                            }
                        }
                        catch (Exception) { falhas++; }
                    }
                }
                if (baixadas > 0) await SalvarAsync();
            }
            string limpo = Mime.PrepararHtmlSeguro(m.CorpoHtml, m.Anexos,
                ImagensEmail.MapaDataUri(_estado));
            string csp = "default-src 'none'; style-src 'unsafe-inline'; " +
                "img-src data:; font-src data:";
            // Cartao com contraste minimo (0.3.1): tema escuro do app
            // nao pode virar texto branco sobre branco nem preto sobre
            // preto. Fundo escolhido pelas cores do remetente; links,
            // tabelas e imagens legiveis nos dois cartoes.
            string fundo = Mime.FundoCartaoHtml(m.CorpoHtml);
            bool cartaoEscuro = fundo == "#111111";
            string documento = "<!DOCTYPE html><html><head><meta charset=\"utf-8\">" +
                "<meta http-equiv=\"Content-Security-Policy\" content=\"" + csp + "\">" +
                "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
                "<style>body{background:#000;color:" +
                (cartaoEscuro ? "#ffffff" : "#111111") +
                ";font-family:Segoe UI,sans-serif;" +
                "font-size:16px;line-height:1.45;margin:8px;word-wrap:break-word}" +
                ".correiox-email{background:" + fundo + ";color:" +
                (cartaoEscuro ? "#ffffff" : "#111111") +
                ";padding:12px;overflow-wrap:break-word}" +
                "a{color:" + (cartaoEscuro ? "#7cc4ff" : "#005a9e") +
                "}img{max-width:100%;height:auto;background:#ffffff}" +
                "table{max-width:100%;border-collapse:collapse}" +
                "td,th{border-color:#888}</style></head><body>" +
                "<div class=\"correiox-email\">" + limpo +
                "</div></body></html>";
            NavegadorHtml.NavigateToString(documento);
            NavegadorHtml.Visibility = Visibility.Visible;
            LeituraCorpo.Visibility = Visibility.Collapsed;
            TextoAcaoLeitura.Text = "HTML sanitizado, JavaScript desligado, " +
                (permitirRemotas
                    ? "imagens permitidas (" + baixadas + " baixada(s), " +
                      falhas + " falha(s)/recusada(s))."
                    : "imagens remotas desligadas; embutidas cid: aparecem sem rede.");
        }

        private async void AoFavoritar(object remetente, RoutedEventArgs argumentos)
        {
            if (_mensagemAberta == null) return;
            _mensagemAberta.Favorita = !_mensagemAberta.Favorita;
            TocarMensagem(_mensagemAberta, _estado);
            await SalvarAsync();
            MostrarMensagemAberta();
        }

        private string AcharPastaDestino(Conta conta, string[] nomes)
        {
            foreach (Pasta pasta in _estado.Pastas.Where(p => p.ContaId == conta.Id))
            {
                string ultimo = pasta.NomeServidor;
                int barra = Math.Max(ultimo.LastIndexOf('/'), ultimo.LastIndexOf('.'));
                if (barra >= 0) ultimo = ultimo.Substring(barra + 1);
                foreach (string nome in nomes)
                    if (string.Equals(ultimo, nome, StringComparison.OrdinalIgnoreCase))
                        return pasta.NomeServidor;
            }
            return null;
        }

        private async Task MoverOuApagarAsync(string acao)
        {
            Mensagem m = _mensagemAberta;
            if (m == null) return;
            Conta conta = ContaDaMensagem(m);
            try
            {
                if (conta != null && conta.ProtocoloRecebimento == "imap" &&
                    !string.IsNullOrEmpty(m.IdServidor))
                {
                    string destino = acao == "arquivar"
                        ? AcharPastaDestino(conta, new[] { "Archive", "Arquivo", "All Mail" })
                        : AcharPastaDestino(conta, new[] { "Trash", "Lixeira", "Deleted Items", "Bin" });
                    await Protocolos.AcaoImapAsync(conta, _persistencia.LerSegredo(conta.Id),
                        m, acao, destino);
                    if (!string.IsNullOrEmpty(destino)) m.PastaServidor = destino;
                    else
                    {
                        FusaoEstado.RegistrarExclusao(_estado.MensagensExcluidas,
                            FusaoEstado.ChaveMensagem(m), _estado.Revisao + 1);
                        _estado.Mensagens.Remove(m);
                    }
                }
                else if (conta != null && conta.ProtocoloRecebimento == "pop3")
                {
                    // POP3: nunca apaga do servidor por padrão; só sai do espelho.
                    FusaoEstado.RegistrarExclusao(_estado.MensagensExcluidas,
                        FusaoEstado.ChaveMensagem(m), _estado.Revisao + 1);
                    _estado.Mensagens.Remove(m);
                    TextoAcaoLeitura.Text = "Removida so deste aparelho; no servidor POP3 continua.";
                }
                else
                {
                    FusaoEstado.RegistrarExclusao(_estado.MensagensExcluidas,
                        FusaoEstado.ChaveMensagem(m), _estado.Revisao + 1);
                    _estado.Mensagens.Remove(m);
                }
                await SalvarAsync();
                _mensagemAberta = null;
                AtualizarInicio();
                AtualizarLista();
                MostrarVista("lista");
            }
            catch (Exception excecao)
            {
                TextoAcaoLeitura.Text = "Nao consegui " + acao + " no servidor: " + MensagemErro(excecao) +
                    " A mensagem continua aqui.";
            }
        }

        private async void AoArquivar(object remetente, RoutedEventArgs argumentos)
        {
            await MoverOuApagarAsync("arquivar");
        }

        private async void AoApagar(object remetente, RoutedEventArgs argumentos)
        {
            await MoverOuApagarAsync("apagar");
        }

        private async void AoMarcarSpam(object remetente, RoutedEventArgs argumentos)
        {
            if (_mensagemAberta == null) return;
            string remetenteEmail = Classificador.Normalizar(_mensagemAberta.RemetenteEmail);
            if (!_estado.RemetentesSpam.Contains(remetenteEmail))
                _estado.RemetentesSpam.Add(remetenteEmail);
            _estado.RemetentesConfiaveis.Remove(remetenteEmail);
            Classificador.AprenderSpam(_mensagemAberta, true, _estado);
            foreach (Mensagem m in _estado.Mensagens)
            {
                Classificador.Aplicar(m, _estado);
                TocarMensagem(m, _estado);
            }
            await SalvarAsync();
            MostrarMensagemAberta();
            TextoAcaoLeitura.Text = "Marcado como spam so neste aparelho. Nada foi apagado nem movido no provedor.";
        }

        private async void AoNaoSpam(object remetente, RoutedEventArgs argumentos)
        {
            if (_mensagemAberta == null) return;
            string remetenteEmail = Classificador.Normalizar(_mensagemAberta.RemetenteEmail);
            if (!_estado.RemetentesConfiaveis.Contains(remetenteEmail))
                _estado.RemetentesConfiaveis.Add(remetenteEmail);
            _estado.RemetentesSpam.Remove(remetenteEmail);
            Classificador.AprenderSpam(_mensagemAberta, false, _estado);
            foreach (Mensagem m in _estado.Mensagens)
            {
                Classificador.Aplicar(m, _estado);
                TocarMensagem(m, _estado);
            }
            await SalvarAsync();
            MostrarMensagemAberta();
            TextoAcaoLeitura.Text = "Remetente marcado como confiavel neste aparelho.";
        }

        // Anexo sob demanda: baixa, grava no espelho cifrado, relê e só então
        // oferece salvar; anexo grande não é guardado acima do teto local.
        private async void AoTocarAnexo(object remetente, ItemClickEventArgs argumentos)
        {
            Anexo anexo = argumentos.ClickedItem as Anexo;
            if (anexo == null) return;
            if (string.IsNullOrEmpty(anexo.ConteudoBase64))
            {
                // Anexo grande ficou como metadado na sincronização:
                // baixa sob demanda, grava no espelho criptografado,
                // relê e só então oferece salvar.
                Conta contaAnexo = _mensagemAberta == null
                    ? null : ContaDaMensagem(_mensagemAberta);
                if (contaAnexo == null || _mensagemAberta == null)
                {
                    TextoAcaoLeitura.Text =
                        "Anexo ainda nao baixado e a conta nao existe " +
                        "mais neste aparelho.";
                    return;
                }
                try
                {
                    TextoAcaoLeitura.Text =
                        "Baixando anexo, gravando no espelho " +
                        "criptografado e relendo...";
                    string base64 = await Protocolos.BaixarAnexoAsync(
                        contaAnexo,
                        _persistencia.LerSegredo(contaAnexo.Id),
                        _mensagemAberta, anexo);
                    Mensagem comAnexo = FusaoEstado.Clonar(
                        new Estado { Mensagens = new List<Mensagem> { _mensagemAberta } })
                        .Mensagens[0];
                    Anexo destino = comAnexo.Anexos.FirstOrDefault(a =>
                        ((!string.IsNullOrEmpty(anexo.ParteServidor) &&
                          a.ParteServidor == anexo.ParteServidor) ||
                         string.Equals(a.Nome, anexo.Nome,
                             StringComparison.OrdinalIgnoreCase)));
                    if (destino == null)
                        throw new InvalidOperationException(
                            "anexo nao encontrado na mensagem local");
                    destino.ConteudoBase64 = base64;
                    destino.Tamanho = Convert.FromBase64String(base64).Length;
                    Pasta pastaAnexo = _estado.Pastas.FirstOrDefault(p =>
                        p.ContaId == contaAnexo.Id &&
                        p.NomeServidor == _mensagemAberta.PastaServidor);
                    await OrdemSincronizacao.ConfirmarAsync(_estado,
                        new LoteSincronizacao
                        {
                            ContaId = contaAnexo.Id,
                            Pasta = pastaAnexo,
                            Mensagens = new List<Mensagem> { comAnexo }
                        },
                        candidato => _persistencia.SalvarAsync(candidato),
                        () => _persistencia.CarregarAsync());
                    _mensagemAberta = _estado.Mensagens.FirstOrDefault(m =>
                        m.ContaId == comAnexo.ContaId &&
                        m.PastaServidor == comAnexo.PastaServidor &&
                        m.IdServidor == comAnexo.IdServidor) ??
                        _mensagemAberta;
                    anexo = _mensagemAberta.Anexos.FirstOrDefault(a =>
                        !string.IsNullOrEmpty(a.ConteudoBase64) &&
                        string.Equals(a.Nome, destino.Nome,
                            StringComparison.OrdinalIgnoreCase)) ?? anexo;
                    MostrarMensagemAberta();
                    TextoAcaoLeitura.Text =
                        "Anexo baixado e gravado no espelho. " +
                        "Toque nele de novo para salvar.";
                    return;
                }
                catch (Exception excecao)
                {
                    TextoAcaoLeitura.Text =
                        "Nao consegui baixar/gravar o anexo: " +
                        MensagemErro(excecao);
                    return;
                }
            }
            try
            {
                FileSavePicker seletor = new FileSavePicker();
                seletor.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                seletor.SuggestedFileName = anexo.Nome;
                string extensao = ".bin";
                int ponto = anexo.Nome.LastIndexOf('.');
                if (ponto >= 0 && ponto < anexo.Nome.Length - 1)
                    extensao = anexo.Nome.Substring(ponto);
                seletor.FileTypeChoices.Add("Arquivo", new List<string> { extensao });
                StorageFile arquivo = await seletor.PickSaveFileAsync();
                if (arquivo == null) return;
                await FileIO.WriteBytesAsync(arquivo, Convert.FromBase64String(anexo.ConteudoBase64));
                TextoAcaoLeitura.Text = "Anexo salvo: " + arquivo.Name;
            }
            catch (Exception excecao)
            {
                TextoAcaoLeitura.Text = "Nao consegui salvar o anexo: " + MensagemErro(excecao);
            }
        }

        // ---------------- composição ----------------

        private void AtualizarComboContasEnvio()
        {
            ComboContaEnvio.ItemsSource = _estado.Contas.Select(c => c.Email).ToList();
            if (_estado.Contas.Count > 0 && ComboContaEnvio.SelectedIndex < 0)
                ComboContaEnvio.SelectedIndex = 0;
        }

        private void AbrirComposicao(Rascunho rascunho)
        {
            _rascunhoAtual = rascunho;
            AtualizarComboContasEnvio();
            int indiceConta = _estado.Contas.FindIndex(c => c.Id == rascunho.ContaId);
            if (indiceConta >= 0) ComboContaEnvio.SelectedIndex = indiceConta;
            CampoPara.Text = rascunho.Para;
            CampoCc.Text = rascunho.Cc;
            CampoAssunto.Text = rascunho.Assunto;
            CampoCorpo.Text = rascunho.Corpo;
            ListaAnexosComposicao.ItemsSource = rascunho.Anexos.ToList();
            TextoErroComposicao.Text = _estado.Contas.Count == 0
                ? "Voce ainda nao tem conta: o rascunho fica salvo, mas para enviar adicione uma conta em Ajustes."
                : "";
            TextoRascunho.Text = "Rascunho salvo automaticamente neste aparelho.";
            MostrarVista("composicao");
        }

        private void AoNovaMensagem(object remetente, RoutedEventArgs argumentos)
        {
            Rascunho rascunho = new Rascunho();
            if (_estado.Contas.Count > 0) rascunho.ContaId = _estado.Contas[0].Id;
            AbrirComposicao(rascunho);
        }

        private void AoResponder(object remetente, RoutedEventArgs argumentos)
        {
            if (_mensagemAberta == null) return;
            Rascunho rascunho = new Rascunho();
            rascunho.ContaId = _mensagemAberta.ContaId;
            rascunho.Para = _mensagemAberta.RemetenteEmail;
            rascunho.Assunto = _mensagemAberta.Assunto.StartsWith("Re:")
                ? _mensagemAberta.Assunto : "Re: " + _mensagemAberta.Assunto;
            rascunho.Corpo = "\n\n--- Em " +
                _mensagemAberta.DataUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm") + ", " +
                _mensagemAberta.RemetenteTexto + " escreveu:\n" +
                CitarTexto(_mensagemAberta.CorpoTexto);
            AbrirComposicao(rascunho);
        }

        private void AoEncaminhar(object remetente, RoutedEventArgs argumentos)
        {
            if (_mensagemAberta == null) return;
            Rascunho rascunho = new Rascunho();
            rascunho.ContaId = _mensagemAberta.ContaId;
            rascunho.Assunto = _mensagemAberta.Assunto.StartsWith("Fwd:")
                ? _mensagemAberta.Assunto : "Fwd: " + _mensagemAberta.Assunto;
            rascunho.Corpo = "\n\n--- Mensagem encaminhada ---\nDe: " +
                _mensagemAberta.RemetenteTexto + " <" + _mensagemAberta.RemetenteEmail + ">\n" +
                "Assunto: " + _mensagemAberta.Assunto + "\n\n" + _mensagemAberta.CorpoTexto;
            rascunho.Anexos = _mensagemAberta.Anexos
                .Where(a => !string.IsNullOrEmpty(a.ConteudoBase64)).ToList();
            AbrirComposicao(rascunho);
        }

        private static string CitarTexto(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return "";
            return "> " + texto.Replace("\r\n", "\n").Replace("\n", "\n> ");
        }

        private void AoEditarComposicao(object remetente, TextChangedEventArgs argumentos)
        {
            if (VistaComposicao.Visibility != Visibility.Visible) return;
            _temporizadorRascunho.Stop();
            _temporizadorRascunho.Start();
            TextoRascunho.Text = "Salvando rascunho...";
        }

        private void CapturarRascunhoDaTela()
        {
            if (_rascunhoAtual == null) return;
            if (VistaComposicao.Visibility != Visibility.Visible &&
                !_estado.Rascunhos.Any(r => r.Id == _rascunhoAtual.Id) &&
                string.IsNullOrEmpty(CampoPara.Text) && string.IsNullOrEmpty(CampoCorpo.Text))
                return;
            _rascunhoAtual.Para = CampoPara.Text ?? "";
            _rascunhoAtual.Cc = CampoCc.Text ?? "";
            _rascunhoAtual.Assunto = CampoAssunto.Text ?? "";
            _rascunhoAtual.Corpo = CampoCorpo.Text ?? "";
            int indice = ComboContaEnvio.SelectedIndex;
            if (indice >= 0 && indice < _estado.Contas.Count)
                _rascunhoAtual.ContaId = _estado.Contas[indice].Id;
            _rascunhoAtual.AtualizadoUtc = DateTime.UtcNow;
            _rascunhoAtual.Revisao = _estado.Revisao + 1;
        }

        private async Task SalvarRascunhoAutomaticoAsync()
        {
            if (_rascunhoAtual == null) return;
            CapturarRascunhoDaTela();
            bool vazio = string.IsNullOrWhiteSpace(_rascunhoAtual.Para) &&
                         string.IsNullOrWhiteSpace(_rascunhoAtual.Assunto) &&
                         string.IsNullOrWhiteSpace(_rascunhoAtual.Corpo) &&
                         _rascunhoAtual.Anexos.Count == 0;
            if (!vazio && !_estado.Rascunhos.Any(r => r.Id == _rascunhoAtual.Id))
                _estado.Rascunhos.Add(_rascunhoAtual);
            await SalvarAsync();
            TextoRascunho.Text = "Rascunho salvo as " + DateTime.Now.ToString("HH:mm:ss") +
                " neste aparelho. Pode fechar o app sem perder.";
        }

        private async void AoGuardarRascunho(object remetente, RoutedEventArgs argumentos)
        {
            await SalvarRascunhoAutomaticoAsync();
            AtualizarInicio();
            MostrarVista("inicio");
        }

        private async void AoDescartarRascunho(object remetente, RoutedEventArgs argumentos)
        {
            if (_rascunhoAtual != null)
            {
                FusaoEstado.RegistrarExclusao(_estado.RascunhosExcluidos,
                    _rascunhoAtual.Id, _estado.Revisao + 1);
                _estado.Rascunhos.RemoveAll(r => r.Id == _rascunhoAtual.Id);
            }
            _rascunhoAtual = null;
            await SalvarAsync();
            AtualizarInicio();
            MostrarVista("inicio");
        }

        private async void AoAnexar(object remetente, RoutedEventArgs argumentos)
        {
            if (_rascunhoAtual == null) return;
            try
            {
                FileOpenPicker seletor = new FileOpenPicker();
                seletor.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                seletor.FileTypeFilter.Add("*");
                IReadOnlyList<StorageFile> arquivos = await seletor.PickMultipleFilesAsync();
                foreach (StorageFile arquivo in arquivos)
                {
                    Windows.Storage.FileProperties.BasicProperties propriedades =
                        await arquivo.GetBasicPropertiesAsync();
                    if (propriedades.Size > 5 * 1024 * 1024)
                    {
                        TextoErroComposicao.Text = arquivo.Name + " passa de 5 MB e nao foi anexado neste aparelho.";
                        continue;
                    }
                    IBuffer buffer = await FileIO.ReadBufferAsync(arquivo);
                    byte[] bytes = new byte[buffer.Length];
                    using (DataReader leitor = DataReader.FromBuffer(buffer))
                        leitor.ReadBytes(bytes);
                    _rascunhoAtual.Anexos.Add(new Anexo
                    {
                        Nome = arquivo.Name,
                        TipoMime = string.IsNullOrEmpty(arquivo.ContentType)
                            ? "application/octet-stream" : arquivo.ContentType,
                        Tamanho = bytes.Length,
                        ConteudoBase64 = Convert.ToBase64String(bytes)
                    });
                }
                ListaAnexosComposicao.ItemsSource = _rascunhoAtual.Anexos.ToList();
                await SalvarRascunhoAutomaticoAsync();
            }
            catch (Exception excecao)
            {
                TextoErroComposicao.Text = "Nao consegui anexar: " + MensagemErro(excecao);
            }
        }

        // Enviar só marca como enviado após aceite do SMTP; rascunho e cópia
        // local seguem a mesma ordem de gravar e reler antes de publicar.
        private async void AoEnviar(object remetente, RoutedEventArgs argumentos)
        {
            CapturarRascunhoDaTela();
            int indice = ComboContaEnvio.SelectedIndex;
            if (indice < 0 || indice >= _estado.Contas.Count)
            {
                TextoErroComposicao.Text = "Adicione uma conta primeiro (Ajustes > Adicionar conta). O rascunho continua salvo.";
                await SalvarRascunhoAutomaticoAsync();
                return;
            }
            Conta conta = _estado.Contas[indice];
            if (Mime.ExtrairEnderecos(CampoPara.Text).Count == 0)
            {
                TextoErroComposicao.Text = "Confira o destinatario: preciso de um e-mail valido no campo Para.";
                return;
            }
            string segredo = _persistencia.LerSegredo(conta.Id);
            if (string.IsNullOrEmpty(segredo))
            {
                TextoErroComposicao.Text = "Sem senha no cofre do Windows para " + conta.Email +
                    ". Abra Ajustes > conta e salve a senha de aplicativo de novo.";
                return;
            }
            BotaoEnviar.IsEnabled = false;
            TextoErroComposicao.Text = "";
            TextoRascunho.Text = "Enviando com TLS por " + conta.ServidorEnvio + "...";
            try
            {
                List<string> registro = new List<string>();
                await Protocolos.EnviarSmtpAsync(conta, segredo, CampoPara.Text, CampoCc.Text,
                    CampoAssunto.Text, CampoCorpo.Text, _rascunhoAtual.Anexos, registro);

                Mensagem enviada = new Mensagem();
                enviada.ContaId = conta.Id;
                enviada.PastaServidor = Consistencia.PastaEnviadosLocais;
                enviada.Remetente = conta.Nome;
                enviada.RemetenteEmail = conta.Email;
                enviada.Destinatarios = CampoPara.Text;
                enviada.Assunto = string.IsNullOrEmpty(CampoAssunto.Text) ? "(sem assunto)" : CampoAssunto.Text;
                enviada.CorpoTexto = CampoCorpo.Text;
                enviada.CorpoBaixado = true;
                enviada.Lida = true;
                enviada.Anexos = _rascunhoAtual.Anexos;
                enviada.Previa = CampoCorpo.Text.Length > 140
                    ? CampoCorpo.Text.Substring(0, 140) : CampoCorpo.Text;
                Classificador.Aplicar(enviada, _estado);
                TocarMensagem(enviada, _estado);
                _estado.Mensagens.Add(enviada);
                Consistencia.Reparar(_estado);
                FusaoEstado.RegistrarExclusao(_estado.RascunhosExcluidos,
                    _rascunhoAtual.Id, _estado.Revisao + 1);
                _estado.Rascunhos.RemoveAll(r => r.Id == _rascunhoAtual.Id);
                _rascunhoAtual = null;
                await SalvarAsync();
                AtualizarInicio();
                TextoEstadoInicio.Text = "Mensagem enviada e aceita pelo servidor.";
                MostrarVista("inicio");
            }
            catch (Exception excecao)
            {
                TextoErroComposicao.Text = "Nao enviou. " + MensagemErro(excecao) +
                    " O rascunho continua salvo; corrija e toque em Enviar de novo.";
                await SalvarRascunhoAutomaticoAsync();
            }
            finally
            {
                BotaoEnviar.IsEnabled = true;
            }
        }

        // ---------------- conta ----------------

        private void AoAdicionarConta(object remetente, RoutedEventArgs argumentos)
        {
            _contaEmEdicao = null;
            PreencherConta(Presets.Criar("Gmail"));
            _preenchendoConta = true;
            ComboProvedor.SelectedIndex = 0;
            _preenchendoConta = false;
            TituloConta.Text = "Adicionar conta";
            BotaoExcluirConta.Visibility = Visibility.Collapsed;
            CampoDiagnostico.Text = "";
            TextoErroConta.Text = "";
            MostrarVista("conta");
        }

        private void AoTocarContaAjustes(object remetente, ItemClickEventArgs argumentos)
        {
            Conta conta = argumentos.ClickedItem as Conta;
            if (conta == null) return;
            _contaEmEdicao = conta;
            PreencherConta(conta);
            List<string> provedores = new List<string> { "Gmail", "Outlook", "Yahoo", "iCloud", "Manual" };
            int indice = provedores.IndexOf(conta.Provedor);
            _preenchendoConta = true;
            ComboProvedor.SelectedIndex = indice >= 0 ? indice : 4;
            _preenchendoConta = false;
            TituloConta.Text = "Conta " + conta.Email;
            BotaoExcluirConta.Visibility = Visibility.Visible;
            CampoDiagnostico.Text = string.IsNullOrEmpty(conta.UltimoErro)
                ? "" : "Ultimo erro registrado: " + conta.UltimoErro;
            TextoErroConta.Text = "";
            MostrarVista("conta");
        }

        private void PreencherConta(Conta conta)
        {
            _preenchendoConta = true;
            CampoNomeConta.Text = conta.Nome;
            CampoEmailConta.Text = conta.Email;
            CampoUsuarioConta.Text = conta.Usuario;
            CampoSenhaConta.Password = "";
            ComboProtocolo.SelectedIndex = conta.ProtocoloRecebimento == "pop3" ? 1 : 0;
            CampoServidorRecebimento.Text = conta.ServidorRecebimento;
            CampoPortaRecebimento.Text = conta.PortaRecebimento.ToString();
            InterruptorTlsRecebimento.IsOn = conta.TlsImplicitoRecebimento;
            CampoServidorEnvio.Text = conta.ServidorEnvio;
            CampoPortaEnvio.Text = conta.PortaEnvio.ToString();
            InterruptorTlsEnvio.IsOn = conta.TlsImplicitoEnvio;
            DicaSenha.Text = Presets.DicaSenha(conta.Provedor);
            _preenchendoConta = false;
        }


        private void AoMudarProvedor(object remetente, SelectionChangedEventArgs argumentos)
        {
            if (_preenchendoConta) return;
            string provedor = ComboProvedor.SelectedItem as string;
            if (string.IsNullOrEmpty(provedor)) return;
            Conta preset = Presets.Criar(provedor);
            // Preserva o que a pessoa já digitou.
            preset.Nome = CampoNomeConta.Text;
            preset.Email = CampoEmailConta.Text;
            preset.Usuario = CampoUsuarioConta.Text;
            PreencherConta(preset);
        }

        private Conta LerContaDaTela(out string erro)
        {
            erro = "";
            // Editar/diagnosticar trabalha numa cópia: nada muda no estado
            // antes de salvar, e diagnóstico não altera conta configurada.
            Conta conta = new Conta();
            if (_contaEmEdicao != null)
            {
                conta.Id = _contaEmEdicao.Id;
                conta.UltimaSincronizacaoUtc = _contaEmEdicao.UltimaSincronizacaoUtc;
                conta.UltimoErro = _contaEmEdicao.UltimoErro;
                conta.Revisao = _contaEmEdicao.Revisao;
            }
            conta.Provedor = ComboProvedor.SelectedItem as string ?? "Manual";
            conta.Nome = (CampoNomeConta.Text ?? "").Trim();
            conta.Email = (CampoEmailConta.Text ?? "").Trim();
            conta.Usuario = (CampoUsuarioConta.Text ?? "").Trim();
            if (string.IsNullOrEmpty(conta.Usuario)) conta.Usuario = conta.Email;
            conta.ProtocoloRecebimento = ComboProtocolo.SelectedIndex == 1 ? "pop3" : "imap";
            conta.ServidorRecebimento = (CampoServidorRecebimento.Text ?? "").Trim();
            conta.ServidorEnvio = (CampoServidorEnvio.Text ?? "").Trim();
            conta.TlsImplicitoRecebimento = InterruptorTlsRecebimento.IsOn;
            conta.TlsImplicitoEnvio = InterruptorTlsEnvio.IsOn;

            int porta;
            if (!int.TryParse(CampoPortaRecebimento.Text, out porta) || porta <= 0 || porta > 65535)
            {
                erro = "Porta de recebimento invalida. Use 993 (IMAP TLS), 995 (POP3 TLS) ou 143 com STARTTLS.";
                return null;
            }
            conta.PortaRecebimento = porta;
            if (!int.TryParse(CampoPortaEnvio.Text, out porta) || porta <= 0 || porta > 65535)
            {
                erro = "Porta de envio invalida. Use 465 (TLS) ou 587 com STARTTLS.";
                return null;
            }
            conta.PortaEnvio = porta;

            if (!conta.Email.Contains("@"))
            {
                erro = "Confira o e-mail: falta um endereco valido, por exemplo voce@provedor.com.";
                return null;
            }
            if (string.IsNullOrEmpty(conta.ServidorRecebimento) || string.IsNullOrEmpty(conta.ServidorEnvio))
            {
                erro = "Preencha os servidores de recebimento e envio, ou escolha um provedor na lista.";
                return null;
            }
            IdentidadeConta.AtualizarChave(conta);
            if (conta.PortaRecebimento == 110 || conta.PortaEnvio == 25)
            {
                erro = "Porta sem TLS nao e aceita. Use 993/995/465, ou 143/587 com STARTTLS exigido.";
                return null;
            }
            return conta;
        }

        private string SegredoDaTela(Conta conta)
        {
            string digitado = CampoSenhaConta.Password ?? "";
            if (!string.IsNullOrEmpty(digitado)) return digitado;
            return _persistencia.LerSegredo(conta.Id);
        }

        private async void AoDiagnosticar(object remetente, RoutedEventArgs argumentos)
        {
            string erro;
            Conta conta = LerContaDaTela(out erro);
            if (conta == null)
            {
                TextoErroConta.Text = erro;
                CampoDiagnostico.Text = "[FALHOU na configuracao] " + erro;
                return;
            }
            string segredo = SegredoDaTela(conta);
            if (string.IsNullOrEmpty(segredo))
            {
                TextoErroConta.Text = "Digite a senha de aplicativo para diagnosticar. Ela nao sai do aparelho.";
                CampoDiagnostico.Text = "[FALHOU na configuracao] " + TextoErroConta.Text;
                return;
            }
            BotaoDiagnosticar.IsEnabled = false;
            CampoDiagnostico.Text = "Diagnosticando com TLS, etapa por etapa...";
            try
            {
                CampoDiagnostico.Text = await Protocolos.DiagnosticarAsync(conta, segredo);
                TextoErroConta.Text = "";
            }
            catch (Exception excecao)
            {
                CampoDiagnostico.Text = "[FALHOU] " + MensagemErro(excecao);
            }
            finally
            {
                BotaoDiagnosticar.IsEnabled = true;
            }
        }

        private void AbrirContaExistente(Conta existente, string senhaDigitada,
            string aviso)
        {
            _contaEmEdicao = existente;
            PreencherConta(existente);
            List<string> provedores = new List<string>
                { "Gmail", "Outlook", "Yahoo", "iCloud", "Manual" };
            int indice = provedores.IndexOf(existente.Provedor);
            _preenchendoConta = true;
            ComboProvedor.SelectedIndex = indice >= 0 ? indice : 4;
            _preenchendoConta = false;
            if (!string.IsNullOrEmpty(senhaDigitada))
                CampoSenhaConta.Password = senhaDigitada;
            TituloConta.Text = "Conta " + existente.Email;
            BotaoExcluirConta.Visibility = Visibility.Visible;
            TextoErroConta.Text = aviso;
            AtualizarInicio();
            AplicarAjustesNaTela();
            MostrarVista("conta");
        }

        // Salvar conta relê e funde antes de criar, reconhece a mesma caixa e
        // confere exatamente uma conta da caixa antes de publicar tela e cofre.
        private async void AoSalvarConta(object remetente, RoutedEventArgs argumentos)
        {
            if (_salvandoConta) return;
            string erro;
            Conta conta = LerContaDaTela(out erro);
            if (conta == null)
            {
                TextoErroConta.Text = erro;
                return;
            }
            string senhaDigitada = CampoSenhaConta.Password ?? "";
            _salvandoConta = true;
            BotaoSalvarConta.IsEnabled = false;
            try
            {
                // Antes de criar qualquer conta, reler o espelho e fundir:
                // se a leitura falhar, não criar às cegas (era assim que
                // a mesma caixa duplicava com erro).
                try
                {
                    try
                    {
                        await _persistencia.RecarregarMesclandoAsync(_estado);
                    }
                    catch (Exception)
                    {
                        // Uma nova tentativa automatica (0.3.1): trava
                        // orfa/quarentena de processo morto nao pode
                        // exigir fechar/abrir como fluxo normal.
                        await Task.Delay(300);
                        await _persistencia.RecarregarMesclandoAsync(_estado);
                    }
                    Consistencia.Reparar(_estado);
                }
                catch (Exception)
                {
                    TextoErroConta.Text =
                        "Nao consegui reler o espelho local para " +
                        "confirmar se esta conta ja existe. Nada foi " +
                        "criado nem duplicado. Toque em Salvar conta " +
                        "de novo; nao desinstale, a conta e a " +
                        "credencial continuam neste aparelho.";
                    return;
                }

                Conta existente = IdentidadeConta.EncontrarExistente(
                    _estado, conta,
                    _contaEmEdicao == null ? null : _contaEmEdicao.Id);
                if (existente != null)
                {
                    AbrirContaExistente(existente, senhaDigitada,
                        "Conta ja configurada: " + existente.Email +
                        " ja esta neste aparelho. Abri a conta existente " +
                        "para editar; nada foi duplicado. Se a senha de " +
                        "aplicativo mudou, confira e toque em Salvar conta.");
                    return;
                }

                string segredo = senhaDigitada;
                if (string.IsNullOrEmpty(segredo) && _contaEmEdicao != null)
                    segredo = _persistencia.LerSegredo(_contaEmEdicao.Id);
                // Recuperacao so com credencial (0.3.1): uma unica
                // credencial orfa no cofre e adotada com o mesmo id;
                // senha digitada vazia reaproveita a guardada. Com
                // varias, nao adivinha qual e desta caixa.
                if (_contaEmEdicao == null &&
                    _persistencia.IdsCofreSemMetadados != null &&
                    _persistencia.IdsCofreSemMetadados.Count == 1)
                {
                    conta.Id = _persistencia.IdsCofreSemMetadados[0];
                    if (string.IsNullOrEmpty(segredo))
                        segredo = _persistencia.LerSegredo(conta.Id);
                }
                if (string.IsNullOrEmpty(segredo))
                {
                    TextoErroConta.Text = "Digite a senha de aplicativo. " +
                        Presets.DicaSenha(conta.Provedor);
                    return;
                }
                if (_contaEmEdicao != null) conta.Id = _contaEmEdicao.Id;
                IdentidadeConta.AtualizarChave(conta);

                // Candidato isolado: gravar, reler e conferir exatamente
                // uma conta desta caixa antes de publicar na tela/cofre.
                Estado candidato = FusaoEstado.Clonar(_estado);
                candidato.Contas.RemoveAll(c => c.Id == conta.Id);
                conta.Revisao = candidato.Revisao + 1;
                conta.AtualizadoUtc = DateTime.UtcNow;
                candidato.Contas.Add(conta);
                IdentidadeConta.NormalizarDuplicadas(candidato);
                try
                {
                    await _persistencia.SalvarAsync(candidato);
                }
                catch (Exception excecaoSalvar)
                {
                    try { await RecarregarAposRetomadaAsync(); }
                    catch (Exception) { }
                    Conta recuperada = IdentidadeConta.EncontrarExistente(
                        _estado, conta, null);
                    string mensagem =
                        "Nao consegui gravar a conta no espelho agora. " +
                        "Nada foi duplicado.";
                    if (recuperada != null)
                        AbrirContaExistente(recuperada, senhaDigitada,
                            mensagem + " A conta ja configurada foi " +
                            "recuperada do espelho e aberta para editar.");
                    else
                        TextoErroConta.Text = mensagem +
                            " Toque em Salvar conta de novo.";
                    return;
                }

                Estado relido = await _persistencia.CarregarAsync();
                List<Conta> mesmaCaixa = relido.Contas
                    .Where(c => IdentidadeConta.MesmaCaixa(c, conta)).ToList();
                if (mesmaCaixa.Count != 1)
                {
                    await RecarregarAposRetomadaAsync();
                    Conta recuperada = IdentidadeConta.EncontrarExistente(
                        _estado, conta, null);
                    if (recuperada != null)
                        AbrirContaExistente(recuperada, senhaDigitada,
                            "A releitura do espelho nao confirmou uma " +
                            "unica conta desta caixa; abri a existente " +
                            "sem duplicar. Toque em Salvar conta de novo.");
                    else
                        TextoErroConta.Text =
                            "A releitura do espelho nao confirmou a conta; " +
                            "nada foi duplicado. Toque em Salvar conta de novo.";
                    return;
                }
                conta = mesmaCaixa[0];

                if (!_persistencia.GuardarSegredo(conta.Id, segredo))
                {
                    await RecarregarAposRetomadaAsync();
                    Conta recuperada = IdentidadeConta.EncontrarExistente(
                        _estado, conta, null) ?? conta;
                    AbrirContaExistente(recuperada, senhaDigitada,
                        "A conta esta salva no espelho, mas o cofre do " +
                        "Windows nao confirmou a senha. Confira a senha " +
                        "de aplicativo e toque em Salvar conta de novo; " +
                        "nada foi duplicado.");
                    return;
                }

                await IsolamentoConta.ComEstadoAsync(() =>
                {
                    FusaoEstado.MesclarEm(_estado, relido);
                    Consistencia.Reparar(_estado);
                });
                try
                {
                    await _persistencia.RegistrarEventoAsync(
                        _contaEmEdicao == null
                            ? "conta-criada" : "conta-editada",
                        "", conta.Id, "conta-confirmada-no-espelho",
                        _estado.Revisao);
                }
                catch (Exception) { }
                CampoSenhaConta.Password = "";
                TextoSegundoPlano.Text =
                    await Sincronizacao.RegistrarTarefaAsync(_estado);
                _contaEmEdicao = _estado.Contas.First(c => c.Id == conta.Id);
                AtualizarInicio();
                AplicarAjustesNaTela();
                TextoEstadoInicio.Text = "Conta " + conta.Email +
                    " salva. Sincronizando...";
                MostrarVista("inicio");
                await SincronizarAsync(true);
            }
            finally
            {
                _salvandoConta = false;
                BotaoSalvarConta.IsEnabled = true;
            }
        }

        // Excluir é o único caminho que some com a conta: confirmação, lápide
        // gravada no registro e no espelho, e só então remoção da tela/cofre.
        private async void AoExcluirConta(object remetente, RoutedEventArgs argumentos)
        {
            if (_contaEmEdicao == null || _salvandoConta) return;
            Conta conta = _contaEmEdicao;
            MessageDialog confirmacao = new MessageDialog(
                "Excluir a conta " + conta.Email + " deste aparelho? " +
                "Mensagens locais dela somem do espelho. Nada e apagado no provedor.",
                "Excluir conta");
            confirmacao.Commands.Add(new UICommand("Excluir"));
            confirmacao.Commands.Add(new UICommand("Cancelar"));
            confirmacao.DefaultCommandIndex = 1;
            confirmacao.CancelCommandIndex = 1;
            IUICommand escolha = await confirmacao.ShowAsync();
            if (escolha == null || escolha.Label != "Excluir") return;

            _salvandoConta = true;
            BotaoExcluirConta.IsEnabled = false;
            try
            {
                await _persistencia.RecarregarMesclandoAsync(_estado);
                Consistencia.Reparar(_estado);
                List<Conta> grupo = _estado.Contas
                    .Where(c => IdentidadeConta.MesmaCaixa(c, conta)).ToList();
                if (grupo.Count == 0) grupo.Add(conta);
                HashSet<string> ids = new HashSet<string>(
                    grupo.Select(c => c.Id));

                Estado candidato = FusaoEstado.Clonar(_estado);
                long revisao = candidato.Revisao + 1;
                foreach (Conta doGrupo in grupo)
                    IdentidadeConta.RegistrarExclusao(candidato, doGrupo, revisao);
                foreach (Mensagem m in candidato.Mensagens
                             .Where(m => ids.Contains(m.ContaId)).ToList())
                {
                    FusaoEstado.RegistrarExclusao(candidato.MensagensExcluidas,
                        FusaoEstado.ChaveMensagem(m), revisao);
                    FusaoEstado.RegistrarExclusao(candidato.MensagensExcluidas,
                        m.IdLocal, revisao);
                }
                foreach (Rascunho r in candidato.Rascunhos
                             .Where(r => ids.Contains(r.ContaId)).ToList())
                    FusaoEstado.RegistrarExclusao(candidato.RascunhosExcluidos,
                        r.Id, revisao);
                candidato.Contas.RemoveAll(c => ids.Contains(c.Id));
                candidato.Pastas.RemoveAll(p => ids.Contains(p.ContaId));
                candidato.Mensagens.RemoveAll(m => ids.Contains(m.ContaId));
                candidato.Rascunhos.RemoveAll(r => ids.Contains(r.ContaId));

                await _persistencia.SalvarAsync(candidato);
                Estado relido = await _persistencia.CarregarAsync();
                if (relido.Contas.Any(c => IdentidadeConta.MesmaCaixa(c, conta)))
                {
                    TextoErroConta.Text =
                        "A releitura ainda mostra esta conta no espelho; " +
                        "a exclusao nao foi confirmada. Toque em Excluir " +
                        "de novo.";
                    await RecarregarAposRetomadaAsync();
                    return;
                }
                await IsolamentoConta.ComEstadoAsync(() =>
                {
                    FusaoEstado.MesclarEm(_estado, relido);
                    Consistencia.Reparar(_estado);
                });
                try
                {
                    await _persistencia.RegistrarEventoAsync(
                        "conta-excluida", "", conta.Id,
                        "exclusao-confirmada", _estado.Revisao);
                }
                catch (Exception) { }
                foreach (string id in ids) _persistencia.RemoverSegredo(id);
                _contaEmEdicao = null;
                AtualizarInicio();
                AplicarAjustesNaTela();
                TextoEstadoInicio.Text = "Conta " + conta.Email +
                    " removida deste aparelho. Nada foi apagado no provedor.";
                MostrarVista("inicio");
            }
            catch (Exception excecao)
            {
                TextoErroConta.Text =
                    "Nao consegui gravar a exclusao agora (" +
                    ConexaoSegura.Descrever(excecao) +
                    "). A conta continua configurada.";
                try { await RecarregarAposRetomadaAsync(); }
                catch (Exception) { }
            }
            finally
            {
                _salvandoConta = false;
                BotaoExcluirConta.IsEnabled = true;
            }
        }

        private void AoCopiarDiagnostico(object remetente, RoutedEventArgs argumentos)
        {
            string texto = CampoDiagnostico.Text ?? "";
            if (string.IsNullOrEmpty(texto))
                texto = "Diagnostico vazio: toque em Diagnosticar conexao primeiro.";
            DataPackage pacote = new DataPackage();
            pacote.SetText(texto);
            Clipboard.SetContent(pacote);
            TextoErroConta.Text = "Diagnostico copiado. Ele nao contem a senha; pode colar no chat.";
        }

        // ---------------- ajustes ----------------

        private void AplicarAjustesNaTela()
        {
            InterruptorSegundoPlano.IsOn = _estado.Ajustes.SincronizacaoSegundoPlano;
            ComboIntervaloSegundoPlano.SelectedIndex =
                _estado.Ajustes.IntervaloSegundoPlanoMinutos <= 15 ? 0 :
                _estado.Ajustes.IntervaloSegundoPlanoMinutos <= 30 ? 1 :
                _estado.Ajustes.IntervaloSegundoPlanoMinutos <= 60 ? 2 : 3;
            TextoDiagnosticoSincronizacao.Text =
                string.IsNullOrEmpty(_estado.DiagnosticoUltimaSincronizacao)
                    ? "Ainda nao sincronizou nesta versao."
                    : _estado.DiagnosticoUltimaSincronizacao;
            InterruptorNotificacoes.IsOn = _estado.Ajustes.Notificacoes;
            InterruptorMaximoProvedor.IsOn = _estado.Ajustes.EscopoMaximoProvedor;
            CampoTeto.Text = _estado.Ajustes.TetoPorPasta.ToString();
            CampoTetoSecundarias.Text = _estado.Ajustes.TetoPastasSecundarias.ToString();
            TextoRemetentesImagens.Text = "Permitidos: " +
                string.Join(", ", _estado.Ajustes.RemetentesImagensPermitidas.ToArray()) +
                " | Nunca: " +
                string.Join(", ", _estado.Ajustes.RemetentesImagensNegadas.ToArray());
            ListaContasAjustes.ItemsSource = _estado.Contas.ToList();
            TextoSobreEstado.Text = "Espelho local: " + _estado.Mensagens.Count + " mensagem(ns), " +
                _estado.Rascunhos.Count + " rascunho(s). " +
                (_persistencia.UltimoSalvamentoCifrado
                    ? "Ultimo salvamento cifrado pelo Windows (LOCAL=user)."
                    : "A cifra local ainda nao foi confirmada neste aparelho; senhas ficam so no cofre do Windows.");
            if (!string.IsNullOrEmpty(_persistencia.UltimoAviso))
                TextoSobreEstado.Text += " " + _persistencia.UltimoAviso;
        }

        private async void AoAlternarSegundoPlano(object remetente, RoutedEventArgs argumentos)
        {
            if (!_carregado) return;
            _estado.Ajustes.SincronizacaoSegundoPlano = InterruptorSegundoPlano.IsOn;
            _estado.Ajustes.Revisao = _estado.Revisao + 1;
            await SalvarAsync();
            TextoSegundoPlano.Text = await Sincronizacao.RegistrarTarefaAsync(_estado);
        }

        private async void AoMudarIntervaloSegundoPlano(object remetente, SelectionChangedEventArgs argumentos)
        {
            if (!_carregado) return;
            int[] intervalos = { 15, 30, 60, 120 };
            int indice = ComboIntervaloSegundoPlano.SelectedIndex;
            if (indice < 0 || indice >= intervalos.Length) return;
            _estado.Ajustes.IntervaloSegundoPlanoMinutos = intervalos[indice];
            _estado.Ajustes.Revisao = _estado.Revisao + 1;
            await SalvarAsync();
            TextoSegundoPlano.Text = await Sincronizacao.RegistrarTarefaAsync(_estado);
        }

        private async void AoRevogarImagens(object remetente, RoutedEventArgs argumentos)
        {
            _estado.Ajustes.RemetentesImagensPermitidas.Clear();
            _estado.Ajustes.RemetentesImagensNegadas.Clear();
            _estado.CacheImagens.Clear();
            _estado.Ajustes.Revisao = _estado.Revisao + 1;
            await SalvarAsync();
            AplicarAjustesNaTela();
            TextoEstadoAjustes.Text = "Permissoes e cache de imagens revogados.";
        }

        private async void AoAlternarNotificacoes(object remetente, RoutedEventArgs argumentos)
        {
            if (!_carregado) return;
            _estado.Ajustes.Notificacoes = InterruptorNotificacoes.IsOn;
            _estado.Ajustes.Revisao = _estado.Revisao + 1;
            await SalvarAsync();
        }

        private async void AoSalvarAjustes(object remetente, RoutedEventArgs argumentos)
        {
            int teto, secundarias;
            if (!int.TryParse(CampoTeto.Text, out teto) || teto < 10 || teto > 100000 ||
                !int.TryParse(CampoTetoSecundarias.Text, out secundarias) ||
                secundarias < 10 || secundarias > 100000)
            {
                TextoEstadoAjustes.Text = "Escopo invalido: use numeros entre 10 e 100000, ou ligue o maximo do provedor.";
                return;
            }
            _estado.Ajustes.TetoPorPasta = teto;
            _estado.Ajustes.TetoPastasSecundarias = secundarias;
            _estado.Ajustes.EscopoMaximoProvedor = InterruptorMaximoProvedor.IsOn;
            _estado.Ajustes.Revisao = _estado.Revisao + 1;
            await SalvarAsync();
            TextoEstadoAjustes.Text = "Ajustes salvos neste aparelho.";
            AplicarAjustesNaTela();
        }
    }
}
