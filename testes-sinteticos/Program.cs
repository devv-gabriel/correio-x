// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Testes sintéticos executáveis da 0.3.0 (armazenamento simulado).
// Compilam os arquivos puros reais da árvore; Persistência/App/Sincronização
// dependem de WinRT e são exercitados aqui pelo mesmo desenho (guarda ->
// gravar com opções -> reler) usando GuardaLeitura, GravadorEstado,
// CoalescedorSalvamento, RegistroContas, JournalTransacional e
// OrdemSincronizacao reais. Não prova nada no Lumia real: prova a lógica.
// Uso: dotnet run -c Release nesta pasta. Sai != 0 se algo falhar.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using CorreioX.Dominio;
using CorreioX.Servicos;

internal static class Program
{
    private static int _passou;
    private static int _falhou;

    private static void Conferir(bool condicao, string nome)
    {
        if (condicao) { _passou++; Console.WriteLine("ok    " + nome); }
        else { _falhou++; Console.WriteLine("FALHA " + nome); }
    }

    // Armazenamento simulado em memória, com contagem e falha de leitura.
    // Excecao generica estilo WinRT/.NET Native da foto do Lumia:
    // nao e IOException, so carrega HResult 0x800700B7.
    private sealed class ExcecaoWinRtSimulada : Exception
    {
        public ExcecaoWinRtSimulada()
            : base("Cannot create a file when that file already exists.")
        { HResult = unchecked((int)0x800700B7); }
    }

    private sealed class ArmazenamentoSimulado : IArmazenamentoLocal
    {
        public readonly Dictionary<string, DateTime> Modificados =
            new Dictionary<string, DateTime>();
        public readonly Dictionary<string, byte[]> Arquivos =
            new Dictionary<string, byte[]>();
        public readonly HashSet<string> FalharLeitura = new HashSet<string>();
        public int Gravacoes;
        public int Leituras;
        public int Renomeacoes;
        public int Apagamentos;

        public Task<byte[]> LerAsync(string nome)
        {
            Leituras++;
            if (FalharLeitura.Contains(nome))
                throw new UnauthorizedAccessException("acesso negado simulado");
            byte[] dados;
            return Task.FromResult(
                Arquivos.TryGetValue(nome, out dados) ? dados : null);
        }
        public Task GravarNovoAsync(string nome, byte[] dados)
        {
            if (Arquivos.ContainsKey(nome))
                throw new ExcecaoWinRtSimulada();
            Gravacoes++;
            Arquivos[nome] = dados;
            return Task.FromResult(0);
        }
        public Task RenomearAsync(string origem, string destino)
        {
            if (Arquivos.ContainsKey(destino))
                throw new ExcecaoWinRtSimulada();
            Renomeacoes++;
            Arquivos[destino] = Arquivos[origem];
            Arquivos.Remove(origem);
            return Task.FromResult(0);
        }
        public Task ApagarAsync(string nome)
        {
            if (Arquivos.Remove(nome)) Apagamentos++;
            return Task.FromResult(0);
        }
        public Task<bool> ExisteAsync(string nome)
        {
            return Task.FromResult(Arquivos.ContainsKey(nome));
        }
        public Task<DateTime?> ModificadoUtcAsync(string nome)
        {
            DateTime modificado;
            if (Modificados.TryGetValue(nome, out modificado))
                return Task.FromResult<DateTime?>(modificado);
            return Task.FromResult<DateTime?>(
                Arquivos.ContainsKey(nome) ? DateTime.UtcNow : (DateTime?)null);
        }
        public Task<List<string>> ListarAsync(string prefixo)
        {
            return Task.FromResult(Arquivos.Keys
                .Where(n => n.StartsWith(prefixo,
                    StringComparison.OrdinalIgnoreCase)).ToList());
        }
        public string Retrato()
        {
            return string.Join(";", Arquivos.OrderBy(p => p.Key)
                .Select(p => p.Key + "=" +
                    GravadorEstado.Assinatura(p.Value)).ToArray());
        }
    }

    private static CandidatoClassificado Cand(string nome,
        ClasseCandidato classe, bool fixo)
    {
        return new CandidatoClassificado
        { Nome = nome, Classe = classe, Fixo = fixo };
    }

    private static Conta ContaTeste(string id, string email)
    {
        Conta conta = new Conta
        {
            Id = id, Email = email, Usuario = email,
            ServidorRecebimento = "imap.exemplo.com",
            PortaRecebimento = 993, ProtocoloRecebimento = "imap",
            ServidorEnvio = "smtp.exemplo.com", PortaEnvio = 465,
            Revisao = 5
        };
        IdentidadeConta.AtualizarChave(conta);
        return conta;
    }

    private static byte[] Serializar<T>(T objeto)
    {
        DataContractJsonSerializer s = new DataContractJsonSerializer(typeof(T));
        using (MemoryStream fluxo = new MemoryStream())
        {
            s.WriteObject(fluxo, objeto);
            return fluxo.ToArray();
        }
    }

    private static T Desserializar<T>(byte[] bytes) where T : class
    {
        try
        {
            DataContractJsonSerializer s =
                new DataContractJsonSerializer(typeof(T));
            using (MemoryStream fluxo = new MemoryStream(bytes))
                return s.ReadObject(fluxo) as T;
        }
        catch (Exception) { return null; }
    }

    private static async Task Main()
    {
        GravadorEstado.Esperar = ms => Task.FromResult(0);
        TestarGuarda();
        await TestarGravacaoComQuarentena();
        await TestarLeituraFalhadaNaoGravaPorCima();
        await TestarJournalRotacao();
        await TestarCoalescedor();
        TestarProcessoMortoEConta();
        await TestarRetomadaSemDuplicar();
        TestarDuplicataELapide();
        TestarLoteEContagem();
        Testar030();
        await Testar031JaExisteERecuperacao();
        Console.WriteLine("---");
        Console.WriteLine(_passou + " passaram, " + _falhou + " falharam");
        Environment.Exit(_falhou == 0 ? 0 : 1);
    }

    private static void Testar030()
    {
        Conferir(LimitesSincronizacao.EscopoPasta(true,false,50,20,true)==long.MaxValue,
            "0.3 escopo maximo entrada");
        Conferir(LimitesSincronizacao.EscopoPasta(false,false,50,123,true)==long.MaxValue,
            "0.3 escopo maximo secundaria");
        Conferir(LimitesSincronizacao.EscopoPasta(false,false,50,123,false)==123,
            "0.3 secundaria configuravel");
        Conferir(LimitesSincronizacao.EscopoPasta(true,true,50,20,true)==20,
            "0.3 segundo plano leve retoma");
        Conferir(LimitesSincronizacao.LimiteEspelho(true,200L*1024*1024,400L*1024*1024)==500L*1024*1024,
            "0.3 limite por espaco livre com reserva");
        Ajustes ajustes=new Ajustes();
        Conferir(ImagensEmail.Decidir(ajustes,"a@x.com")==PermissaoImagens.Perguntar,
            "0.3 imagem pergunta por padrao");
        ImagensEmail.Registrar(ajustes,"A@x.com",true);
        Conferir(ImagensEmail.Decidir(ajustes,"a@x.com")==PermissaoImagens.Permitidas,
            "0.3 sempre deste remetente");
        ImagensEmail.Registrar(ajustes,"a@x.com",false);
        Conferir(ImagensEmail.Decidir(ajustes,"a@x.com")==PermissaoImagens.Negadas,
            "0.3 nunca vence e revoga permitido");
        string html="<p onclick=\"x()\">oi</p><script>alert(1)</script>"+
            "<form action=\"https://evil\"><input></form>"+
            "<a href=\"javascript:alert(1)\">x</a>"+
            "<img src=\"https://img.exemplo/a.png\">"+
            "<img src=\"cid:logo1\">";
        Conferir(ImagensEmail.ExtrairRemotas(html).Count==1,
            "0.3 extrai remota sem baixar");
        List<Anexo> anexos=new List<Anexo>{new Anexo{IdConteudo="logo1",
            TipoMime="image/png",ConteudoBase64="iVBORw=="}};
        string limpo=Mime.PrepararHtmlSeguro(html,anexos,
            new Dictionary<string,string>());
        Conferir(!limpo.Contains("script") && !limpo.Contains("onclick") &&
            !limpo.Contains("javascript:") && !limpo.Contains("https://img") &&
            limpo.Contains("data:image/png"),
            "0.3 html malicioso sanitizado, remota fora, cid dentro");
        Estado estado=new Estado();
        byte[] png=new byte[]{0x89,0x50,0x4E,0x47,1,2,3};
        ImagensEmail.GuardarCache(estado,"https://img.exemplo/a.png","image/png",png);
        string comCache=Mime.PrepararHtmlSeguro(html,anexos,
            ImagensEmail.MapaDataUri(estado));
        Conferir(comCache.Contains("data:image/png") &&
            !comCache.Contains("https://img"),
            "0.3 cache cifrado vira data uri sem rede no WebView");
        Conferir(!ImagensEmail.UrlRemotaAceitavel("https://user:pass@x/a.png"),
            "0.3 url com credencial recusada");
    }

    private static async Task Testar031JaExisteERecuperacao()
    {
        // Trava orfa recente (processo morto/tela apagada): leitura nao
        // falha com ja-existe e enxerga principal + quarentena valida.
        ArmazenamentoSimulado arm = new ArmazenamentoSimulado();
        arm.Arquivos[GravadorEstado.NomeTrava] =
            Encoding.UTF8.GetBytes("dono-morto");
        arm.Arquivos[GravadorEstado.NomePrincipal] =
            Encoding.UTF8.GetBytes("principal");
        arm.Arquivos[GravadorEstado.NomePrincipal + ".ilegivel-abc"] =
            Encoding.UTF8.GetBytes("conta-na-quarentena");
        List<GravadorEstado.CandidatoEstado> candidatos =
            await GravadorEstado.CarregarCandidatosAsync(arm);
        Conferir(candidatos.Any(c => c.Nome.EndsWith(".ilegivel-abc") &&
                Encoding.UTF8.GetString(c.Dados) == "conta-na-quarentena"),
            "0.3.1 leitura com trava orfa recupera quarentena");
        // Salvar repetido com trava orfa velha: remove e grava.
        arm.Modificados[GravadorEstado.NomeTrava] =
            DateTime.UtcNow.AddMinutes(-5);
        await GravadorEstado.SalvarAsync(arm,
            () => Task.FromResult(Encoding.UTF8.GetBytes("novo1")), null);
        await GravadorEstado.SalvarAsync(arm,
            () => Task.FromResult(Encoding.UTF8.GetBytes("novo2")), null);
        Conferir(Encoding.UTF8.GetString(
                arm.Arquivos[GravadorEstado.NomePrincipal]) == "novo2",
            "0.3.1 salvar repetido apos trava orfa");
        Conferir(arm.Arquivos.Keys.Any(n => n.Contains("preservado-") ||
                n.Contains(".ilegivel-")),
            "0.3.1 destino existente preservado, nao apagado");
        // Quarentena repetida da mesma evidencia ilegivel.
        OpcoesGravacao opcoes = new OpcoesGravacao();
        opcoes.RotacionarAntes.Add(GravadorEstado.NomeReserva);
        arm.Arquivos[GravadorEstado.NomeReserva] =
            Encoding.UTF8.GetBytes("reserva-ilegivel");
        await GravadorEstado.SalvarAsync(arm,
            () => Task.FromResult(Encoding.UTF8.GetBytes("novo3")), null,
            GravadorEstado.NomePrincipal, GravadorEstado.NomeReserva,
            GravadorEstado.PrefixoTemporario, GravadorEstado.NomeTrava,
            opcoes);
        arm.Arquivos[GravadorEstado.NomeReserva] =
            Encoding.UTF8.GetBytes("reserva-ilegivel-2");
        await GravadorEstado.SalvarAsync(arm,
            () => Task.FromResult(Encoding.UTF8.GetBytes("novo4")), null,
            GravadorEstado.NomePrincipal, GravadorEstado.NomeReserva,
            GravadorEstado.PrefixoTemporario, GravadorEstado.NomeTrava,
            opcoes);
        Conferir(arm.Arquivos.Keys.Count(n =>
                n.StartsWith(GravadorEstado.NomeReserva + ".ilegivel-")) >= 2,
            "0.3.1 quarentena repetida idempotente");
        // HTML tema escuro: claro/sem cor em cartao branco; texto
        // branco sem fundo em cartao escuro; remetente escuro respeitado.
        Conferir(Mime.FundoCartaoHtml("<p>oi</p>") == "#ffffff",
            "0.3.1 html sem cor legivel");
        Conferir(Mime.FundoCartaoHtml(
                "<body style=\"background:#fff;color:#000\">oi</body>") ==
            "#ffffff", "0.3.1 html claro legivel");
        Conferir(Mime.FundoCartaoHtml(
                "<p style=\"color:#ffffff\">oi</p>") == "#111111",
            "0.3.1 html texto branco sem fundo legivel");
        Conferir(Mime.FundoCartaoHtml(
                "<body style=\"background:#000;color:#fff\">oi</body>") ==
            "#ffffff", "0.3.1 html escuro do remetente respeitado");
        // Morte do processo: so o disco sobrevive. Novo armazenamento
        // com copia dos arquivos, nenhuma referencia ao estado em RAM.
        ArmazenamentoSimulado disco = new ArmazenamentoSimulado();
        foreach (KeyValuePair<string, byte[]> par in arm.Arquivos)
            disco.Arquivos[par.Key] = par.Value;
        List<GravadorEstado.CandidatoEstado> relidos =
            await GravadorEstado.CarregarCandidatosAsync(disco);
        Conferir(relidos.Any(c => c.Nome ==
                GravadorEstado.NomePrincipal && c.Dados != null),
            "0.3.1 recuperacao so do disco, nao da RAM");
    }

    private static void TestarGuarda()
    {
        // Uma cópia válida + outra ilegível: recupera, não recusa (a 0.2.8
        // recusava se principal OU reserva tivesse erro de leitura).
        DecisaoGuardaLeitura d = GuardaLeitura.Avaliar(new[]
        {
            Cand("principal", ClasseCandidato.Ilegivel, true),
            Cand("reserva", ClasseCandidato.Valido, true)
        }, false, "espelho");
        Conferir(d.PodeGravar && !d.Recusar &&
                 d.PreservarIlegiveis.Contains("principal"),
            "guarda: principal ilegivel + reserva valida grava e preserva");
        d = GuardaLeitura.Avaliar(new[]
        {
            Cand("principal", ClasseCandidato.Valido, true),
            Cand("reserva", ClasseCandidato.Ilegivel, true)
        }, false, "espelho");
        Conferir(d.PodeGravar && d.PreservarIlegiveis.Contains("reserva"),
            "guarda: principal valido + reserva ilegivel grava e preserva");
        d = GuardaLeitura.Avaliar(new[]
        {
            Cand("principal", ClasseCandidato.Ilegivel, true),
            Cand("reserva", ClasseCandidato.Ilegivel, true),
            Cand("tmp-1", ClasseCandidato.Valido, false)
        }, false, "espelho");
        Conferir(d.PodeGravar, "guarda: temporario valido fundivel grava");
        d = GuardaLeitura.Avaliar(new[]
        {
            Cand("principal", ClasseCandidato.Ilegivel, true),
            Cand("reserva", ClasseCandidato.Ilegivel, true)
        }, false, "espelho");
        Conferir(d.Recusar && !d.PodeGravar,
            "guarda: so evidencia ilegivel recusa");
        d = GuardaLeitura.Avaliar(new[]
        {
            Cand("principal", ClasseCandidato.Vazio, true)
        }, false, "espelho");
        Conferir(d.PodeGravar, "guarda: arquivo vazio sozinho nao bloqueia");
        d = GuardaLeitura.Avaliar(new[]
        {
            Cand("principal", ClasseCandidato.Vazio, true),
            Cand("reserva", ClasseCandidato.Ilegivel, true)
        }, false, "espelho");
        Conferir(d.Recusar, "guarda: vazio + ilegivel sem valida recusa");
        d = GuardaLeitura.Avaliar(new CandidatoClassificado[0], false, "x");
        Conferir(d.PodeGravar, "guarda: nenhuma copia (primeiro uso) grava");
        d = GuardaLeitura.Avaliar(new[]
        {
            Cand("principal", ClasseCandidato.Ilegivel, true)
        }, true, "espelho");
        Conferir(d.Recusar, "guarda: listagem falhou sem valida recusa");
        d = GuardaLeitura.Avaliar(new[]
        {
            Cand("principal", ClasseCandidato.Valido, true)
        }, true, "espelho");
        Conferir(d.PodeGravar && d.PreservarTemporarios,
            "guarda: listagem falhou com valida grava sem limpar temporarios");
    }

    private static async Task TestarGravacaoComQuarentena()
    {
        // Reserva ilegível + principal válido: reserva vai para quarentena,
        // principal antigo vira reserva, novo principal entra.
        ArmazenamentoSimulado arm = new ArmazenamentoSimulado();
        arm.Arquivos[GravadorEstado.NomePrincipal] =
            Encoding.UTF8.GetBytes("principal-bom");
        arm.Arquivos[GravadorEstado.NomeReserva] =
            Encoding.UTF8.GetBytes("reserva-ilegivel");
        arm.Arquivos[GravadorEstado.PrefixoTemporario + "velho.bin"] =
            Encoding.UTF8.GetBytes("temporario-ilegivel");
        OpcoesGravacao opcoes = new OpcoesGravacao();
        opcoes.PreservarIlegiveis.Add(GravadorEstado.NomeReserva);
        opcoes.PreservarIlegiveis.Add(
            GravadorEstado.PrefixoTemporario + "velho.bin");
        await GravadorEstado.SalvarAsync(arm,
            () => Task.FromResult(Encoding.UTF8.GetBytes("principal-novo")),
            null, GravadorEstado.NomePrincipal, GravadorEstado.NomeReserva,
            GravadorEstado.PrefixoTemporario, GravadorEstado.NomeTrava,
            opcoes);
        Conferir(Encoding.UTF8.GetString(
                arm.Arquivos[GravadorEstado.NomePrincipal]) == "principal-novo",
            "quarentena: principal novo gravado");
        Conferir(Encoding.UTF8.GetString(
                arm.Arquivos[GravadorEstado.NomeReserva]) == "principal-bom",
            "quarentena: reserva vira principal anterior bom");
        Conferir(arm.Arquivos.Keys.Any(n =>
                n.StartsWith(GravadorEstado.NomeReserva + ".ilegivel-")),
            "quarentena: reserva ilegivel preservada, nao apagada");
        Conferir(arm.Arquivos.Keys.Any(n => n.Contains(".ilegivel-") &&
                Encoding.UTF8.GetString(arm.Arquivos[n]) ==
                    "temporario-ilegivel"),
            "quarentena: temporario ilegivel preservado, nao apagado");

        // Principal ilegível + reserva válida: principal vira reserva
        // (evidência preservada), reserva válida fundida some só porque o
        // conteúdo dela já está nos bytes novos.
        arm = new ArmazenamentoSimulado();
        arm.Arquivos[GravadorEstado.NomePrincipal] =
            Encoding.UTF8.GetBytes("principal-ilegivel");
        arm.Arquivos[GravadorEstado.NomeReserva] =
            Encoding.UTF8.GetBytes("reserva-boa");
        await GravadorEstado.SalvarAsync(arm,
            () => Task.FromResult(Encoding.UTF8.GetBytes("fundido-novo")),
            null);
        Conferir(Encoding.UTF8.GetString(
                arm.Arquivos[GravadorEstado.NomeReserva]) ==
                    "principal-ilegivel",
            "quarentena: principal ilegivel preservado como reserva");

        // PreservarTemporarios: limpeza não toca temporário não visto.
        arm = new ArmazenamentoSimulado();
        arm.Arquivos[GravadorEstado.PrefixoTemporario + "orfao.bin"] =
            Encoding.UTF8.GetBytes("orfao");
        opcoes = new OpcoesGravacao { PreservarTemporarios = true };
        await GravadorEstado.SalvarAsync(arm,
            () => Task.FromResult(Encoding.UTF8.GetBytes("novo")),
            null, GravadorEstado.NomePrincipal, GravadorEstado.NomeReserva,
            GravadorEstado.PrefixoTemporario, GravadorEstado.NomeTrava,
            opcoes);
        Conferir(arm.Arquivos.ContainsKey(
                GravadorEstado.PrefixoTemporario + "orfao.bin"),
            "quarentena: listagem falhou nao limpa temporarios");
    }

    // Desenho da Persistência.SalvarAsync: guarda de espelho+registro
    // avaliada antes de gravar qualquer arquivo (inclusive journal);
    // recusando, nenhum byte muda.
    private static async Task TestarLeituraFalhadaNaoGravaPorCima()
    {
        string[] conjuntos =
        {
            GravadorEstado.NomePrincipal, "correiox-contas.bin",
            "correiox-journal.bin"
        };
        foreach (string principal in conjuntos)
        {
            ArmazenamentoSimulado arm = new ArmazenamentoSimulado();
            arm.Arquivos[principal] = Encoding.UTF8.GetBytes("evidencia");
            arm.Arquivos[principal.Replace(".bin", ".reserva")] =
                Encoding.UTF8.GetBytes("evidencia-reserva");
            string antes = arm.Retrato();
            DecisaoGuardaLeitura guarda = GuardaLeitura.Avaliar(new[]
            {
                Cand(principal, ClasseCandidato.Ilegivel, true),
                Cand(principal.Replace(".bin", ".reserva"),
                    ClasseCandidato.Ilegivel, true)
            }, false, principal);
            bool recusou = false;
            try
            {
                if (guarda.Recusar)
                    throw new ErroPersistencia("leitura", principal,
                        "recusado", "feche e abra", null);
                await GravadorEstado.SalvarAsync(arm,
                    () => Task.FromResult(Encoding.UTF8.GetBytes("novo")),
                    null);
            }
            catch (ErroPersistencia) { recusou = true; }
            Conferir(recusou && arm.Retrato() == antes,
                "leitura falhada nao grava por cima: " + principal);
        }
        // Guarda interna (produzirDados lança): temporário nem nasce.
        ArmazenamentoSimulado arm2 = new ArmazenamentoSimulado();
        arm2.Arquivos[GravadorEstado.NomePrincipal] =
            Encoding.UTF8.GetBytes("evidencia");
        string antes2 = arm2.Retrato();
        bool lancou = false;
        try
        {
            await GravadorEstado.SalvarAsync(arm2, () =>
            {
                throw new ErroPersistencia("leitura",
                    GravadorEstado.NomePrincipal, "recusado",
                    "feche e abra", null);
            }, null);
        }
        catch (ErroPersistencia) { lancou = true; }
        // Gravacoes conta só o arquivo de trava (removido ao sair);
        // nenhum temporário de dados nasce e o retrato não muda.
        Conferir(lancou && arm2.Retrato() == antes2 &&
                 arm2.Gravacoes <= 1,
            "guarda interna: recusa nao cria temporario nem toca arquivos");
    }

    private static async Task TestarJournalRotacao()
    {
        ArmazenamentoSimulado arm = new ArmazenamentoSimulado();
        arm.Arquivos["correiox-journal.bin"] =
            Encoding.UTF8.GetBytes("journal-ilegivel");
        arm.Arquivos["correiox-journal.reserva"] =
            Encoding.UTF8.GetBytes("journal-reserva-ilegivel");
        OpcoesGravacao opcoes = new OpcoesGravacao();
        opcoes.RotacionarAntes.Add("correiox-journal.bin");
        opcoes.RotacionarAntes.Add("correiox-journal.reserva");
        JournalEstado novo = new JournalEstado();
        JournalTransacional.Adicionar(novo, "journal-rotacionado", "", "",
            "evidencia-ilegivel-preservada-em-quarentena", 0);
        await GravadorEstado.SalvarAsync(arm,
            () => Task.FromResult(Serializar(novo)), null,
            "correiox-journal.bin", "correiox-journal.reserva",
            "correiox-journal.tmp-", "correiox-journal.trava", opcoes);
        Conferir(Desserializar<JournalEstado>(
                arm.Arquivos["correiox-journal.bin"]) != null,
            "journal: novo journal valido apos rotacao");
        Conferir(arm.Arquivos.Keys.Count(n => n.Contains(".ilegivel-")) == 2,
            "journal: evidencia ilegivel rotacionada para quarentena");
    }

    private static async Task TestarCoalescedor()
    {
        // Apagar a tela: EnteredBackground + Suspending concorrentes = 1.
        int saves = 0;
        TaskCompletionSource<bool> liberar = new TaskCompletionSource<bool>();
        CoalescedorSalvamento c = new CoalescedorSalvamento(async () =>
        {
            saves++;
            await liberar.Task;
        });
        Task eb = c.PedirCheckpointAsync();
        Task susp = c.PedirCheckpointAsync();
        liberar.SetResult(true);
        await Task.WhenAll(eb, susp);
        Conferir(saves == 1, "coalescedor: EnteredBackground+Suspending = 1 salvamento");
        // Suspending depois do checkpoint concluído, sem sujar: mesmo episódio.
        await c.PedirCheckpointAsync();
        Conferir(saves == 1, "coalescedor: Suspending apos checkpoint nao salva de novo");
        // Estado sujou (retomada/edição): próximo checkpoint salva.
        c.MarcarSujo();
        await c.PedirCheckpointAsync();
        Conferir(saves == 2, "coalescedor: estado sujo salva no proximo checkpoint");

        // Suspending sozinho salva.
        saves = 0;
        c = new CoalescedorSalvamento(() => { saves++; return Task.FromResult(0); });
        await c.PedirCheckpointAsync();
        Conferir(saves == 1, "coalescedor: Suspending sozinho salva");

        // Pedidos durante o salvamento: no máximo um seguinte.
        saves = 0;
        liberar = new TaskCompletionSource<bool>();
        bool primeira = true;
        c = new CoalescedorSalvamento(async () =>
        {
            saves++;
            if (primeira) { primeira = false; await liberar.Task; }
        });
        Task t1 = c.PedirSalvarAsync();
        Task t2 = c.PedirSalvarAsync();
        Task t3 = c.PedirSalvarAsync();
        c.MarcarSujo();
        liberar.SetResult(true);
        await Task.WhenAll(t1, t2, t3);
        Conferir(saves == 2,
            "coalescedor: pedidos durante salvamento geram um seguinte");
        // Salvamento antigo concluído não bloqueia estado novo.
        await c.PedirSalvarAsync();
        Conferir(saves == 3, "coalescedor: pedido novo apos conclusao salva");

        // Falha não bloqueia o próximo pedido.
        saves = 0;
        c = new CoalescedorSalvamento(() =>
        {
            saves++;
            if (saves == 1) throw new InvalidOperationException("falha");
            return Task.FromResult(0);
        });
        bool falhou = false;
        try { await c.PedirCheckpointAsync(); }
        catch (InvalidOperationException) { falhou = true; }
        await c.PedirCheckpointAsync();
        Conferir(falhou && saves == 2,
            "coalescedor: falha nao bloqueia proximo salvamento");
    }

    private static void TestarProcessoMortoEConta()
    {
        Conta conta = ContaTeste("conta1", "gabriel@exemplo.com");
        // Morto depois do registro, antes do espelho: registro recupera.
        Estado memoria = new Estado();
        memoria.Contas.Add(conta);
        RegistroContasEstado registro = RegistroContas.Extrair(memoria);
        Estado espelhoVelho = new Estado(); // sem conta
        RegistroContas.MesclarEm(espelhoVelho, registro);
        Conferir(espelhoVelho.Contas.Count == 1 &&
                 espelhoVelho.Contas[0].Email == "gabriel@exemplo.com",
            "processo morto: conta volta do registro separado");
        // Morto no meio da troca: principal ausente, reserva antiga,
        // temporário novo válido: fusão de todas as cópias mantém conta.
        Estado reserva = new Estado();
        reserva.Contas.Add(ContaTeste("conta1", "gabriel@exemplo.com"));
        Estado temporario = new Estado();
        temporario.Contas.Add(ContaTeste("conta1", "gabriel@exemplo.com"));
        temporario.Mensagens.Add(new Mensagem
        {
            ContaId = "conta1", PastaServidor = "INBOX",
            IdServidor = "10", CorpoBaixado = true
        });
        Estado fundido = FusaoEstado.Mesclar(reserva, temporario);
        IdentidadeConta.NormalizarDuplicadas(fundido);
        Conferir(fundido.Contas.Count == 1 && fundido.Mensagens.Count == 1,
            "processo morto: fusao reserva+temporario mantem conta e lote");
    }

    private static async Task TestarRetomadaSemDuplicar()
    {
        Estado publicado = new Estado();
        publicado.Contas.Add(ContaTeste("conta1", "gabriel@exemplo.com"));
        Estado gravado = null;
        Func<Estado, Task> gravar = e =>
        {
            gravado = FusaoEstado.Clonar(e);
            return Task.FromResult(0);
        };
        Func<Task<Estado>> reler = () =>
            Task.FromResult(FusaoEstado.Clonar(gravado));
        LoteSincronizacao lote = new LoteSincronizacao
        {
            ContaId = "conta1",
            Pasta = new Pasta
            {
                ContaId = "conta1", NomeServidor = "INBOX",
                NomeExibicao = "Caixa de entrada"
            },
            Mensagens = new List<Mensagem>
            {
                new Mensagem
                {
                    ContaId = "conta1", PastaServidor = "INBOX",
                    IdServidor = "10", CorpoBaixado = true,
                    Assunto = "oi", CorpoTexto = "corpo"
                }
            }
        };
        ResultadoConfirmacaoLote r1 = await OrdemSincronizacao.ConfirmarAsync(
            publicado, lote, gravar, reler);
        Conferir(r1.Novas == 1 && publicado.Mensagens.Count == 1 &&
                 publicado.Contas.Count == 1,
            "retomada: lote gravado, relido e publicado com conta presente");
        // Retomar o mesmo lote (processo morto depois de gravar): não duplica.
        LoteSincronizacao lote2 = new LoteSincronizacao
        {
            ContaId = "conta1",
            Pasta = lote.Pasta,
            Mensagens = new List<Mensagem>
            {
                new Mensagem
                {
                    ContaId = "conta1", PastaServidor = "INBOX",
                    IdServidor = "10", CorpoBaixado = true,
                    Assunto = "oi", CorpoTexto = "corpo"
                }
            }
        };
        ResultadoConfirmacaoLote r2 = await OrdemSincronizacao.ConfirmarAsync(
            publicado, lote2, gravar, reler);
        Conferir(r2.JaExistentes == 1 && publicado.Mensagens.Count == 1,
            "retomada: mesmo lote nao duplica");
        HashSet<string> completas = OrdemSincronizacao.CompletasLocais(
            publicado, "conta1", "INBOX");
        List<string> faltantes = OrdemSincronizacao.Faltantes(
            new[] { "10", "11" }, completas);
        Conferir(faltantes.Count == 1 && faltantes[0] == "11",
            "retomada: faltantes excluem ja completas");
    }

    private static void TestarDuplicataELapide()
    {
        Estado estado = new Estado();
        estado.Contas.Add(ContaTeste("a1", "Gabriel@Exemplo.com"));
        estado.Contas.Add(ContaTeste("a2", " gabriel@exemplo.com "));
        IdentidadeConta.NormalizarDuplicadas(estado);
        Conferir(estado.Contas.Count == 1,
            "duplicata: mesma caixa vira uma conta so");
        // Lápide explícita vence cópia antiga: não ressuscita.
        Conta conta = estado.Contas[0];
        IdentidadeConta.RegistrarExclusao(estado, conta, estado.Revisao + 10);
        Estado copiaAntiga = new Estado();
        copiaAntiga.Contas.Add(ContaTeste(conta.Id, conta.Email));
        Estado fundido = FusaoEstado.Mesclar(estado, copiaAntiga);
        IdentidadeConta.NormalizarDuplicadas(fundido);
        Conferir(!fundido.Contas.Any(c =>
                IdentidadeConta.MesmaCaixa(c, conta)),
            "duplicata: lapide nao deixa conta excluida voltar");
    }

    private static void TestarLoteEContagem()
    {
        Conferir(!LimitesSincronizacao.DeveConfirmarLote(false, 14, 1000, 1),
            "lote: 14 pequenas em primeiro plano ainda agrupa");
        Conferir(LimitesSincronizacao.DeveConfirmarLote(false, 15, 1000, 1),
            "lote: 15 confirma em primeiro plano");
        Conferir(LimitesSincronizacao.DeveConfirmarLote(true, 5, 1000, 1),
            "lote: 5 confirma em segundo plano (antes 2)");
        Conferir(LimitesSincronizacao.DeveConfirmarLote(false, 5,
                LimitesSincronizacao.BytesSuavesPorLote, 1),
            "lote: bytes suaves confirma cedo");
        Conferir(LimitesSincronizacao.DeveConfirmarLote(true, 1, 1000, 9),
            "lote: tempo esgotado em segundo plano confirma o baixado");

        // Contagem de gravações de arquivo para 50 mensagens pequenas.
        // Modelo antigo (0.2.7): lote 5/2; por lote: journal baixado (1) +
        // journal gravado/relido/publicado agrupado (1) + salvamento com
        // journal iniciado/registro/espelho-gravado (3) + registro (1) +
        // espelho (1) = 7 gravações; releitura completa abria
        // espelho+registro+journal (principal/reserva/temporários).
        // Modelo novo (0.3.0): lote adaptativo real (DeveConfirmarLote);
        // por lote: journal (2) + salvamento journal iniciado/gravado (2)
        // + registro só se conta mudou (0 neste cenário) + espelho (1)
        // = 5; releitura leve abre só o principal (1 arquivo).
        Func<bool, int, int> lotesAntigo = (bg, total) =>
            (int)Math.Ceiling(total / (double)(bg ? 2 : 5));
        Func<bool, int, int> lotesNovo = (bg, total) =>
        {
            int lotes = 0, noLote = 0;
            for (int i = 0; i < total; i++)
            {
                noLote++;
                if (LimitesSincronizacao.DeveConfirmarLote(
                        bg, noLote, noLote * 20L * 1024, 0))
                {
                    lotes++;
                    noLote = 0;
                }
            }
            if (noLote > 0) lotes++;
            return lotes;
        };
        int antigoFg = lotesAntigo(false, 50) * 7;
        int novoFg = lotesNovo(false, 50) * 5;
        int antigoBg = lotesAntigo(true, 50) * 7;
        int novoBg = lotesNovo(true, 50) * 5;
        Console.WriteLine("contagem 50 msgs primeiro plano: antigo " +
            antigoFg + " gravacoes em " + lotesAntigo(false, 50) +
            " lotes; novo " + novoFg + " em " + lotesNovo(false, 50) +
            " lotes");
        Console.WriteLine("contagem 50 msgs segundo plano: antigo " +
            antigoBg + " gravacoes em " + lotesAntigo(true, 50) +
            " lotes; novo " + novoBg + " em " + lotesNovo(true, 50) +
            " lotes");
        Conferir(novoFg < antigoFg && novoBg < antigoBg,
            "contagem: gravacoes por 50 mensagens caem nos dois modos");

        // Assinatura do registro: lote de mensagens não muda; conta muda.
        Estado estado = new Estado();
        estado.Contas.Add(ContaTeste("c1", "a@exemplo.com"));
        string antes = RegistroContas.AssinaturaConteudo(
            RegistroContas.Extrair(estado));
        estado.Mensagens.Add(new Mensagem { ContaId = "c1" });
        string depoisLote = RegistroContas.AssinaturaConteudo(
            RegistroContas.Extrair(estado));
        estado.Contas[0].UltimoErro = "falhou";
        string depoisConta = RegistroContas.AssinaturaConteudo(
            RegistroContas.Extrair(estado));
        Conferir(antes == depoisLote && antes != depoisConta,
            "registro: assinatura ignora lote e detecta mudanca de conta");
    }
}
