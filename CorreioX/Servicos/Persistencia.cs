// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Persistencia local atomica e recuperavel. O estado (mensagens, rascunhos,
// ajustes) e cifrado com DataProtectionProvider LOCAL=user do Windows;
// a senha fica somente no PasswordVault, nunca neste arquivo.
using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;
using Windows.Storage;
using Windows.Storage.Streams;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public sealed class Persistencia
    {
        private const string NomeArquivo = "correiox-estado.bin";
        private const string NomeTemporario = "correiox-estado.tmp";
        private const string NomeReserva = "correiox-estado.reserva";
        private const string RecursoCofre = "CorreioX";

        public bool UltimoSalvamentoCifrado { get; private set; }
        public string UltimoAviso { get; private set; }

        public async Task<Estado> CarregarAsync()
        {
            UltimoAviso = "";
            StorageFolder pasta = ApplicationData.Current.LocalFolder;
            foreach (string nome in new[] { NomeArquivo, NomeReserva })
            {
                try
                {
                    StorageFile arquivo = await pasta.GetFileAsync(nome);
                    IBuffer buffer = await FileIO.ReadBufferAsync(arquivo);
                    byte[] bytes = new byte[buffer.Length];
                    using (DataReader leitor = DataReader.FromBuffer(buffer))
                        leitor.ReadBytes(bytes);
                    if (bytes.Length == 0) continue;

                    byte[] claros = await TentarDecifrarAsync(bytes);
                    Estado estado = Desserializar(claros ?? bytes);
                    if (estado != null)
                    {
                        estado.GarantirListas();
                        if (nome == NomeReserva)
                            UltimoAviso = "O arquivo principal estava danificado; recuperei a copia de reserva.";
                        return estado;
                    }
                }
                catch (FileNotFoundException) { /* primeira abertura */ }
                catch (Exception excecao)
                {
                    UltimoAviso = "Nao consegui ler " + nome + ": " + excecao.Message;
                }
            }
            return new Estado();
        }

        public async Task SalvarAsync(Estado estado)
        {
            byte[] claros = Serializar(estado);
            byte[] paraGravar = claros;
            UltimoSalvamentoCifrado = false;
            try
            {
                DataProtectionProvider provedor = new DataProtectionProvider("LOCAL=user");
                IBuffer protegido = await provedor.ProtectAsync(
                    CryptographicBuffer.CreateFromByteArray(claros));
                paraGravar = new byte[protegido.Length];
                using (DataReader leitor = DataReader.FromBuffer(protegido))
                    leitor.ReadBytes(paraGravar);
                UltimoSalvamentoCifrado = true;
            }
            catch (Exception excecao)
            {
                // Sem fingir: grava sem cifra e avisa na tela de ajustes.
                UltimoAviso = "A cifra local do Windows falhou (" + excecao.Message +
                    "); o espelho foi gravado sem cifra nesta vez. Senhas continuam so no cofre do sistema.";
            }

            StorageFolder pasta = ApplicationData.Current.LocalFolder;
            StorageFile temporario = await pasta.CreateFileAsync(NomeTemporario,
                CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteBytesAsync(temporario, paraGravar);

            // Reserva = estado anterior bom, para recuperar de queda no meio.
            try
            {
                StorageFile atual = await pasta.GetFileAsync(NomeArquivo);
                await atual.CopyAsync(pasta, NomeReserva, NameCollisionOption.ReplaceExisting);
            }
            catch (FileNotFoundException) { }

            await temporario.RenameAsync(NomeArquivo, NameCollisionOption.ReplaceExisting);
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
    }
}
