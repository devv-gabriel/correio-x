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

        public async Task<Estado> CarregarAsync()
        {
            UltimoAviso = "";
            Estado carregado = null;
            string usado = await GravadorEstado.CarregarAsync(_armazenamento,
                async bytes =>
                {
                    byte[] claros = await TentarDecifrarAsync(bytes);
                    Estado estado = Desserializar(claros ?? bytes);
                    if (estado == null) return false;
                    estado.GarantirListas();
                    carregado = estado;
                    return true;
                });
            byte[] principal = null;
            try { principal = await _armazenamento.LerAsync(GravadorEstado.NomePrincipal); }
            catch (Exception) { }
            _assinaturaPrincipal = GravadorEstado.Assinatura(principal);
            if (carregado == null) return new Estado();
            if (usado == GravadorEstado.NomeReserva)
                UltimoAviso = "O arquivo principal estava danificado; recuperei a copia de reserva.";
            else if (usado != null && usado != GravadorEstado.NomePrincipal)
                UltimoAviso = "Recuperei o espelho de um salvamento interrompido.";
            return carregado;
        }

        public async Task SalvarAsync(Estado estado)
        {
            // Serializar e cifrar dentro da trava do gravador, para o
            // retrato gravado ser coerente mesmo com sincronizacao e
            // rascunho automatico disputando o salvamento.
            string novaAssinatura = await GravadorEstado.SalvarAsync(_armazenamento,
                async () =>
                {
                    byte[] claros = Serializar(estado);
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
                        UltimoSalvamentoCifrado = true;
                        return paraGravar;
                    }
                    catch (Exception excecao)
                    {
                        // Sem fingir: grava sem cifra e avisa na tela de ajustes.
                        UltimoAviso = "A cifra local do Windows falhou (" + excecao.Message +
                            "); o espelho foi gravado sem cifra nesta vez. " +
                            "Senhas continuam so no cofre do sistema.";
                        return claros;
                    }
                },
                _assinaturaPrincipal);
            _assinaturaPrincipal = novaAssinatura;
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
