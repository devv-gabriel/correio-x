// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: guarda de leitura antes de gravar (0.2.9): decide, sem depender
// de API do Windows, se gravar por cima das cópias existentes é seguro.
// Entradas: classificação de cada candidato em disco
// (principal/reserva/temporários): válido, ilegível, vazio ou ausente,
// mais o sinal de que a listagem de temporários falhou.
// Saídas: decisão (pode gravar / recusar / rotacionar preservando), nomes
// ilegíveis a preservar em quarentena e diagnóstico sem conteúdo.
// Invariantes: falha de leitura passageira nunca vira "estado vazio"
// gravado por cima de conta/mensagem; havendo cópia válida fundível, a
// gravação prossegue fundindo e a evidência ilegível não é destruída sem
// necessidade (vai para quarentena, não para o lixo).
// Limites: quem classifica é a Persistência (decifra e desserializa);
// aqui só a regra de decisão, testável com candidatos sintéticos.
// Falhas: recusar é o comportamento seguro quando existe evidência
// gravada e nenhuma cópia válida pode ser fundida: nada é sobrescrito e
// o diagnóstico manda fechar/abrir sem desinstalar.
//
// Origem: a 0.2.8 (de terceiros) trouxe a ideia certa
// (ExigirCopiaLegivelAsync), mas lançava exceção se o principal OU a
// reserva tivesse erro de leitura mesmo havendo outra cópia válida, e a
// guarda só existia dentro de cada etapa, depois de o registro já ter
// sido gravado. Esta versão corrige os dois pontos: recusa só sem
// nenhuma cópia válida fundível, e a Persistência verifica
// espelho+registro+journal antes de gravar qualquer um.
using System;
using System.Collections.Generic;

namespace CorreioX.Servicos
{
    /// <summary>Como um candidato em disco foi classificado na leitura.</summary>
    public enum ClasseCandidato
    {
        // Arquivo não existe: nenhuma evidência, nada a preservar.
        Ausente,
        // Arquivo existe com 0 bytes: não guarda dado nenhum; sozinho não
        // bloqueia gravação, mas também não conta como cópia válida.
        Vazio,
        // Existe, tem conteúdo, mas não pôde ser lido/decifrado/
        // desserializado agora: é evidência de recuperação.
        Ilegivel,
        // Lido, decifrado e desserializado: pode ser fundido.
        Valido
    }

    /// <summary>Um candidato já classificado pela Persistência.</summary>
    public sealed class CandidatoClassificado
    {
        public string Nome = "";
        public ClasseCandidato Classe = ClasseCandidato.Ausente;
        // Verdadeiro para principal/reserva (nomes fixos); temporário é
        // cópia interrompida, também fundível e também evidência.
        public bool Fixo;
    }

    /// <summary>Decisão da guarda para um conjunto de cópias.</summary>
    public sealed class DecisaoGuardaLeitura
    {
        // Verdadeiro quando gravar é seguro: ou não há evidência alguma,
        // ou há pelo menos uma cópia válida para fundir.
        public bool PodeGravar;
        // Verdadeiro quando existe evidência gravada (cópia ilegível ou
        // listagem de temporários falhada) e nenhuma cópia válida: gravar
        // destruiria a única prova do que existia.
        public bool Recusar;
        public int Validos;
        public int Ilegiveis;
        public int Vazios;
        // Nomes ilegíveis que a gravação deve preservar em quarentena
        // (renomear para nome ".ilegivel-...") em vez de apagar.
        public List<string> PreservarIlegiveis = new List<string>();
        // Listagem de temporários falhou: não limpar temporários nesta
        // gravação, porque um deles pode ser evidência não vista.
        public bool PreservarTemporarios;
        public string Diagnostico = "";
    }

    public static class GuardaLeitura
    {
        /// <summary>
        /// Regra central (0.2.9): recusar somente se existe evidência
        /// gravada e nenhuma cópia válida (principal, reserva ou
        /// temporário) pode ser fundida. Uma cópia válida + outra
        /// ilegível recupera fundindo a válida e preservando a ilegível
        /// em quarentena; arquivo vazio sozinho não bloqueia nem conta
        /// como válido. listagemFalhou conta como evidência desconhecida:
        /// sem cópia válida, recusa; com cópia válida, grava sem limpar
        /// temporários.
        /// </summary>
        public static DecisaoGuardaLeitura Avaliar(
            IEnumerable<CandidatoClassificado> candidatos,
            bool listagemFalhou, string rotulo)
        {
            DecisaoGuardaLeitura decisao = new DecisaoGuardaLeitura();
            if (candidatos != null)
            {
                foreach (CandidatoClassificado candidato in candidatos)
                {
                    if (candidato == null) continue;
                    switch (candidato.Classe)
                    {
                        case ClasseCandidato.Valido:
                            decisao.Validos++;
                            break;
                        case ClasseCandidato.Ilegivel:
                            decisao.Ilegiveis++;
                            if (!string.IsNullOrEmpty(candidato.Nome))
                                decisao.PreservarIlegiveis.Add(candidato.Nome);
                            break;
                        case ClasseCandidato.Vazio:
                            decisao.Vazios++;
                            break;
                    }
                }
            }
            bool evidencia = decisao.Ilegiveis > 0 || listagemFalhou;
            decisao.PreservarTemporarios = listagemFalhou;
            decisao.Recusar = evidencia && decisao.Validos == 0;
            decisao.PodeGravar = !decisao.Recusar;
            decisao.Diagnostico = (rotulo ?? "copias") + ": " +
                decisao.Validos + " valida(s), " + decisao.Ilegiveis +
                " ilegivel(is), " + decisao.Vazios + " vazia(s)" +
                (listagemFalhou ? ", listagem de temporarios falhou" : "") +
                (decisao.Recusar
                    ? "; gravacao recusada para nao sobrescrever a " +
                      "evidencia sem copia valida fundivel"
                    : decisao.Ilegiveis > 0
                        ? "; copia valida fundida e evidencia ilegivel " +
                          "preservada em quarentena"
                        : "") + ".";
            return decisao;
        }

        /// <summary>Nome de quarentena: fora dos nomes fixos e do prefixo
        /// temporário, para a evidência não ser relida nem limpa depois.</summary>
        public static string NomeQuarentena(string nome, string sufixoUnico)
        {
            return nome + ".ilegivel-" + sufixoUnico;
        }
    }
}
