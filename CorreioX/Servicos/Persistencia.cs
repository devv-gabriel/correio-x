// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: persistência local cifrada e recuperável: espelho, registro
// separado de contas, journal e cofre de senha.
// Entradas: Estado em memória, candidatos em disco
// (principal/reserva/temporários) e segredo só para o PasswordVault.
// Saídas: Estado carregado fundindo todas as cópias válidas, salvamento em
// duas etapas e diagnóstico sem segredo.
// Invariantes: registro de contas grava antes do espelho grande; leitura
// falha nunca vira estado vazio silencioso.
// Limites: cifra é DataProtectionProvider LOCAL=user do Windows; senha nunca
// entra em arquivo, journal ou diagnóstico.
// Falhas: cópia ilegível é evidência de recuperação, não “nenhuma conta”;
// cifra que não confere na ida e volta não grava nada.
//
// Persistência local atômica e recuperável. O estado (mensagens, rascunhos,
// ajustes) e cifrado com DataProtectionProvider LOCAL=user do Windows;
// a senha fica somente no PasswordVault, nunca neste arquivo.
//
// A troca do arquivo e feita por GravadorEstado (GravacaoAtomica.cs):
// trava entre tela/sincronização/segundo plano, temporário único,
// renomear somente para destino ausente e reserva com o estado
// anterior bom. Até a 0.2.0 o salvamento usava temporário fixo sem
// trava e ReplaceExisting sobre destino existente, o que no Lumia
// gerava acesso negado (0x80070005) com salvamentos concorrentes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public sealed class Persistencia
    {
        private const string RecursoCofre = "CorreioX";
        // Registro pequeno e separado das contas (0.2.7): sobrevive a
        // processo morto mesmo se o espelho grande ficar ilegível.
        public const string NomeRegistroContas = "correiox-contas.bin";
        public const string NomeRegistroReserva = "correiox-contas.reserva";
        public const string PrefixoRegistroTemporario = "correiox-contas.tmp-";
        private const string NomeRegistroTrava = "correiox-contas.trava";
        public const string NomeJournal = "correiox-journal.bin";
        public const string NomeJournalReserva = "correiox-journal.reserva";
        public const string PrefixoJournalTemporario = "correiox-journal.tmp-";
        private const string NomeJournalTrava = "correiox-journal.trava";
        private static bool _recuperacaoJournalRegistrada;

        private readonly ArmazenamentoWinRt _armazenamento = new ArmazenamentoWinRt();
        // Assinatura do principal na última leitura/salvamento desta
        // instância; null = ainda não leu, "" = não existia.
        private string _assinaturaPrincipal;

        public bool UltimoSalvamentoCifrado { get; private set; }
        public string UltimoAviso { get; private set; }
        // Contagens da última fusão/recuperação, sem conteúdo nem senha.
        public string UltimoDiagnosticoRecuperacao { get; private set; }
        // Verdadeiro quando alguma cópia existia mas não pode ser lida/
        // decifrada, ou há credencial no cofre sem metadados de conta:
        // nesse caso "nenhuma conta" é proibido: é recuperação.
        public bool LeituraIncompleta { get; private set; }
        public bool EvidenciaContaSemMetadados { get; private set; }
        public string UltimoResumoJournal { get; private set; }

        // Abertura funde espelho e registro de contas de todas as cópias
        // válidas; conta em qualquer cópia volta e falha de leitura é sinalizada.
        /// <summary>
        /// Carrega fundindo principal, reserva e temporários válidos do
        /// espelho E do registro separado de contas. Conta que existe em
        /// qualquer cópia válida volta; leitura falha nunca vira estado
        /// vazio silencioso (LeituraIncompleta/Evidencia... avisam).
        /// </summary>
        public async Task<Estado> CarregarAsync()
        {
            UltimoAviso = "";
            LeituraIncompleta = false;
            EvidenciaContaSemMetadados = false;
            List<GravadorEstado.CandidatoEstado> candidatos =
                await GravadorEstado.CarregarCandidatosAsync(_armazenamento);
            List<GravadorEstado.CandidatoEstado> candidatosRegistro =
                await GravadorEstado.CarregarCandidatosAsync(_armazenamento,
                    NomeRegistroContas, NomeRegistroReserva,
                    PrefixoRegistroTemporario, NomeRegistroTrava);
            ResultadoFusao fusao = await FundirTudoAsync(candidatos,
                candidatosRegistro, null);
            Estado fundido = fusao.Estado;
            byte[] principal = null;
            foreach (GravadorEstado.CandidatoEstado candidato in candidatos)
                if (candidato.Nome == GravadorEstado.NomePrincipal)
                    principal = candidato.Dados;
            _assinaturaPrincipal = GravadorEstado.Assinatura(principal);
            JournalEstado journal = await CarregarJournalAsync();
            UltimoResumoJournal =
                JournalTransacional.ResumoRecuperacao(journal);
            UltimoDiagnosticoRecuperacao =
                (UltimoDiagnosticoRecuperacao ?? "") + " " +
                UltimoResumoJournal;
            if (JournalTransacional.OperacoesIncompletas(journal).Count > 0)
            {
                LeituraIncompleta = true;
                if (fundido.Contas.Count > 0)
                    UltimoAviso = UltimoResumoJournal;
                if (!_recuperacaoJournalRegistrada)
                {
                    _recuperacaoJournalRegistrada = true;
                    try
                    {
                        await RegistrarEventoAsync("recuperacao", "",
                            "", "contas=" + fundido.Contas.Count +
                            "; mensagens=" + fundido.Mensagens.Count +
                            "; rascunhos=" + fundido.Rascunhos.Count,
                            fundido.Revisao);
                    }
                    catch (Exception) { }
                }
            }
            // Migração/reparo: conta vinda do espelho antigo ganha
            // registro separado já na abertura, sem esperar sincronizar.
            // Falha aqui não esconde a conta recuperada.
            RegistroContasEstado registroAtual =
                await FundirRegistroAsync(candidatosRegistro);
            if ((fundido.Contas.Count > 0 ||
                 fundido.ContasExcluidas.Count > 0) &&
                !RegistroContas.ContemTodas(registroAtual, fundido))
            {
                try { await SalvarRegistroContasAsync(fundido); }
                catch (Exception excecaoRegistro)
                {
                    LeituraIncompleta = true;
                    UltimoAviso = "Conta recuperada do espelho local; " +
                        "nao consegui gravar o registro separado de " +
                        "contas agora (" + excecaoRegistro.Message +
                        "). Nao adicione a conta de novo.";
                }
            }
            return fundido;
        }

        /// <summary>Recarrega do disco fundindo no estado em memória.</summary>
        public async Task RecarregarMesclandoAsync(Estado estado)
        {
            Estado disco = await CarregarAsync();
            // Publicação sob trava curta: retomada nunca muta as listas
            // no meio de sincronização/salvamento concorrente.
            await IsolamentoConta.ComEstadoAsync(() =>
            {
                FusaoEstado.MesclarEm(estado, disco);
                Consistencia.Reparar(estado);
            });
        }

        private sealed class ResultadoFusao
        {
            public Estado Estado;
            public int Invalidos;
        }

        private async Task<ResultadoFusao> FundirTudoAsync(
            List<GravadorEstado.CandidatoEstado> candidatos,
            List<GravadorEstado.CandidatoEstado> candidatosRegistro,
            Estado memoria)
        {
            ResultadoFusao fusao = await FundirCandidatosAsync(
                candidatos, memoria);
            Estado fundido = fusao.Estado;
            int invalidos = fusao.Invalidos;
            int contasAntesRegistro = fundido.Contas.Count;
            ResultadoRegistro resultadoRegistro =
                await FundirRegistroCompletoAsync(candidatosRegistro);
            RegistroContasEstado registro = resultadoRegistro.Registro;
            invalidos += resultadoRegistro.Invalidos;
            if (registro != null)
                RegistroContas.MesclarEm(fundido, registro);
            fundido.GarantirListas();
            IdentidadeConta.NormalizarDuplicadas(fundido);
            if (fundido.Contas.Count > contasAntesRegistro)
                UltimoAviso = "Recuperei " + fundido.Contas.Count +
                    " conta(s) do registro separado de contas; " +
                    "mensagens ja confirmadas continuam no espelho.";
            // Credencial no cofre sem metadados: houve conta neste
            // aparelho. Não inventa endereço/servidor, mas também não
            // publica "nenhuma conta" como se nada tivesse existido.
            List<string> idsCofre = ListarIdsCofre();
            EvidenciaContaSemMetadados = idsCofre.Any(id =>
                !fundido.Contas.Any(c => c.Id == id));
            if (invalidos > 0 || EvidenciaContaSemMetadados)
                LeituraIncompleta = true;
            if (fundido.Contas.Count == 0 && LeituraIncompleta)
                UltimoAviso = "Nao consegui confirmar as contas no " +
                    "armazenamento local (copia ilegivel ou credencial " +
                    "no cofre sem metadados). Nao adicione a conta de " +
                    "novo ainda; feche e abra o app.";
            UltimoDiagnosticoRecuperacao =
                (UltimoDiagnosticoRecuperacao ?? "") +
                " Registro de contas: " +
                (registro == null ? 0 : registro.Contas.Count) +
                " conta(s); cofre: " + idsCofre.Count +
                " credencial(is); leitura incompleta: " +
                (LeituraIncompleta ? "sim" : "nao") + ".";
            return new ResultadoFusao
            {
                Estado = fundido, Invalidos = invalidos
            };
        }

        private sealed class ResultadoRegistro
        {
            public RegistroContasEstado Registro;
            public int Invalidos;
        }

        private async Task<RegistroContasEstado> FundirRegistroAsync(
            List<GravadorEstado.CandidatoEstado> candidatos)
        {
            ResultadoRegistro resultado =
                await FundirRegistroCompletoAsync(candidatos);
            return resultado.Registro;
        }

        private async Task<ResultadoRegistro> FundirRegistroCompletoAsync(
            List<GravadorEstado.CandidatoEstado> candidatos)
        {
            int invalidos = 0;
            RegistroContasEstado fundido = null;
            foreach (GravadorEstado.CandidatoEstado candidato in candidatos)
            {
                if (!string.IsNullOrEmpty(candidato.ErroLeitura) ||
                    candidato.Dados == null || candidato.Dados.Length == 0)
                {
                    invalidos++;
                    continue;
                }
                byte[] claros = await TentarDecifrarAsync(candidato.Dados);
                RegistroContasEstado registro =
                    DesserializarRegistro(claros ?? candidato.Dados);
                if (registro == null) { invalidos++; continue; }
                registro.GarantirListas();
                fundido = fundido == null
                    ? RegistroContas.Clonar(registro)
                    : RegistroContas.Mesclar(fundido, registro);
            }
            return new ResultadoRegistro
            {
                Registro = fundido, Invalidos = invalidos
            };
        }

        private async Task<ResultadoFusao> FundirCandidatosAsync(
            List<GravadorEstado.CandidatoEstado> candidatos, Estado memoria)
        {
            Estado fundido = memoria == null ? new Estado() : FusaoEstado.Clonar(memoria);
            Dictionary<string, string> aliases = new Dictionary<string, string>();
            RegistrarAliases(fundido, aliases);
            int validos = 0;
            int invalidos = 0;
            List<string> nomesValidos = new List<string>();
            foreach (GravadorEstado.CandidatoEstado candidato in candidatos)
            {
                if (!string.IsNullOrEmpty(candidato.ErroLeitura) ||
                    candidato.Dados == null || candidato.Dados.Length == 0)
                {
                    invalidos++;
                    continue;
                }
                byte[] claros = await TentarDecifrarAsync(candidato.Dados);
                Estado estado = Desserializar(claros ?? candidato.Dados);
                if (estado == null) { invalidos++; continue; }
                estado.GarantirListas();
                RegistrarAliases(estado, aliases);
                FusaoEstado.MesclarEm(fundido, estado);
                validos++;
                nomesValidos.Add(candidato.Nome);
            }
            fundido.GarantirListas();
            IdentidadeConta.NormalizarDuplicadas(fundido);
            MigrarSegredosDuplicatas(aliases, fundido);
            UltimoDiagnosticoRecuperacao =
                "Recuperacao do espelho: " + validos + " copia(s) valida(s) fundida(s)" +
                (invalidos > 0 ? ", " + invalidos + " copia(s) ilegivel(is) ignorada(s)" : "") +
                "; contas " + fundido.Contas.Count +
                ", mensagens " + fundido.Mensagens.Count +
                ", rascunhos " + fundido.Rascunhos.Count +
                ", revisao " + fundido.Revisao + ".";
            if (validos > 1)
                UltimoAviso = "Fundi " + validos +
                    " copias do espelho local sem descartar conta, mensagem ou rascunho.";
            else if (validos == 1 && nomesValidos[0] != GravadorEstado.NomePrincipal)
                UltimoAviso = "Recuperei o espelho de copia de reserva/interrompida.";
            return new ResultadoFusao
            {
                Estado = fundido, Invalidos = invalidos
            };
        }

        private static void RegistrarAliases(Estado estado,
            Dictionary<string, string> aliases)
        {
            if (estado == null) return;
            estado.GarantirListas();
            foreach (IdentidadeConta.Grupo grupo in
                     IdentidadeConta.Agrupar(estado.Contas, estado.ContasExcluidas))
            {
                if (grupo.Sobrevivente == null) continue;
                foreach (Conta conta in grupo.Contas)
                    if (conta.Id != grupo.Sobrevivente.Id)
                        aliases[conta.Id] = grupo.Sobrevivente.Id;
            }
        }

        // Credencial da duplicata antiga migra para a sobrevivente se
        // ela ainda não tiver senha no cofre; nunca sobrescreve a dela.
        private void MigrarSegredosDuplicatas(
            Dictionary<string, string> aliases, Estado fundido)
        {
            foreach (KeyValuePair<string, string> par in aliases)
            {
                if (!fundido.Contas.Any(c => c.Id == par.Value)) continue;
                if (!string.IsNullOrEmpty(LerSegredo(par.Value))) continue;
                string segredo = LerSegredo(par.Key);
                if (!string.IsNullOrEmpty(segredo) &&
                    GuardarSegredo(par.Value, segredo))
                    RemoverSegredo(par.Key);
            }
        }

        // Salvamento em duas etapas duráveis: registro de contas primeiro,
        // espelho grande depois, fundindo com o disco dentro de cada trava.
        /// <summary>
        /// Salva em duas etapas duráveis: primeiro o registro pequeno de
        /// contas/lápides, depois o espelho grande. Processo morto entre
        /// as etapas, durante a troca ou na suspensão nunca apaga conta:
        /// a abertura funde registro + principal + reserva + temporários.
        /// Retrato velho nunca sobrescreve entidade mais nova.
        /// </summary>
        public async Task SalvarAsync(Estado estado)
        {
            Estado memoria = await IsolamentoConta.ComEstadoAsync(
                () => FusaoEstado.Clonar(estado));
            string operacao = Guid.NewGuid().ToString("N");
            await RegistrarEventoAsync("salvamento-iniciado", operacao,
                "", "contas=" + memoria.Contas.Count +
                "; mensagens=" + memoria.Mensagens.Count +
                "; rascunhos=" + memoria.Rascunhos.Count,
                memoria.Revisao);
            // Etapa 1: registro de contas com tudo que memória+disco tem.
            Estado baseRegistro = await CarregarFundindoMemoriaAsync(memoria);
            await SalvarRegistroContasAsync(baseRegistro);
            await RegistrarEventoAsync("registro-contas-gravado", operacao,
                "", "contas=" + baseRegistro.Contas.Count,
                baseRegistro.Revisao);
            // Etapa 2: espelho grande, fundindo de novo dentro da trava
            // (outra sincronização pode ter gravado entre as etapas).
            Estado fundido = null;
            string novaAssinatura = await GravadorEstado.SalvarAsync(_armazenamento,
                async () =>
                {
                    List<GravadorEstado.CandidatoEstado> candidatos =
                        await LerCandidatosDiretoAsync(
                            GravadorEstado.NomePrincipal,
                            GravadorEstado.NomeReserva,
                            GravadorEstado.PrefixoTemporario);
                    List<GravadorEstado.CandidatoEstado> candidatosRegistro =
                        await LerCandidatosDiretoAsync(NomeRegistroContas,
                            NomeRegistroReserva, PrefixoRegistroTemporario);
                    ResultadoFusao fusao = await FundirTudoAsync(
                        candidatos, candidatosRegistro, memoria);
                    fundido = fusao.Estado;
                    Consistencia.Reparar(fundido);
                    fundido.Revisao = fundido.Revisao + 1;
                    fundido.AtualizadoUtc = DateTime.UtcNow;
                    fundido.VersaoEstado = 6;
                    byte[] claros = Serializar(fundido);
                    return await CifrarAsync(claros,
                        GravadorEstado.NomePrincipal);
                },
                null);
            _assinaturaPrincipal = novaAssinatura;
            await RegistrarEventoAsync("espelho-gravado", operacao, "",
                "contas=" + (fundido == null ? 0 : fundido.Contas.Count) +
                "; mensagens=" +
                (fundido == null ? 0 : fundido.Mensagens.Count),
                fundido == null ? memoria.Revisao : fundido.Revisao);
            if (fundido != null)
            {
                await IsolamentoConta.ComEstadoAsync(() =>
                {
                    FusaoEstado.MesclarEm(estado, fundido);
                    Consistencia.Reparar(estado);
                });
            }
        }

        private async Task<Estado> CarregarFundindoMemoriaAsync(Estado memoria)
        {
            List<GravadorEstado.CandidatoEstado> candidatos =
                await GravadorEstado.CarregarCandidatosAsync(_armazenamento);
            List<GravadorEstado.CandidatoEstado> candidatosRegistro =
                await GravadorEstado.CarregarCandidatosAsync(_armazenamento,
                    NomeRegistroContas, NomeRegistroReserva,
                    PrefixoRegistroTemporario, NomeRegistroTrava);
            ResultadoFusao fusao = await FundirTudoAsync(candidatos,
                candidatosRegistro, memoria);
            return fusao.Estado;
        }

        /// <summary>
        /// Grava o registro separado fundindo, dentro da trava dele, com
        /// principal/reserva/temporários já existentes. Exclusão
        /// explícita grava lápide aqui primeiro: não ressuscita.
        /// </summary>
        public async Task SalvarRegistroContasAsync(Estado estado)
        {
            RegistroContasEstado desejado = RegistroContas.Extrair(estado);
            await GravadorEstado.SalvarAsync(_armazenamento,
                async () =>
                {
                    List<GravadorEstado.CandidatoEstado> candidatos =
                        await LerCandidatosDiretoAsync(NomeRegistroContas,
                            NomeRegistroReserva, PrefixoRegistroTemporario);
                    RegistroContasEstado existente =
                        await FundirRegistroAsync(candidatos);
                    RegistroContasEstado fundido = existente == null
                        ? desejado
                        : RegistroContas.Mesclar(existente, desejado);
                    fundido.Revisao = Math.Max(fundido.Revisao,
                        desejado.Revisao) + 1;
                    fundido.AtualizadoUtc = DateTime.UtcNow;
                    fundido.VersaoRegistro = 1;
                    return await CifrarAsync(SerializarRegistro(fundido),
                        NomeRegistroContas);
                },
                null, NomeRegistroContas, NomeRegistroReserva,
                PrefixoRegistroTemporario, NomeRegistroTrava);
        }

        public async Task<JournalEstado> CarregarJournalAsync()
        {
            List<GravadorEstado.CandidatoEstado> candidatos =
                await GravadorEstado.CarregarCandidatosAsync(_armazenamento,
                    NomeJournal, NomeJournalReserva,
                    PrefixoJournalTemporario, NomeJournalTrava);
            JournalEstado fundido = new JournalEstado();
            foreach (GravadorEstado.CandidatoEstado candidato in candidatos)
            {
                if (!string.IsNullOrEmpty(candidato.ErroLeitura) ||
                    candidato.Dados == null || candidato.Dados.Length == 0)
                    continue;
                byte[] claros = await TentarDecifrarAsync(candidato.Dados);
                JournalEstado journal =
                    DesserializarJournal(claros ?? candidato.Dados);
                if (journal != null)
                    fundido = JournalTransacional.Mesclar(fundido, journal);
            }
            return fundido;
        }

        public Task RegistrarEventoAsync(string tipo, string operacaoId,
            string contaId, string detalhe, long revisaoEstado)
        {
            return RegistrarEventosAsync(new[]
            {
                new EntradaJournal
                {
                    Tipo = tipo, OperacaoId = operacaoId ?? "",
                    ContaId = contaId ?? "", Detalhe = detalhe ?? "",
                    RevisaoEstado = revisaoEstado
                }
            });
        }

        /// <summary>
        /// Acrescenta eventos ao journal cifrado/atômico fundindo com
        /// principal/reserva/temporários dentro da trava. Falha do
        /// journal nunca apaga dado; quem chama decide se é crítico.
        /// </summary>
        public async Task RegistrarEventosAsync(
            IEnumerable<EntradaJournal> eventos)
        {
            List<EntradaJournal> lista = eventos.ToList();
            if (lista.Count == 0) return;
            await GravadorEstado.SalvarAsync(_armazenamento,
                async () =>
                {
                    List<GravadorEstado.CandidatoEstado> candidatos =
                        await LerCandidatosDiretoAsync(NomeJournal,
                            NomeJournalReserva, PrefixoJournalTemporario);
                    JournalEstado journal = new JournalEstado();
                    foreach (GravadorEstado.CandidatoEstado candidato in candidatos)
                    {
                        if (!string.IsNullOrEmpty(candidato.ErroLeitura) ||
                            candidato.Dados == null ||
                            candidato.Dados.Length == 0)
                            continue;
                        byte[] claros =
                            await TentarDecifrarAsync(candidato.Dados);
                        JournalEstado lido = DesserializarJournal(
                            claros ?? candidato.Dados);
                        if (lido != null)
                            journal = JournalTransacional.Mesclar(
                                journal, lido);
                    }
                    foreach (EntradaJournal evento in lista)
                        JournalTransacional.Adicionar(journal, evento.Tipo,
                            evento.OperacaoId, evento.ContaId,
                            evento.Detalhe, evento.RevisaoEstado);
                    return await CifrarAsync(SerializarJournal(journal),
                        NomeJournal);
                },
                null, NomeJournal, NomeJournalReserva,
                PrefixoJournalTemporario, NomeJournalTrava);
        }

        // Leitura direta para uso DENTRO da trava do gravador (chamar
        // CarregarCandidatos aqui travaria na trava de processo).
        private async Task<List<GravadorEstado.CandidatoEstado>>
            LerCandidatosDiretoAsync(string principal, string reserva,
                string prefixoTemporario)
        {
            List<string> nomes = new List<string> { principal, reserva };
            List<GravadorEstado.CandidatoEstado> candidatos =
                new List<GravadorEstado.CandidatoEstado>();
            try
            {
                nomes.AddRange(await _armazenamento.ListarAsync(
                    prefixoTemporario));
            }
            catch (Exception excecaoListar)
            {
                candidatos.Add(new GravadorEstado.CandidatoEstado
                {
                    Nome = prefixoTemporario + "*",
                    ErroLeitura = excecaoListar.Message
                });
            }
            foreach (string nome in nomes)
            {
                try
                {
                    byte[] dados = await _armazenamento.LerAsync(nome);
                    if (dados == null) continue;
                    candidatos.Add(new GravadorEstado.CandidatoEstado
                    {
                        Nome = nome, Dados = dados,
                        ErroLeitura = dados.Length == 0
                            ? "arquivo vazio" : null
                    });
                }
                catch (Exception excecao)
                {
                    candidatos.Add(new GravadorEstado.CandidatoEstado
                    {
                        Nome = nome, ErroLeitura = excecao.Message
                    });
                }
            }
            return candidatos;
        }

        // Cifra LOCAL=user e confere a ida e volta antes de entregar bytes:
        // se a cifra não conferir, nada é gravado sem cifra e a cópia anterior fica.
        private async Task<byte[]> CifrarAsync(byte[] claros, string arquivo)
        {
            UltimoSalvamentoCifrado = false;
            try
            {
                DataProtectionProvider provedor =
                    new DataProtectionProvider("LOCAL=user");
                IBuffer protegido = await provedor.ProtectAsync(
                    CryptographicBuffer.CreateFromByteArray(claros));
                byte[] paraGravar = new byte[protegido.Length];
                using (DataReader leitor = DataReader.FromBuffer(protegido))
                    leitor.ReadBytes(paraGravar);
                byte[] conferido = await TentarDecifrarAsync(paraGravar);
                if (conferido == null ||
                    GravadorEstado.Assinatura(conferido) !=
                        GravadorEstado.Assinatura(claros))
                    throw new InvalidOperationException(
                        "a cifra local nao conferiu na ida-e-volta");
                UltimoSalvamentoCifrado = true;
                return paraGravar;
            }
            catch (Exception excecao)
            {
                UltimoSalvamentoCifrado = false;
                throw new ErroPersistencia("cifra", arquivo,
                    "a cifra local do Windows falhou (" +
                    excecao.Message + "); nada foi gravado sem cifra.",
                    "A copia anterior continua intacta; feche e " +
                    "abra o app e sincronize de novo.", excecao);
            }
        }

        private async Task<byte[]> TentarDecifrarAsync(byte[] bytes)
        {
            try
            {
                DataProtectionProvider provedor = new DataProtectionProvider();
                IBuffer claro = await provedor.UnprotectAsync(
                    CryptographicBuffer.CreateFromByteArray(bytes));
                byte[] resultado = new byte[claro.Length];
                using (DataReader leitor = DataReader.FromBuffer(claro))
                    leitor.ReadBytes(resultado);
                return resultado;
            }
            catch (Exception)
            {
                return null; // pode ser arquivo antigo sem cifra
            }
        }

        private static byte[] Serializar(Estado estado)
        {
            DataContractJsonSerializer serializador = new DataContractJsonSerializer(typeof(Estado));
            using (MemoryStream fluxo = new MemoryStream())
            {
                serializador.WriteObject(fluxo, estado);
                return fluxo.ToArray();
            }
        }

        private static byte[] SerializarRegistro(RegistroContasEstado registro)
        {
            DataContractJsonSerializer serializador =
                new DataContractJsonSerializer(typeof(RegistroContasEstado));
            using (MemoryStream fluxo = new MemoryStream())
            {
                serializador.WriteObject(fluxo, registro);
                return fluxo.ToArray();
            }
        }

        private static RegistroContasEstado DesserializarRegistro(byte[] bytes)
        {
            try
            {
                DataContractJsonSerializer serializador =
                    new DataContractJsonSerializer(typeof(RegistroContasEstado));
                using (MemoryStream fluxo = new MemoryStream(bytes))
                    return serializador.ReadObject(fluxo) as RegistroContasEstado;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static byte[] SerializarJournal(JournalEstado journal)
        {
            DataContractJsonSerializer serializador =
                new DataContractJsonSerializer(typeof(JournalEstado));
            using (MemoryStream fluxo = new MemoryStream())
            {
                serializador.WriteObject(fluxo, journal);
                return fluxo.ToArray();
            }
        }

        private static JournalEstado DesserializarJournal(byte[] bytes)
        {
            try
            {
                DataContractJsonSerializer serializador =
                    new DataContractJsonSerializer(typeof(JournalEstado));
                using (MemoryStream fluxo = new MemoryStream(bytes))
                    return serializador.ReadObject(fluxo) as JournalEstado;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Estado Desserializar(byte[] bytes)
        {
            try
            {
                DataContractJsonSerializer serializador = new DataContractJsonSerializer(typeof(Estado));
                using (MemoryStream fluxo = new MemoryStream(bytes))
                    return serializador.ReadObject(fluxo) as Estado;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ---------- senha: somente PasswordVault ----------

        // Senha só no PasswordVault, de forma idempotente por conta: salvar de
        // novo substitui a credencial, nunca duplica nem expõe o segredo.
        /// <summary>
        /// Guarda a senha no cofre de forma idempotente: salvar a mesma
        /// conta de novo substitui a credencial, nunca duplica nem
        /// lança "já existe" para a tela.
        /// </summary>
        public bool GuardarSegredo(string contaId, string segredo)
        {
            if (string.IsNullOrEmpty(contaId)) return false;
            if (string.IsNullOrEmpty(segredo)) return RemoverSegredo(contaId);
            try
            {
                PasswordVault cofre = new PasswordVault();
                RemoverSegredo(contaId);
                cofre.Add(new PasswordCredential(RecursoCofre, contaId, segredo));
                return LerSegredo(contaId) == segredo;
            }
            catch (Exception)
            {
                // Cofre recusou substituir (credencial já existe): lê o
                // que está lá; se for a mesma senha, está guardada.
                return LerSegredo(contaId) == segredo;
            }
        }

        public List<string> ListarIdsCofre()
        {
            List<string> ids = new List<string>();
            try
            {
                PasswordVault cofre = new PasswordVault();
                foreach (PasswordCredential credencial in
                         cofre.FindAllByResource(RecursoCofre))
                    if (!string.IsNullOrEmpty(credencial.UserName) &&
                        !ids.Contains(credencial.UserName))
                        ids.Add(credencial.UserName);
            }
            catch (Exception) { }
            return ids;
        }

        public string LerSegredo(string contaId)
        {
            try
            {
                PasswordVault cofre = new PasswordVault();
                PasswordCredential credencial = cofre.Retrieve(RecursoCofre, contaId);
                credencial.RetrievePassword();
                return credencial.Password ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public bool RemoverSegredo(string contaId)
        {
            try
            {
                PasswordVault cofre = new PasswordVault();
                foreach (PasswordCredential credencial in cofre.FindAllByResource(RecursoCofre))
                {
                    if (credencial.UserName == contaId)
                        cofre.Remove(credencial);
                }
                return string.IsNullOrEmpty(LerSegredo(contaId));
            }
            catch (Exception)
            {
                return string.IsNullOrEmpty(LerSegredo(contaId));
            }
        }

        /// <summary>Adaptador WinRT do armazenamento local (LocalFolder).</summary>
        private sealed class ArmazenamentoWinRt : IArmazenamentoLocal
        {
            private static StorageFolder Pasta
            {
                get { return ApplicationData.Current.LocalFolder; }
            }

            public async Task<byte[]> LerAsync(string nome)
            {
                try
                {
                    StorageFile arquivo = await Pasta.GetFileAsync(nome);
                    IBuffer buffer = await FileIO.ReadBufferAsync(arquivo);
                    byte[] bytes = new byte[buffer.Length];
                    using (DataReader leitor = DataReader.FromBuffer(buffer))
                        leitor.ReadBytes(bytes);
                    return bytes;
                }
                catch (FileNotFoundException)
                {
                    return null;
                }
            }

            public async Task GravarNovoAsync(string nome, byte[] dados)
            {
                StorageFile arquivo = await Pasta.CreateFileAsync(nome,
                    CreationCollisionOption.FailIfExists);
                try
                {
                    await FileIO.WriteBytesAsync(arquivo, dados);
                }
                catch (Exception)
                {
                    try { await arquivo.DeleteAsync(); } catch (Exception) { }
                    throw;
                }
            }

            public async Task RenomearAsync(string origem, string destino)
            {
                StorageFile arquivo = await Pasta.GetFileAsync(origem);
                // Sem NameCollisionOption: destino precisa estar ausente.
                // ReplaceExisting sobre destino existente era parte do
                // acesso negado no Windows 10 Mobile.
                await arquivo.RenameAsync(destino);
            }

            public async Task ApagarAsync(string nome)
            {
                try
                {
                    StorageFile arquivo = await Pasta.GetFileAsync(nome);
                    await arquivo.DeleteAsync();
                }
                catch (FileNotFoundException) { }
            }

            public async Task<bool> ExisteAsync(string nome)
            {
                return await Pasta.TryGetItemAsync(nome) != null;
            }

            public async Task<DateTime?> ModificadoUtcAsync(string nome)
            {
                try
                {
                    StorageFile arquivo = await Pasta.GetFileAsync(nome);
                    BasicProperties propriedades = await arquivo.GetBasicPropertiesAsync();
                    return propriedades.DateModified.UtcDateTime;
                }
                catch (FileNotFoundException)
                {
                    return null;
                }
            }

            public async Task<List<string>> ListarAsync(string prefixo)
            {
                List<string> nomes = new List<string>();
                foreach (StorageFile arquivo in await Pasta.GetFilesAsync())
                {
                    if (arquivo.Name.StartsWith(prefixo, StringComparison.OrdinalIgnoreCase))
                        nomes.Add(arquivo.Name);
                }
                return nomes;
            }
        }
    }
}
