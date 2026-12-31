// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Persistencia local atomica e recuperavel. O estado (mensagens, rascunhos,
// ajustes) e cifrado com DataProtectionProvider LOCAL=user do Windows;
// a senha fica somente no PasswordVault, nunca neste arquivo.
//
// A troca do arquivo e feita por GravadorEstado (GravacaoAtomica.cs):
// trava entre tela/sincronizacao/segundo plano, temporario unico,
// renomear somente para destino ausente e reserva com o estado
// anterior bom. Ate a 0.2.0 o salvamento usava temporario fixo sem
// trava e ReplaceExisting sobre destino existente, o que no Lumia
// gerava acesso negado (0x80070005) com salvamentos concorrentes.
using System;
using System.Collections.Generic;
using System.IO;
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

        private readonly ArmazenamentoWinRt _armazenamento = new ArmazenamentoWinRt();
        // Assinatura do principal na ultima leitura/salvamento desta
        // instancia; null = ainda nao leu, "" = nao existia.
        private string _assinaturaPrincipal;

        public bool UltimoSalvamentoCifrado { get; private set; }
        public string UltimoAviso { get; private set; }
        // Contagens da ultima fusao/recuperacao, sem conteudo nem senha.
        public string UltimoDiagnosticoRecuperacao { get; private set; }

        /// <summary>
        /// Carrega fundindo principal, reserva e temporarios validos.
        /// Conta que existe em qualquer copia valida volta; nenhuma copia
        /// antiga/vazia apaga entidade de outra.
        /// </summary>
        public async Task<Estado> CarregarAsync()
        {
            UltimoAviso = "";
            List<GravadorEstado.CandidatoEstado> candidatos =
                await GravadorEstado.CarregarCandidatosAsync(_armazenamento);
            Estado fundido = await FundirCandidatosAsync(candidatos, null);
            byte[] principal = null;
            foreach (GravadorEstado.CandidatoEstado candidato in candidatos)
                if (candidato.Nome == GravadorEstado.NomePrincipal)
                    principal = candidato.Dados;
            _assinaturaPrincipal = GravadorEstado.Assinatura(principal);
            return fundido;
        }

        /// <summary>Recarrega do disco fundindo no estado em memoria.</summary>
        public async Task RecarregarMesclandoAsync(Estado estado)
        {
            Estado disco = await CarregarAsync();
            FusaoEstado.MesclarEm(estado, disco);
            Consistencia.Reparar(estado);
        }

        private async Task<Estado> FundirCandidatosAsync(
            List<GravadorEstado.CandidatoEstado> candidatos, Estado memoria)
        {
            Estado fundido = memoria == null ? new Estado() : FusaoEstado.Clonar(memoria);
            int validos = 0, invalidos = 0;
            List<string> nomesValidos = new List<string>();
            foreach (GravadorEstado.CandidatoEstado candidato in candidatos)
            {
                byte[] claros = await TentarDecifrarAsync(candidato.Dados);
                Estado estado = Desserializar(claros ?? candidato.Dados);
                if (estado == null) { invalidos++; continue; }
                estado.GarantirListas();
                FusaoEstado.MesclarEm(fundido, estado);
                validos++;
                nomesValidos.Add(candidato.Nome);
            }
            fundido.GarantirListas();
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
            return fundido;
        }

        /// <summary>
        /// Salva fundindo, dentro da trava, o estado em memoria com tudo
        /// que ja esta no disco. Retrato velho nunca sobrescreve conta,
        /// mensagem ou rascunho mais novo; conflito vira fusao, nao perda.
        /// O estado do chamador e atualizado para o resultado fundido.
        /// </summary>
        public async Task SalvarAsync(Estado estado)
        {
            Estado fundido = null;
            string novaAssinatura = await GravadorEstado.SalvarAsync(_armazenamento,
                async () =>
                {
                    List<GravadorEstado.CandidatoEstado> candidatos =
                        new List<GravadorEstado.CandidatoEstado>();
                    List<string> nomes = new List<string>
                    {
                        GravadorEstado.NomePrincipal, GravadorEstado.NomeReserva
                    };
                    try
                    {
                        nomes.AddRange(await _armazenamento.ListarAsync(
                            GravadorEstado.PrefixoTemporario));
                    }
                    catch (Exception) { }
                    foreach (string nome in nomes)
                    {
                        byte[] dados = null;
                        try { dados = await _armazenamento.LerAsync(nome); }
                        catch (Exception) { }
                        if (dados != null && dados.Length > 0)
                            candidatos.Add(new GravadorEstado.CandidatoEstado
                            {
                                Nome = nome, Dados = dados
                            });
                    }
                    fundido = await FundirCandidatosAsync(candidatos, estado);
                    Consistencia.Reparar(fundido);
                    fundido.Revisao = fundido.Revisao + 1;
                    fundido.AtualizadoUtc = DateTime.UtcNow;
                    fundido.VersaoEstado = 4;
                    byte[] claros = Serializar(fundido);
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
                        // Prova ida-e-volta antes de gravar: so entra no
                        // disco o que o Windows consegue decifrar depois.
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
                        // Sem cifra, nao grava: ate a 0.2.3 a falha da
                        // cifra caia para texto claro no espelho. A ordem
                        // e baixar, gravar CRIPTOGRAFADO e so depois ver.
                        UltimoSalvamentoCifrado = false;
                        throw new ErroPersistencia("cifra",
                            GravadorEstado.NomePrincipal,
                            "a cifra local do Windows falhou (" +
                            excecao.Message + "); nada foi gravado sem cifra.",
                            "O espelho anterior continua intacto; feche e " +
                            "abra o app e sincronize de novo.", excecao);
                    }
                },
                null);
            _assinaturaPrincipal = novaAssinatura;
            if (fundido != null) FusaoEstado.CopiarPara(estado, fundido);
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

        public void GuardarSegredo(string contaId, string segredo)
        {
            PasswordVault cofre = new PasswordVault();
            RemoverSegredo(contaId);
            if (!string.IsNullOrEmpty(segredo))
                cofre.Add(new PasswordCredential(RecursoCofre, contaId, segredo));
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

        public void RemoverSegredo(string contaId)
        {
            try
            {
                PasswordVault cofre = new PasswordVault();
                foreach (PasswordCredential credencial in cofre.FindAllByResource(RecursoCofre))
                {
                    if (credencial.UserName == contaId)
                        cofre.Remove(credencial);
                }
            }
            catch (Exception) { }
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
