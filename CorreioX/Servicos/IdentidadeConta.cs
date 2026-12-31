// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: identidade canônica da caixa: mesma caixa não vira duas contas por
// GUID, caixa alta/baixa ou espaço.
// Entradas: conta candidata/existente e Estado com contas, pastas,
// mensagens, rascunhos e lápides.
// Saídas: chave canônica, sobrevivente da duplicata, remapeamento de
// entidades e duplicatas fundidas.
// Invariantes: protocolo, servidor, porta e usuário normalizados definem a
// caixa; mesmo e-mail também é a mesma caixa.
// Limites: exclusão explícita grava lápide de id, chave e e-mail;
// readicionar depois continua possível com revisão maior.
// Falhas: duplicata antiga funde sem perder mensagens/rascunhos; credencial
// migra só se a sobrevivente ainda não tiver senha.
//
// Identidade canônica da caixa postal (0.2.6).
//
// Até a 0.2.5 cada toque em "Adicionar conta" gerava um GUID novo e a
// fusão deduplicava somente por GUID. Se a tela não mostrava a conta já
// gravada (retomada ignorada durante a sincronização, leitura parcial
// ou estado velho em memória), adicionar a mesma caixa de novo criava
// uma segunda conta para o mesmo servidor/usuário, com mensagens,
// pastas, rascunhos e credencial disputando o mesmo espelho.
//
// Aqui a caixa tem identidade estável derivada de protocolo, servidor,
// porta e usuário normalizados (caixa alta/baixa e espaços não criam
// conta nova), e o mesmo endereço de e-mail também é a mesma caixa.
// Duplicatas antigas são fundidas sem perder mensagens/rascunhos, e a
// exclusão explícita registra lápide do id, da chave canônica e do
// e-mail: cópia antiga de qualquer duplicata não ressuscita a conta.
// Readicionar depois da exclusão explícita continua possível, com
// revisão maior que a da lápide.
using System;
using System.Collections.Generic;
using System.Linq;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public static class IdentidadeConta
    {
        public static string Normalizar(string valor)
        {
            return (valor ?? "").Trim().ToLowerInvariant();
        }

        public static string EmailCanonico(Conta conta)
        {
            return conta == null ? "" : Normalizar(conta.Email);
        }

        public static string UsuarioCanonico(Conta conta)
        {
            if (conta == null) return "";
            string usuario = Normalizar(conta.Usuario);
            string email = EmailCanonico(conta);
            if (usuario.Length == 0) usuario = email;
            // iCloud e alguns servidores usam só o nome antes do @ no
            // IMAP: "gabriel" e "gabriel@icloud.com" são a mesma caixa.
            if (usuario.IndexOf('@') < 0 && email.IndexOf('@') > 0)
                usuario = usuario + email.Substring(email.IndexOf('@'));
            return usuario;
        }

        public static string ProtocoloCanonico(Conta conta)
        {
            string protocolo = conta == null
                ? "" : Normalizar(conta.ProtocoloRecebimento);
            if (protocolo == "pop" || protocolo == "pop3") return "pop3";
            return "imap";
        }

        public static string ServidorCanonico(Conta conta)
        {
            string servidor = conta == null
                ? "" : Normalizar(conta.ServidorRecebimento);
            while (servidor.EndsWith(".")) servidor =
                servidor.Substring(0, servidor.Length - 1);
            return servidor;
        }

        // Chave estável da caixa. Porta entra porque mesmo servidor em porta
        // diferente pode ser serviço diferente; nome de exibição não entra.
        /// <summary>Chave estável da caixa: protocolo|servidor|porta|usuário.</summary>
        public static string ChaveCanonica(Conta conta)
        {
            if (conta == null) return "";
            string servidor = ServidorCanonico(conta);
            string usuario = UsuarioCanonico(conta);
            if (servidor.Length == 0 || usuario.Length == 0)
            {
                string email = EmailCanonico(conta);
                return email.Length == 0 ? "" : "conta:v1|email|" + email;
            }
            return "conta:v1|" + ProtocoloCanonico(conta) + "|" + servidor +
                   "|" + conta.PortaRecebimento + "|" + usuario;
        }

        public static string ChaveEmail(Conta conta)
        {
            string email = EmailCanonico(conta);
            return email.Length == 0 ? "" : "email:v1|" + email;
        }

        public static void AtualizarChave(Conta conta)
        {
            if (conta != null) conta.ChaveCanonica = ChaveCanonica(conta);
        }

        /// <summary>Mesma caixa postal, mesmo com GUID/servidor em outra caixa.</summary>
        public static bool MesmaCaixa(Conta a, Conta b)
        {
            if (a == null || b == null) return false;
            if (!string.IsNullOrEmpty(a.Id) && a.Id == b.Id) return true;
            string chaveA = ChaveCanonica(a);
            string chaveB = ChaveCanonica(b);
            if (chaveA.Length > 0 && chaveA == chaveB) return true;
            string emailA = EmailCanonico(a);
            string emailB = EmailCanonico(b);
            return emailA.Length > 0 && emailA == emailB;
        }

        public static Conta EncontrarExistente(Estado estado, Conta candidata,
            string ignorarId)
        {
            if (estado == null || candidata == null) return null;
            estado.GarantirListas();
            return estado.Contas.FirstOrDefault(c =>
                c.Id != ignorarId && MesmaCaixa(c, candidata));
        }

        public static long RevisaoLapide(Estado estado, Conta conta)
        {
            if (estado == null || conta == null) return -1;
            estado.GarantirListas();
            HashSet<string> chaves = new HashSet<string>();
            if (!string.IsNullOrEmpty(conta.Id)) chaves.Add(conta.Id);
            string chave = ChaveCanonica(conta);
            if (chave.Length > 0) chaves.Add(chave);
            string email = ChaveEmail(conta);
            if (email.Length > 0) chaves.Add(email);
            long maior = -1;
            foreach (ExclusaoRegistro lapide in estado.ContasExcluidas)
                if (chaves.Contains(lapide.Id) && lapide.Revisao > maior)
                    maior = lapide.Revisao;
            return maior;
        }

        public static bool FoiExcluida(Estado estado, Conta conta)
        {
            return conta != null && conta.Revisao <= RevisaoLapide(estado, conta);
        }

        // Exclusão explícita registra lápide por id, chave e e-mail: cópia
        // antiga de qualquer duplicata não ressuscita a conta na fusão.
        /// <summary>
        /// Exclusão explícita da caixa inteira: lápide para o id, para a
        /// chave canônica, para o e-mail e para toda duplicata conhecida.
        /// </summary>
        public static void RegistrarExclusao(Estado estado, Conta conta,
            long revisao)
        {
            if (estado == null || conta == null) return;
            estado.GarantirListas();
            FusaoEstado.RegistrarExclusao(estado.ContasExcluidas, conta.Id, revisao);
            string chave = ChaveCanonica(conta);
            if (chave.Length > 0)
                FusaoEstado.RegistrarExclusao(estado.ContasExcluidas, chave, revisao);
            string email = ChaveEmail(conta);
            if (email.Length > 0)
                FusaoEstado.RegistrarExclusao(estado.ContasExcluidas, email, revisao);
            foreach (Conta outra in estado.Contas.Where(c => MesmaCaixa(c, conta)))
                FusaoEstado.RegistrarExclusao(estado.ContasExcluidas, outra.Id, revisao);
        }

        // ---------- agrupamento de duplicatas ----------

        public sealed class Grupo
        {
            public List<Conta> Contas = new List<Conta>();
            public Conta Sobrevivente; // null = grupo excluido explicitamente
        }

        private static int Completude(Conta c)
        {
            int pontos = 0;
            if (!string.IsNullOrEmpty(c.Email)) pontos++;
            if (!string.IsNullOrEmpty(c.Usuario)) pontos++;
            if (!string.IsNullOrEmpty(c.ServidorRecebimento)) pontos++;
            if (!string.IsNullOrEmpty(c.ServidorEnvio)) pontos++;
            if (!string.IsNullOrEmpty(c.Nome)) pontos++;
            if (c.UltimaSincronizacaoUtc != DateTime.MinValue) pontos++;
            return pontos;
        }

        private static Conta EscolherSobrevivente(List<Conta> vivas)
        {
            return vivas
                .OrderByDescending(c => c.Revisao)
                .ThenByDescending(c => c.UltimaSincronizacaoUtc)
                .ThenByDescending(c => Completude(c))
                .ThenByDescending(c => c.AtualizadoUtc)
                .ThenBy(c => c.Id, StringComparer.Ordinal)
                .FirstOrDefault();
        }

        /// <summary>
        /// Agrupa contas da mesma caixa (união por chave canônica e por
        /// e-mail). Grupo só morre se toda cópia estiver sob lápide
        /// explícita; cópia readicionada com revisão maior vive.
        /// </summary>
        public static List<Grupo> Agrupar(IEnumerable<Conta> contas,
            List<ExclusaoRegistro> lapides)
        {
            List<Conta> lista = contas.Where(c => c != null &&
                !string.IsNullOrEmpty(c.Id)).ToList();
            int[] pai = new int[lista.Count];
            for (int i = 0; i < lista.Count; i++) pai[i] = i;
            Func<int, int> raiz = null;
            raiz = x => pai[x] == x ? x : (pai[x] = raiz(pai[x]));
            for (int i = 0; i < lista.Count; i++)
                for (int j = i + 1; j < lista.Count; j++)
                    if (MesmaCaixa(lista[i], lista[j]))
                        pai[raiz(i)] = raiz(j);

            Estado referencia = new Estado();
            referencia.ContasExcluidas = lapides ?? new List<ExclusaoRegistro>();
            Dictionary<int, Grupo> mapa = new Dictionary<int, Grupo>();
            for (int i = 0; i < lista.Count; i++)
            {
                int r = raiz(i);
                Grupo grupo;
                if (!mapa.TryGetValue(r, out grupo))
                {
                    grupo = new Grupo();
                    mapa[r] = grupo;
                }
                grupo.Contas.Add(lista[i]);
            }
            foreach (Grupo grupo in mapa.Values)
            {
                List<Conta> vivas = grupo.Contas
                    .Where(c => !FoiExcluida(referencia, c)).ToList();
                grupo.Sobrevivente = vivas.Count == 0
                    ? null : EscolherSobrevivente(vivas);
            }
            return mapa.Values.ToList();
        }

        /// <summary>
        /// Mapa id antigo -> id sobrevivente (null = grupo excluido).
        /// Usado pela fusão para remapear pastas/mensagens/rascunhos
        /// antes de qualquer filtro de lápide descartar entidade.
        /// </summary>
        public static Dictionary<string, string> CriarMapaRemapeamento(
            IEnumerable<Conta> contas, List<ExclusaoRegistro> lapides)
        {
            Dictionary<string, string> mapa = new Dictionary<string, string>();
            foreach (Grupo grupo in Agrupar(contas, lapides))
                foreach (Conta conta in grupo.Contas)
                    mapa[conta.Id] = grupo.Sobrevivente == null
                        ? null : grupo.Sobrevivente.Id;
            return mapa;
        }

        public static void RemapearEntidades(Estado estado,
            Dictionary<string, string> mapa)
        {
            if (estado == null || mapa == null) return;
            estado.GarantirListas();
            foreach (Pasta pasta in estado.Pastas)
            {
                string destino;
                if (mapa.TryGetValue(pasta.ContaId ?? "", out destino) &&
                    destino != null)
                    pasta.ContaId = destino;
            }
            foreach (Mensagem mensagem in estado.Mensagens)
            {
                string destino;
                if (mapa.TryGetValue(mensagem.ContaId ?? "", out destino) &&
                    destino != null)
                    mensagem.ContaId = destino;
            }
            foreach (Rascunho rascunho in estado.Rascunhos)
            {
                string destino;
                if (mapa.TryGetValue(rascunho.ContaId ?? "", out destino) &&
                    destino != null)
                    rascunho.ContaId = destino;
            }
        }

        private static void FundirCampos(Conta sobrevivente, List<Conta> grupo)
        {
            foreach (Conta outra in grupo)
            {
                if (outra == sobrevivente) continue;
                if (string.IsNullOrEmpty(sobrevivente.Nome)) sobrevivente.Nome = outra.Nome;
                if (string.IsNullOrEmpty(sobrevivente.Email)) sobrevivente.Email = outra.Email;
                if (string.IsNullOrEmpty(sobrevivente.Usuario)) sobrevivente.Usuario = outra.Usuario;
                if (string.IsNullOrEmpty(sobrevivente.ServidorRecebimento))
                    sobrevivente.ServidorRecebimento = outra.ServidorRecebimento;
                if (string.IsNullOrEmpty(sobrevivente.ServidorEnvio))
                    sobrevivente.ServidorEnvio = outra.ServidorEnvio;
                if (outra.UltimaSincronizacaoUtc > sobrevivente.UltimaSincronizacaoUtc)
                {
                    sobrevivente.UltimaSincronizacaoUtc = outra.UltimaSincronizacaoUtc;
                    sobrevivente.UltimoErro = outra.UltimoErro;
                }
                sobrevivente.Revisao = Math.Max(sobrevivente.Revisao, outra.Revisao);
                if (outra.AtualizadoUtc > sobrevivente.AtualizadoUtc)
                    sobrevivente.AtualizadoUtc = outra.AtualizadoUtc;
            }
            AtualizarChave(sobrevivente);
        }

        // Normalização das duplicatas antigas: escolhe sobrevivente, remapeia
        // pastas/mensagens/rascunhos e devolve quantos grupos foram fundidos.
        /// <summary>
        /// Funde duplicatas antigas da mesma caixa numa conta só,
        /// remapeando pastas/mensagens/rascunhos e deduplicando o que
        /// a duplicação repetiu. Grupo excluído explicitamente sai com
        /// suas entidades. Devolve quantas contas duplicadas sumiram.
        /// </summary>
        public static int NormalizarDuplicadas(Estado estado)
        {
            if (estado == null) return 0;
            estado.GarantirListas();
            foreach (Conta conta in estado.Contas) AtualizarChave(conta);
            List<Grupo> grupos = Agrupar(estado.Contas, estado.ContasExcluidas);
            Dictionary<string, string> mapa = new Dictionary<string, string>();
            HashSet<string> mortas = new HashSet<string>();
            List<Conta> sobreviventes = new List<Conta>();
            int removidas = 0;
            foreach (Grupo grupo in grupos)
            {
                if (grupo.Sobrevivente == null)
                {
                    foreach (Conta conta in grupo.Contas)
                    {
                        mapa[conta.Id] = null;
                        mortas.Add(conta.Id);
                    }
                    removidas += grupo.Contas.Count;
                    continue;
                }
                FundirCampos(grupo.Sobrevivente, grupo.Contas);
                sobreviventes.Add(grupo.Sobrevivente);
                foreach (Conta conta in grupo.Contas)
                {
                    mapa[conta.Id] = grupo.Sobrevivente.Id;
                    if (conta.Id != grupo.Sobrevivente.Id) removidas++;
                }
            }
            if (removidas == 0 && mortas.Count == 0)
            {
                estado.Contas = sobreviventes.OrderBy(c => c.Email).ToList();
                return 0;
            }
            RemapearEntidades(estado, mapa);
            estado.Contas = sobreviventes.OrderBy(c => c.Email).ToList();
            if (mortas.Count > 0)
            {
                estado.Pastas.RemoveAll(p => mortas.Contains(p.ContaId));
                estado.Mensagens.RemoveAll(m => mortas.Contains(m.ContaId));
                estado.Rascunhos.RemoveAll(r => mortas.Contains(r.ContaId));
            }
            DeduplicarPastas(estado);
            DeduplicarMensagens(estado);
            return removidas;
        }

        private static void DeduplicarPastas(Estado estado)
        {
            Dictionary<string, Pasta> mapa =
                new Dictionary<string, Pasta>(StringComparer.OrdinalIgnoreCase);
            foreach (Pasta pasta in estado.Pastas)
            {
                string chave = pasta.ContaId + "|" + pasta.NomeServidor;
                Pasta atual;
                if (!mapa.TryGetValue(chave, out atual))
                {
                    mapa[chave] = pasta;
                    continue;
                }
                Pasta vencedora = pasta.Revisao >= atual.Revisao ? pasta : atual;
                Pasta perdedora = vencedora == pasta ? atual : pasta;
                if (vencedora.UidValidade == perdedora.UidValidade)
                    vencedora.MaiorUid = Math.Max(vencedora.MaiorUid, perdedora.MaiorUid);
                if (perdedora.UltimaConferenciaUtc > vencedora.UltimaConferenciaUtc)
                {
                    vencedora.EscopoConfigurado = perdedora.EscopoConfigurado;
                    vencedora.TotalEscopoServidor = perdedora.TotalEscopoServidor;
                    vencedora.CompletasLocaisEscopo = perdedora.CompletasLocaisEscopo;
                    vencedora.PendentesEscopo = perdedora.PendentesEscopo;
                    vencedora.UltimaConferenciaUtc = perdedora.UltimaConferenciaUtc;
                }
                vencedora.TotalServidor = Math.Max(
                    vencedora.TotalServidor, perdedora.TotalServidor);
                vencedora.Revisao = Math.Max(pasta.Revisao, atual.Revisao);
                mapa[chave] = vencedora;
            }
            estado.Pastas = mapa.Values.ToList();
        }

        private static void DeduplicarMensagens(Estado estado)
        {
            Dictionary<string, Mensagem> mapa = new Dictionary<string, Mensagem>();
            foreach (Mensagem mensagem in estado.Mensagens)
            {
                string chave = FusaoEstado.ChaveMensagem(mensagem);
                Mensagem atual;
                if (!mapa.TryGetValue(chave, out atual))
                {
                    mapa[chave] = mensagem;
                    continue;
                }
                Mensagem vencedora =
                    (mensagem.CorpoBaixado && !atual.CorpoBaixado) ||
                    mensagem.Revisao > atual.Revisao ? mensagem : atual;
                Mensagem perdedora = vencedora == mensagem ? atual : mensagem;
                if (!vencedora.CorpoBaixado && perdedora.CorpoBaixado)
                {
                    vencedora.CorpoTexto = perdedora.CorpoTexto;
                    vencedora.CorpoHtml = perdedora.CorpoHtml;
                    vencedora.Previa = perdedora.Previa;
                    vencedora.Anexos = perdedora.Anexos;
                    vencedora.CorpoBaixado = true;
                }
                if (perdedora.Favorita) vencedora.Favorita = true;
                if (perdedora.Lida) vencedora.Lida = true;
                if (perdedora.CategoriaCorrigida && !vencedora.CategoriaCorrigida)
                {
                    vencedora.Categoria = perdedora.Categoria;
                    vencedora.CategoriaCorrigida = true;
                }
                if (vencedora.Anexos == null || vencedora.Anexos.Count == 0)
                    vencedora.Anexos = perdedora.Anexos ?? new List<Anexo>();
                vencedora.Revisao = Math.Max(mensagem.Revisao, atual.Revisao);
                mapa[chave] = vencedora;
            }
            estado.Mensagens = mapa.Values
                .OrderByDescending(m => m.DataUtc).ToList();
        }
    }
}
