// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: fusão segura do espelho por entidade e revisão entre tela,
// sincronização, segundo plano, reserva e temporários.
// Entradas: dois retratos de Estado (memória, principal, reserva,
// temporário, registro de contas).
// Saídas: Estado fundido/clonado sem compartilhar objetos com a origem.
// Invariantes: conta configurada nunca some por fusão; só some por exclusão
// explícita com lápide de revisão maior.
// Limites: não lê disco nem cifra: quem carrega candidatos é
// GravacaoAtomica/Persistência; aqui decide quem vence.
// Falhas: entidade mais nova/completa vence; retrato velho não sobrescreve
// conta, mensagem ou rascunho mais novo.
//
// Fusão segura do espelho local. Até a 0.2.2, instâncias divergentes
// (tela, sincronização manual, segundo plano, suspensão) podiam salvar
// um retrato velho por cima de um novo: a leitura escolhia a primeira
// cópia válida (principal) e ignorava reserva/temporário mais completos,
// e uma releitura atualizava a assinatura sem trocar o estado da tela,
// liberando o salvamento seguinte a sobrescrever a conta recem-criada.
//
// Invariante da 0.2.3: conta configurada NUNCA some por sincronização,
// segundo plano, falha, migração, recuperação ou salvamento concorrente.
// Só some por exclusão explícita confirmada, registrada como lápide com
// revisão. Toda leitura e todo salvamento fundem principal, reserva,
// temporários e o estado em memória por entidade e revisão.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public static class FusaoEstado
    {
        // Clone por serialização: a cópia não compartilha objeto com a tela,
        // para rede/fusão trabalharem sem mutar o estado publicado no meio.
        public static Estado Clonar(Estado estado)
        {
            if (estado == null) return new Estado();
            DataContractJsonSerializer serializador =
                new DataContractJsonSerializer(typeof(Estado));
            using (MemoryStream fluxo = new MemoryStream())
            {
                serializador.WriteObject(fluxo, estado);
                fluxo.Position = 0;
                Estado copia = serializador.ReadObject(fluxo) as Estado;
                if (copia == null) copia = new Estado();
                copia.GarantirListas();
                return copia;
            }
        }

        public static void CopiarPara(Estado destino, Estado origem)
        {
            Estado copia = Clonar(origem);
            destino.Contas = copia.Contas;
            destino.Pastas = copia.Pastas;
            destino.Mensagens = copia.Mensagens;
            destino.Rascunhos = copia.Rascunhos;
            destino.Ajustes = copia.Ajustes;
            destino.PesosAprendidos = copia.PesosAprendidos;
            destino.RemetentesSpam = copia.RemetentesSpam;
            destino.RemetentesConfiaveis = copia.RemetentesConfiaveis;
            destino.RedeNeural = copia.RedeNeural;
            destino.DiagnosticoUltimaSincronizacao = copia.DiagnosticoUltimaSincronizacao;
            destino.VersaoEstado = copia.VersaoEstado;
            destino.Revisao = copia.Revisao;
            destino.RevisaoClassificador = copia.RevisaoClassificador;
            destino.ContasExcluidas = copia.ContasExcluidas;
            destino.MensagensExcluidas = copia.MensagensExcluidas;
            destino.RascunhosExcluidos = copia.RascunhosExcluidos;
            destino.AtualizadoUtc = copia.AtualizadoUtc;
            destino.GarantirListas();
        }

        /// <summary>Funde dois estados sem descartar entidade de nenhum.</summary>
        public static Estado Mesclar(Estado a, Estado b)
        {
            Estado resultado = Clonar(a);
            MesclarEm(resultado, b);
            return resultado;
        }

        // Fusão por entidade: lápides primeiro, depois contas/pastas/mensagens/
        // rascunhos pela revisão e completude; origem velha nunca apaga destino novo.
        public static void MesclarEm(Estado destino, Estado origem)
        {
            if (destino == null || origem == null) return;
            Estado outro = Clonar(origem);
            destino.GarantirListas();
            outro.GarantirListas();

            destino.ContasExcluidas = MesclarLapides(
                destino.ContasExcluidas, outro.ContasExcluidas);
            destino.MensagensExcluidas = MesclarLapides(
                destino.MensagensExcluidas, outro.MensagensExcluidas);
            destino.RascunhosExcluidos = MesclarLapides(
                destino.RascunhosExcluidos, outro.RascunhosExcluidos);

            // Duplicatas da mesma caixa (GUIDs diferentes) remapeiam
            // para a sobrevivente antes de fundir entidades: mensagem,
            // pasta e rascunho da duplicata não se perdem nem duplicam.
            Dictionary<string, string> mapaContas =
                IdentidadeConta.CriarMapaRemapeamento(
                    destino.Contas.Concat(outro.Contas),
                    destino.ContasExcluidas);
            IdentidadeConta.RemapearEntidades(destino, mapaContas);
            IdentidadeConta.RemapearEntidades(outro, mapaContas);
            HashSet<string> contasMortas = new HashSet<string>(
                mapaContas.Where(par => par.Value == null)
                    .Select(par => par.Key));
            destino.Rascunhos.RemoveAll(r => contasMortas.Contains(r.ContaId));
            outro.Rascunhos.RemoveAll(r => contasMortas.Contains(r.ContaId));
            destino.Pastas.RemoveAll(p => contasMortas.Contains(p.ContaId));
            outro.Pastas.RemoveAll(p => contasMortas.Contains(p.ContaId));
            destino.Mensagens.RemoveAll(m => contasMortas.Contains(m.ContaId));
            outro.Mensagens.RemoveAll(m => contasMortas.Contains(m.ContaId));

            destino.Contas = MesclarContas(destino.Contas, outro.Contas,
                destino.ContasExcluidas, mapaContas);
            destino.Pastas = MesclarPastas(destino.Pastas, outro.Pastas,
                destino.ContasExcluidas);
            destino.Mensagens = MesclarMensagens(destino.Mensagens, outro.Mensagens,
                destino.ContasExcluidas, destino.MensagensExcluidas);
            destino.Rascunhos = MesclarRascunhos(destino.Rascunhos, outro.Rascunhos,
                destino.RascunhosExcluidos);

            if (outro.Ajustes.Revisao > destino.Ajustes.Revisao)
                destino.Ajustes = outro.Ajustes;
            foreach (ImagemCache imagem in outro.CacheImagens)
                if (!destino.CacheImagens.Any(x => x.Url == imagem.Url))
                    destino.CacheImagens.Add(imagem);

            // Classificador: quem aprendeu por último (revisão própria)
            // manda nos pesos; listas de remetentes fundem sem conflito.
            if (outro.RevisaoClassificador > destino.RevisaoClassificador)
            {
                destino.PesosAprendidos = outro.PesosAprendidos;
                destino.RedeNeural = outro.RedeNeural;
                destino.RemetentesSpam = outro.RemetentesSpam;
                destino.RemetentesConfiaveis = outro.RemetentesConfiaveis;
                destino.RevisaoClassificador = outro.RevisaoClassificador;
            }
            else if (outro.RevisaoClassificador == destino.RevisaoClassificador)
            {
                destino.RemetentesSpam = Unir(destino.RemetentesSpam, outro.RemetentesSpam);
                destino.RemetentesConfiaveis = Unir(
                    destino.RemetentesConfiaveis, outro.RemetentesConfiaveis);
                // Remetente nas duas listas: confiável vence (ação explícita
                // de "não é spam" não pode ser desfeita por cópia velha).
                destino.RemetentesSpam.RemoveAll(
                    r => destino.RemetentesConfiaveis.Contains(r));
                if (destino.RedeNeural == null) destino.RedeNeural = outro.RedeNeural;
            }

            bool outroMaisNovo = outro.Revisao > destino.Revisao ||
                (outro.Revisao == destino.Revisao &&
                 outro.AtualizadoUtc > destino.AtualizadoUtc);
            if (outroMaisNovo &&
                !string.IsNullOrEmpty(outro.DiagnosticoUltimaSincronizacao))
                destino.DiagnosticoUltimaSincronizacao =
                    outro.DiagnosticoUltimaSincronizacao;

            IdentidadeConta.NormalizarDuplicadas(destino);
            destino.Revisao = Math.Max(destino.Revisao, outro.Revisao);
            if (outro.AtualizadoUtc > destino.AtualizadoUtc)
                destino.AtualizadoUtc = outro.AtualizadoUtc;
            destino.VersaoEstado = 6;
            destino.GarantirListas();
        }

        // ---------- lápides / exclusão explícita ----------

        public static void RegistrarExclusao(List<ExclusaoRegistro> lapides,
            string id, long revisao)
        {
            if (string.IsNullOrEmpty(id)) return;
            ExclusaoRegistro existente = lapides.FirstOrDefault(l => l.Id == id);
            if (existente == null)
            {
                lapides.Add(new ExclusaoRegistro
                {
                    Id = id, Revisao = revisao, ExcluidoUtc = DateTime.UtcNow
                });
            }
            else if (revisao > existente.Revisao)
            {
                existente.Revisao = revisao;
                existente.ExcluidoUtc = DateTime.UtcNow;
            }
        }

        public static string ChaveMensagem(Mensagem m)
        {
            if (!string.IsNullOrEmpty(m.IdServidor))
                return m.ContaId + "|" + m.PastaServidor + "|uid|" + m.IdServidor;
            if (!string.IsNullOrEmpty(m.IdMensagem))
                return m.ContaId + "|mid|" +
                    m.IdMensagem.Trim().Trim('<', '>').ToLowerInvariant();
            return m.ContaId + "|local|" + m.IdLocal;
        }

        public static List<ExclusaoRegistro> MesclarLapidesPublico(
            List<ExclusaoRegistro> a, List<ExclusaoRegistro> b)
        {
            return MesclarLapides(a ?? new List<ExclusaoRegistro>(),
                b ?? new List<ExclusaoRegistro>());
        }

        private static List<ExclusaoRegistro> MesclarLapides(
            List<ExclusaoRegistro> a, List<ExclusaoRegistro> b)
        {
            Dictionary<string, ExclusaoRegistro> mapa =
                new Dictionary<string, ExclusaoRegistro>();
            foreach (ExclusaoRegistro l in a.Concat(b))
            {
                if (string.IsNullOrEmpty(l.Id)) continue;
                ExclusaoRegistro atual;
                if (!mapa.TryGetValue(l.Id, out atual) || l.Revisao > atual.Revisao)
                    mapa[l.Id] = l;
            }
            return mapa.Values.ToList();
        }

        private static long RevisaoLapide(List<ExclusaoRegistro> lapides, string id)
        {
            ExclusaoRegistro l = lapides.FirstOrDefault(x => x.Id == id);
            return l == null ? -1 : l.Revisao;
        }

        // ---------- entidades ----------

        private static int CompletudeConta(Conta c)
        {
            int pontos = 0;
            if (!string.IsNullOrEmpty(c.Email)) pontos++;
            if (!string.IsNullOrEmpty(c.Usuario)) pontos++;
            if (!string.IsNullOrEmpty(c.ServidorRecebimento)) pontos++;
            if (!string.IsNullOrEmpty(c.ServidorEnvio)) pontos++;
            if (c.UltimaSincronizacaoUtc != DateTime.MinValue) pontos++;
            return pontos;
        }

        private static List<Conta> MesclarContas(List<Conta> a, List<Conta> b,
            List<ExclusaoRegistro> lapides,
            Dictionary<string, string> mapaContas)
        {
            Dictionary<string, Conta> mapa = new Dictionary<string, Conta>();
            Estado referencia = new Estado();
            referencia.ContasExcluidas = lapides;
            foreach (Conta conta in a.Concat(b))
            {
                if (string.IsNullOrEmpty(conta.Id)) continue;
                string sobrevivente;
                if (mapaContas != null &&
                    mapaContas.TryGetValue(conta.Id, out sobrevivente))
                {
                    if (sobrevivente == null) continue; // excluida explicitamente
                    conta.Id = sobrevivente;
                }
                if (IdentidadeConta.FoiExcluida(referencia, conta)) continue;
                IdentidadeConta.AtualizarChave(conta);
                Conta atual;
                if (!mapa.TryGetValue(conta.Id, out atual))
                {
                    mapa[conta.Id] = conta;
                    continue;
                }
                Conta vencedora = CompararConta(conta, atual) >= 0 ? conta : atual;
                Conta perdedora = vencedora == conta ? atual : conta;
                // Marca de sincronização nunca regride na fusão.
                if (perdedora.UltimaSincronizacaoUtc > vencedora.UltimaSincronizacaoUtc)
                {
                    vencedora.UltimaSincronizacaoUtc = perdedora.UltimaSincronizacaoUtc;
                    vencedora.UltimoErro = perdedora.UltimoErro;
                }
                vencedora.Revisao = Math.Max(conta.Revisao, atual.Revisao);
                mapa[conta.Id] = vencedora;
            }
            return mapa.Values
                .Where(c => c.Revisao > RevisaoLapide(lapides, c.Id))
                .OrderBy(c => c.Email).ToList();
        }

        private static int CompararConta(Conta x, Conta y)
        {
            int c = x.Revisao.CompareTo(y.Revisao);
            if (c != 0) return c;
            c = x.AtualizadoUtc.CompareTo(y.AtualizadoUtc);
            if (c != 0) return c;
            c = CompletudeConta(x).CompareTo(CompletudeConta(y));
            if (c != 0) return c;
            return x.UltimaSincronizacaoUtc.CompareTo(y.UltimaSincronizacaoUtc);
        }

        private static List<Pasta> MesclarPastas(List<Pasta> a, List<Pasta> b,
            List<ExclusaoRegistro> contasExcluidas)
        {
            Dictionary<string, Pasta> mapa =
                new Dictionary<string, Pasta>(StringComparer.OrdinalIgnoreCase);
            foreach (Pasta pasta in a.Concat(b))
            {
                if (pasta.Revisao <= RevisaoLapide(contasExcluidas, pasta.ContaId)) continue;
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
                vencedora.Revisao = Math.Max(pasta.Revisao, atual.Revisao);
                mapa[chave] = vencedora;
            }
            return mapa.Values.ToList();
        }

        // Mensagem duplicada funde preservando corpo completo, favorita, leitura,
        // categoria corrigida e spam local; cabeçalho sozinho não rebaixa completa.
        private static List<Mensagem> MesclarMensagens(List<Mensagem> a,
            List<Mensagem> b, List<ExclusaoRegistro> contasExcluidas,
            List<ExclusaoRegistro> lapides)
        {
            Dictionary<string, Mensagem> mapa = new Dictionary<string, Mensagem>();
            foreach (Mensagem mensagem in a.Concat(b))
            {
                // Mensagem órfã fica: metadado da conta pode voltar de
                // outra cópia. Só some com lápide explícita.
                if (!string.IsNullOrEmpty(mensagem.ContaId) &&
                    mensagem.Revisao <= RevisaoLapide(
                        contasExcluidas, mensagem.ContaId))
                    continue;
                string chave = ChaveMensagem(mensagem);
                Mensagem atual;
                if (!mapa.TryGetValue(chave, out atual))
                {
                    mapa[chave] = mensagem;
                    continue;
                }
                mapa[chave] = MesclarMensagem(atual, mensagem);
            }
            return mapa.Values
                .Where(m => m.Revisao > RevisaoLapide(lapides, ChaveMensagem(m)) &&
                            m.Revisao > RevisaoLapide(lapides, m.IdLocal))
                .OrderByDescending(m => m.DataUtc).ToList();
        }

        private static Mensagem MesclarMensagem(Mensagem x, Mensagem y)
        {
            Mensagem vencedora = CompararMensagem(x, y) >= 0 ? x : y;
            Mensagem perdedora = vencedora == x ? y : x;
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
            if (vencedora.TamanhoServidor <= 0)
                vencedora.TamanhoServidor = perdedora.TamanhoServidor;
            // Conteúdo de anexo já baixado não se perde para metadado.
            if (vencedora.Anexos != null && perdedora.Anexos != null)
                foreach (Anexo anexo in vencedora.Anexos)
                {
                    if (!string.IsNullOrEmpty(anexo.ConteudoBase64)) continue;
                    Anexo antigo = perdedora.Anexos.FirstOrDefault(a =>
                        !string.IsNullOrEmpty(a.ConteudoBase64) &&
                        ((!string.IsNullOrEmpty(anexo.ParteServidor) &&
                          a.ParteServidor == anexo.ParteServidor) ||
                         string.Equals(a.Nome, anexo.Nome,
                             StringComparison.OrdinalIgnoreCase)));
                    if (antigo != null)
                        anexo.ConteudoBase64 = antigo.ConteudoBase64;
                }
            if (string.IsNullOrEmpty(vencedora.IdMensagem))
                vencedora.IdMensagem = perdedora.IdMensagem;
            if (vencedora.Anexos == null || vencedora.Anexos.Count == 0)
                vencedora.Anexos = perdedora.Anexos ?? new List<Anexo>();
            vencedora.Revisao = Math.Max(x.Revisao, y.Revisao);
            if (perdedora.AtualizadoLocalUtc > vencedora.AtualizadoLocalUtc)
                vencedora.AtualizadoLocalUtc = perdedora.AtualizadoLocalUtc;
            return vencedora;
        }

        private static int CompararMensagem(Mensagem x, Mensagem y)
        {
            int c = x.Revisao.CompareTo(y.Revisao);
            if (c != 0) return c;
            c = x.AtualizadoLocalUtc.CompareTo(y.AtualizadoLocalUtc);
            if (c != 0) return c;
            return (x.CorpoBaixado ? 1 : 0).CompareTo(y.CorpoBaixado ? 1 : 0);
        }

        private static List<Rascunho> MesclarRascunhos(List<Rascunho> a,
            List<Rascunho> b, List<ExclusaoRegistro> lapides)
        {
            Dictionary<string, Rascunho> mapa = new Dictionary<string, Rascunho>();
            foreach (Rascunho rascunho in a.Concat(b))
            {
                if (string.IsNullOrEmpty(rascunho.Id)) continue;
                Rascunho atual;
                if (!mapa.TryGetValue(rascunho.Id, out atual) ||
                    rascunho.Revisao > atual.Revisao ||
                    (rascunho.Revisao == atual.Revisao &&
                     rascunho.AtualizadoUtc > atual.AtualizadoUtc))
                    mapa[rascunho.Id] = rascunho;
            }
            return mapa.Values
                .Where(r => r.Revisao > RevisaoLapide(lapides, r.Id))
                .OrderByDescending(r => r.AtualizadoUtc).ToList();
        }

        private static List<string> Unir(List<string> a, List<string> b)
        {
            HashSet<string> conjunto = new HashSet<string>(a);
            foreach (string item in b) conjunto.Add(item);
            return conjunto.ToList();
        }
    }
}
