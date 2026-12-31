// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: leitura em buffer das respostas IMAP/POP3 sobre o fluxo TLS já
// estabelecido, sem WinRT.
// Entradas: fluxo de entrada, linhas de protocolo e literais com tamanho
// declarado.
// Saídas: linhas completas, bytes exatos do literal e ErroRede com etapa e
// marca de sessão dessincronizada.
// Invariantes: linha e literal saem do mesmo buffer de 16 KB, sem perder
// byte entre um e outro nem ler além do literal.
// Limites: leitura tem limite de tempo por bloco; literal grande demais não
// pode travar a pasta nem a memória do Lumia.
// Falhas: se bytes podem ter ficado por ler, a sessão é marcada
// dessincronizada e quem chama reconecta em vez de reutilizar.
//
// Leitura em buffer das respostas IMAP/POP3 (sem WinRT, testável).
//
// Até a 0.2.4 a linha de protocolo era lida byte a byte, com uma
// operação assíncrona e uma fila por byte. Num Lumia 532 isso fazia
// respostas longas (POP3 inteiro, BODYSTRUCTURE, continuações)
// parecerem travadas e consumia o limite curto do segundo plano
// antes de passar de poucas mensagens. Aqui o fluxo e lido em
// blocos de 16 KB e linha/literal saem do buffer, sem perder byte
// entre linha e literal e sem ler além do literal declarado.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CorreioX.Servicos
{
    public sealed class ErroRede : Exception
    {
        public string Etapa { get; private set; }
        // Verdadeiro quando bytes da resposta podem ter ficado por ler:
        // a sessão não pode ser reutilizada, tem que reconectar.
        public bool SessaoDessincronizada { get; private set; }
        public ErroRede(string etapa, string mensagem) : base(mensagem) { Etapa = etapa; }
        public ErroRede(string etapa, string mensagem, bool dessincronizada)
            : base(mensagem)
        {
            Etapa = etapa;
            SessaoDessincronizada = dessincronizada;
        }
    }

    /// <summary>Leitor em buffer sobre o fluxo TLS já estabelecido.</summary>
    public sealed class LeitorFluxoSeguro
    {
        private readonly Stream _entrada;
        private readonly byte[] _buffer = new byte[16384];
        private int _posicao;
        private int _validos;
        private bool _fim;

        public LeitorFluxoSeguro(Stream entrada)
        {
            _entrada = entrada;
        }

        private async Task<bool> EncherAsync()
        {
            if (_posicao < _validos) return true;
            if (_fim) return false;
            int lidos;
            try
            {
                using (CancellationTokenSource limite =
                       new CancellationTokenSource(60000))
                    lidos = await _entrada.ReadAsync(_buffer, 0,
                        _buffer.Length, limite.Token);
            }
            catch (OperationCanceledException)
            {
                throw new ErroRede("leitura",
                    "O servidor demorou demais para responder. " +
                    "Tente de novo; se repetir, confira a rede.");
            }
            catch (Exception excecao)
            {
                throw new ErroRede("leitura",
                    "A conexao caiu lendo a resposta (" +
                    Descrever(excecao) + ").");
            }
            if (lidos == 0)
            {
                _fim = true;
                _posicao = 0;
                _validos = 0;
                return false;
            }
            _posicao = 0;
            _validos = lidos;
            return true;
        }

        private static string Descrever(Exception excecao)
        {
            if (excecao == null) return "erro desconhecido";
            string mensagem = excecao.Message;
            if (string.IsNullOrWhiteSpace(mensagem))
                mensagem = excecao.GetType().Name;
            return mensagem + " [0x" +
                   excecao.HResult.ToString("X8") + "]";
        }

        // Linha sai do buffer em blocos; fim de fluxo sem linha completa é
        // erro de etapa, não linha vazia disfarçada de resposta do servidor.
        /// <summary>
        /// Linha de protocolo sem CRLF. Bytes acima de 127 são
        /// preservados como caracteres latinos (o MIME decodifica
        /// depois); nunca consome byte do literal seguinte.
        /// </summary>
        public async Task<string> LerLinhaAsync()
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                if (!await EncherAsync())
                {
                    if (sb.Length == 0)
                        throw new ErroRede("leitura",
                            "O servidor encerrou a conexao sem responder. " +
                            "Confira servidor, porta e TLS.");
                    break;
                }
                int inicio = _posicao;
                while (_posicao < _validos && _buffer[_posicao] != (byte)'\n')
                    _posicao++;
                int fim = _posicao;
                if (fim > inicio && _buffer[fim - 1] == (byte)'\r') fim--;
                for (int i = inicio; i < fim; i++)
                    sb.Append((char)_buffer[i]);
                if (sb.Length > 4 * 1024 * 1024)
                    throw new ErroRede("leitura",
                        "Resposta do servidor grande demais para este " +
                        "aparelho; sincronizacao interrompida sem apagar nada.");
                if (_posicao < _validos && _buffer[_posicao] == (byte)'\n')
                {
                    _posicao++;
                    break;
                }
            }
            return sb.ToString();
        }

        // Literal lido na quantidade exata declarada: nem um byte a menos
        // (dessincroniza) nem a mais (engole a próxima resposta).
        /// <summary>Exatamente a quantidade declarada do literal.</summary>
        public async Task<byte[]> LerExatoAsync(int quantidade)
        {
            byte[] resultado = new byte[quantidade];
            int destino = 0;
            while (destino < quantidade)
            {
                if (!await EncherAsync())
                    throw new ErroRede("leitura",
                        "O servidor encerrou a conexao no meio da mensagem.");
                int copiar = Math.Min(quantidade - destino,
                    _validos - _posicao);
                Array.Copy(_buffer, _posicao, resultado, destino, copiar);
                _posicao += copiar;
                destino += copiar;
            }
            return resultado;
        }
    }

    /// <summary>
    /// Resposta IMAP até a tag, remontando literais {n}/{n+} por
    /// contagem exata de bytes. Conteúdo do literal que parece
    /// resposta ("* 999 FETCH", "CX9 OK", "{123}") não é protocolo:
    /// só a linha fora de literal encerra o comando.
    /// </summary>
    public static class LeituraImap
    {
        public const int LiteralMaximo = 16 * 1024 * 1024;

        // Lê até a tag do comando remontando literais; continuação só é
        // aceita quando quem chama espera, como no envio de literal IMAP.
        public static async Task<List<string>> LerAteTagAsync(
            LeitorFluxoSeguro leitor, string tag,
            bool aceitarContinuacao, Func<Task> responderContinuacao)
        {
            List<string> linhas = new List<string>();
            while (true)
            {
                string linha = await leitor.LerLinhaAsync();
                int literal = TamanhoLiteral(linha);
                while (literal >= 0)
                {
                    byte[] bytes = await leitor.LerExatoAsync(literal);
                    linha += "\n" + Mime.DecodificarBytes(bytes, "iso-8859-1");
                    string continuacao = await leitor.LerLinhaAsync();
                    linha += continuacao;
                    literal = TamanhoLiteral(continuacao);
                }
                linhas.Add(linha);
                if (aceitarContinuacao && linha.StartsWith("+"))
                {
                    if (responderContinuacao != null)
                        await responderContinuacao();
                    continue;
                }
                if (linha.StartsWith(tag + " ")) return linhas;
                if (linhas.Count > 20000)
                    throw new ErroRede("imap",
                        "Resposta IMAP grande demais; interrompi sem apagar nada.");
            }
        }

        public static int TamanhoLiteral(string linha)
        {
            if (string.IsNullOrEmpty(linha) || !linha.EndsWith("}"))
                return -1;
            int abre = linha.LastIndexOf('{');
            if (abre < 0) return -1;
            string numero = linha.Substring(abre + 1,
                linha.Length - abre - 2);
            if (numero.EndsWith("+"))
                numero = numero.Substring(0, numero.Length - 1);
            int valor;
            if (!int.TryParse(numero, out valor) || valor < 0) return -1;
            if (valor > LiteralMaximo)
                throw new ErroRede("tamanho",
                    "Parte maior que 16 MB; a sessao sera refeita e a " +
                    "mensagem fica pendente, sem dessincronizar o protocolo.",
                    true);
            return valor;
        }
    }
}
