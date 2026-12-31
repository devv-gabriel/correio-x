// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: modelos persistidos do espelho local (conta, pasta, mensagem,
// anexo, rascunho, ajustes, lápides) e presets de provedor.
// Entradas: dados vindos da tela, da rede já analisada e da desserialização
// do estado cifrado.
// Saídas: objetos DataContract serializáveis; GarantirListas normaliza nulos
// e tetos vindos de versões antigas.
// Invariantes: nenhuma senha mora aqui (só PasswordVault); categoria/spam
// são só locais; identidade da caixa é a chave canônica.
// Limites: preset não garante login: Gmail/Yahoo/iCloud pedem senha de
// aplicativo e Outlook exige OAuth2, que este app não usa.
// Falhas: campo ausente em estado antigo vira padrão seguro em
// GarantirListas, sem inventar conta nem servidor.
//
// Modelos do domínio. Nenhuma senha mora aqui: segredo só no PasswordVault.
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace CorreioX.Dominio
{
    [DataContract]
    // Conta configurada. Revisão/atualização decidem a fusão entre cópias;
    // UltimoErro é diagnóstico legível, nunca senha nem conteúdo de mensagem.
    public sealed class Conta
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string Nome { get; set; }
        [DataMember] public string Email { get; set; }
        [DataMember] public string Usuario { get; set; }
        [DataMember] public string Provedor { get; set; }
        // "imap" ou "pop3" para receber; envio sempre SMTP.
        [DataMember] public string ProtocoloRecebimento { get; set; }
        [DataMember] public string ServidorRecebimento { get; set; }
        [DataMember] public int PortaRecebimento { get; set; }
        // true = TLS implícito; false = STARTTLS exigido (sem downgrade).
        [DataMember] public bool TlsImplicitoRecebimento { get; set; }
        [DataMember] public string ServidorEnvio { get; set; }
        [DataMember] public int PortaEnvio { get; set; }
        [DataMember] public bool TlsImplicitoEnvio { get; set; }
        // Autenticação somente por senha. Quando o provedor exige, é a senha
        // de aplicativo revogável; a senha principal pode ser recusada.
        [DataMember] public DateTime UltimaSincronizacaoUtc { get; set; }
        [DataMember] public long Revisao { get; set; }
        [DataMember] public DateTime AtualizadoUtc { get; set; }
        [DataMember] public string UltimoErro { get; set; }
        // Identidade canônica da caixa (0.2.6): protocolo|servidor|porta|usuário
        // normalizados. Duas contas com a mesma chave são a mesma caixa.
        [DataMember] public string ChaveCanonica { get; set; }

        public Conta()
        {
            Id = Guid.NewGuid().ToString("N");
            Nome = ""; Email = ""; Usuario = ""; Provedor = "Manual";
            ProtocoloRecebimento = "imap";
            ServidorRecebimento = ""; PortaRecebimento = 993; TlsImplicitoRecebimento = true;
            ServidorEnvio = ""; PortaEnvio = 465; TlsImplicitoEnvio = true;
            UltimoErro = ""; ChaveCanonica = "";
            UltimaSincronizacaoUtc = DateTime.MinValue;
            AtualizadoUtc = DateTime.UtcNow;
        }
    }

    [DataContract]
    // Pasta do servidor ou local. Escopo e contagens descrevem a última
    // conferência: o que deveria estar completo no espelho e o que falta.
    public sealed class Pasta
    {
        [DataMember] public string ContaId { get; set; }
        // Nome no servidor (IMAP) ou nome local ("INBOX", "Enviados locais"...).
        [DataMember] public string NomeServidor { get; set; }
        [DataMember] public string NomeExibicao { get; set; }
        [DataMember] public bool SomenteLocal { get; set; }
        [DataMember] public int TotalServidor { get; set; }
        [DataMember] public long UidValidade { get; set; }
        [DataMember] public long MaiorUid { get; set; }
        // Escopo configurado da última conferência: quantas mensagens
        // recentes desta pasta devem estar completas no espelho local.
        [DataMember] public int EscopoConfigurado { get; set; }
        [DataMember] public int TotalEscopoServidor { get; set; }
        [DataMember] public int CompletasLocaisEscopo { get; set; }
        [DataMember] public int PendentesEscopo { get; set; }
        [DataMember] public DateTime UltimaConferenciaUtc { get; set; }
        [DataMember] public long Revisao { get; set; }

        public Pasta() { ContaId = ""; NomeServidor = ""; NomeExibicao = ""; }
    }

    [DataContract]
    public sealed class Anexo
    {
        [DataMember] public string Nome { get; set; }
        [DataMember] public string TipoMime { get; set; }
        [DataMember] public long Tamanho { get; set; }
        // Bytes em base64 somente dentro do teto local; acima dele ficam
        // os metadados e a parte do servidor para baixar sob demanda.
        [DataMember] public string ConteudoBase64 { get; set; }
        [DataMember] public string ParteServidor { get; set; }
        [DataMember] public string Codificacao { get; set; }
        // Content-ID de imagem embutida (cid:), sem rede (0.3.0).
        [DataMember] public string IdConteudo { get; set; }

        public Anexo()
        {
            Nome = "anexo"; TipoMime = "application/octet-stream";
            ConteudoBase64 = ""; ParteServidor = ""; Codificacao = ""; IdConteudo = "";
        }

        public string TamanhoTexto
        {
            get
            {
                if (Tamanho < 1024) return Tamanho + " B";
                if (Tamanho < 1024 * 1024) return (Tamanho / 1024) + " KB";
                return (Tamanho / (1024 * 1024)) + " MB";
            }
        }
    }

    [DataContract]
    // Mensagem do espelho local. CorpoBaixado separa completa de só cabeçalho;
    // revisão/atualização local preservam favorita, leitura e categoria corrigida na fusão.
    public sealed class Mensagem
    {
        [DataMember] public string IdLocal { get; set; }
        [DataMember] public string ContaId { get; set; }
        [DataMember] public string PastaServidor { get; set; }
        // UID IMAP ou UIDL POP3; vazio quando a mensagem não veio do servidor
        // (enviada local, por exemplo). Resíduo de demonstração de versão antiga
        // também pode vir vazio, mas é removido na limpeza, não é conta nova.
        [DataMember] public string IdServidor { get; set; }
        [DataMember] public string Remetente { get; set; }
        [DataMember] public string RemetenteEmail { get; set; }
        [DataMember] public string Destinatarios { get; set; }
        [DataMember] public string Assunto { get; set; }
        [DataMember] public DateTime DataUtc { get; set; }
        [DataMember] public string Previa { get; set; }
        [DataMember] public string CorpoTexto { get; set; }
        [DataMember] public string CorpoHtml { get; set; }
        [DataMember] public bool CorpoBaixado { get; set; }
        [DataMember] public bool Lida { get; set; }
        [DataMember] public bool Favorita { get; set; }
        [DataMember] public bool Demonstracao { get; set; }
        [DataMember] public string IdMensagem { get; set; }
        [DataMember] public string ResponderPara { get; set; }
        [DataMember] public string CabecalhosSeguranca { get; set; }
        [DataMember] public bool TemAnexo { get; set; }
        [DataMember] public long TamanhoServidor { get; set; }
        [DataMember] public bool CategoriaCorrigida { get; set; }
        [DataMember] public double ConfiancaCategoria { get; set; }
        [DataMember] public string MotivosCategoria { get; set; }
        [DataMember] public double ProbabilidadeSpam { get; set; }
        // Categoria e spam existem SOMENTE no espelho local.
        [DataMember] public string Categoria { get; set; }
        [DataMember] public int PontosSpam { get; set; }
        [DataMember] public string MotivosSpam { get; set; }
        [DataMember] public bool SpamLocal { get; set; }
        [DataMember] public List<Anexo> Anexos { get; set; }
        [DataMember] public long Revisao { get; set; }
        [DataMember] public DateTime AtualizadoLocalUtc { get; set; }

        public Mensagem()
        {
            IdLocal = Guid.NewGuid().ToString("N");
            ContaId = ""; PastaServidor = "INBOX"; IdServidor = "";
            Remetente = ""; RemetenteEmail = ""; Destinatarios = "";
            Assunto = "(sem assunto)"; DataUtc = DateTime.UtcNow;
            Previa = ""; CorpoTexto = ""; CorpoHtml = "";
            Categoria = "Gerais"; MotivosSpam = ""; IdMensagem = "";
            ResponderPara = ""; CabecalhosSeguranca = ""; MotivosCategoria = "";
            AtualizadoLocalUtc = DateTime.UtcNow;
            Anexos = new List<Anexo>();
        }

        public string DataTexto
        {
            get
            {
                DateTime local = DataUtc.ToLocalTime();
                DateTime hoje = DateTime.Now.Date;
                if (local.Date == hoje) return local.ToString("HH:mm");
                if (local.Date == hoje.AddDays(-1)) return "ontem";
                if (local.Year == DateTime.Now.Year) return local.ToString("dd/MM");
                return local.ToString("dd/MM/yyyy");
            }
        }

        public string RemetenteTexto
        {
            get { return string.IsNullOrEmpty(Remetente) ? RemetenteEmail : Remetente; }
        }
    }

    [DataContract]
    public sealed class Rascunho
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string ContaId { get; set; }
        [DataMember] public string Para { get; set; }
        [DataMember] public string Cc { get; set; }
        [DataMember] public string Assunto { get; set; }
        [DataMember] public string Corpo { get; set; }
        [DataMember] public List<Anexo> Anexos { get; set; }
        [DataMember] public DateTime AtualizadoUtc { get; set; }
        [DataMember] public long Revisao { get; set; }

        public Rascunho()
        {
            Id = Guid.NewGuid().ToString("N");
            ContaId = ""; Para = ""; Cc = ""; Assunto = ""; Corpo = "";
            Anexos = new List<Anexo>();
            AtualizadoUtc = DateTime.UtcNow;
        }
    }

    [DataContract]
    public sealed class Ajustes
    {
        // Campo antigo mantido só para migrar estado da 0.1.x; a 0.2 remove
        // todas as mensagens de demonstração e não oferece mais a opção.
        [DataMember] public bool MostrarDemonstracao { get; set; }
        [DataMember] public bool ImagensRemotas { get; set; }
        [DataMember] public bool Notificacoes { get; set; }
        [DataMember] public int TetoPorPasta { get; set; }
        // 0.3.0: máximo do provedor = todas as mensagens que o provedor
        // expõe nas pastas selecionáveis (exceto duplicata All Mail),
        // em lotes retomáveis; armazenamento pode parar explícito.
        [DataMember] public bool EscopoMaximoProvedor { get; set; }
        [DataMember] public int TetoPastasSecundarias { get; set; }
        // Permissão de imagens remotas por remetente, revogável.
        [DataMember] public List<string> RemetentesImagensPermitidas { get; set; }
        [DataMember] public List<string> RemetentesImagensNegadas { get; set; }
        [DataMember] public bool SincronizacaoSegundoPlano { get; set; }
        [DataMember] public int IntervaloSegundoPlanoMinutos { get; set; }
        [DataMember] public long Revisao { get; set; }

        public Ajustes()
        {
            MostrarDemonstracao = false;
            ImagensRemotas = false;
            Notificacoes = true;
            TetoPorPasta = 50;
            EscopoMaximoProvedor = false;
            TetoPastasSecundarias = 20;
            RemetentesImagensPermitidas = new List<string>();
            RemetentesImagensNegadas = new List<string>();
            SincronizacaoSegundoPlano = true;
            IntervaloSegundoPlanoMinutos = 30;
        }
    }

    [DataContract]
    // Cache cifrado de imagem remota permitida: fica dentro do Estado,
    // portanto dentro do espelho cifrado, nunca em arquivo solto claro.
    public sealed class ImagemCache
    {
        [DataMember] public string Url { get; set; }
        [DataMember] public string TipoMime { get; set; }
        [DataMember] public string ConteudoBase64 { get; set; }
        [DataMember] public DateTime BaixadaUtc { get; set; }
        public ImagemCache() { Url=""; TipoMime=""; ConteudoBase64=""; BaixadaUtc=DateTime.UtcNow; }
    }

    [DataContract]
    public sealed class ExclusaoRegistro
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public long Revisao { get; set; }
        [DataMember] public DateTime ExcluidoUtc { get; set; }
        public ExclusaoRegistro() { Id = ""; ExcluidoUtc = DateTime.UtcNow; }
    }

    [DataContract]
    // Estado inteiro do espelho cifrado. Revisão geral e do classificador
    // evitam que retrato velho sobrescreva entidade mais nova na fusão.
    public sealed class Estado
    {
        [DataMember] public List<Conta> Contas { get; set; }
        [DataMember] public List<Pasta> Pastas { get; set; }
        [DataMember] public List<Mensagem> Mensagens { get; set; }
        [DataMember] public List<Rascunho> Rascunhos { get; set; }
        [DataMember] public Ajustes Ajustes { get; set; }
        // Aprendizado local do classificador: termo -> categoria -> peso.
        [DataMember] public Dictionary<string, Dictionary<string, int>> PesosAprendidos { get; set; }
        // Remetentes marcados pelo usuário como spam ou confiáveis (só local).
        [DataMember] public List<string> RemetentesSpam { get; set; }
        [DataMember] public List<string> RemetentesConfiaveis { get; set; }
        [DataMember] public List<ImagemCache> CacheImagens { get; set; }
        [DataMember] public CorreioX.Servicos.RedeNeuralEstado RedeNeural { get; set; }
        [DataMember] public string DiagnosticoUltimaSincronizacao { get; set; }
        [DataMember] public int VersaoEstado { get; set; }
        [DataMember] public long Revisao { get; set; }
        [DataMember] public long RevisaoClassificador { get; set; }
        // Lápides: exclusão explícita não ressuscita na fusão com reserva.
        [DataMember] public List<ExclusaoRegistro> ContasExcluidas { get; set; }
        [DataMember] public List<ExclusaoRegistro> MensagensExcluidas { get; set; }
        [DataMember] public List<ExclusaoRegistro> RascunhosExcluidos { get; set; }
        [DataMember] public DateTime AtualizadoUtc { get; set; }

        public Estado()
        {
            Contas = new List<Conta>();
            Pastas = new List<Pasta>();
            Mensagens = new List<Mensagem>();
            Rascunhos = new List<Rascunho>();
            Ajustes = new Ajustes();
            PesosAprendidos = new Dictionary<string, Dictionary<string, int>>();
            RemetentesSpam = new List<string>();
            RemetentesConfiaveis = new List<string>();
            CacheImagens = new List<ImagemCache>();
            DiagnosticoUltimaSincronizacao = "";
            VersaoEstado = 6;
            ContasExcluidas = new List<ExclusaoRegistro>();
            MensagensExcluidas = new List<ExclusaoRegistro>();
            RascunhosExcluidos = new List<ExclusaoRegistro>();
            AtualizadoUtc = DateTime.UtcNow;
        }

        // Normalização defensiva após desserializar: estado antigo ou parcial
        // ganha listas e padrões seguros aqui, antes de qualquer fusão ou tela.
        public void GarantirListas()
        {
            if (Contas == null) Contas = new List<Conta>();
            if (Pastas == null) Pastas = new List<Pasta>();
            if (Mensagens == null) Mensagens = new List<Mensagem>();
            if (Rascunhos == null) Rascunhos = new List<Rascunho>();
            if (Ajustes == null) Ajustes = new Ajustes();
            if (PesosAprendidos == null) PesosAprendidos = new Dictionary<string, Dictionary<string, int>>();
            if (RemetentesSpam == null) RemetentesSpam = new List<string>();
            if (RemetentesConfiaveis == null) RemetentesConfiaveis = new List<string>();
            if (CacheImagens == null) CacheImagens = new List<ImagemCache>();
            if (Ajustes.RemetentesImagensPermitidas == null) Ajustes.RemetentesImagensPermitidas = new List<string>();
            if (Ajustes.RemetentesImagensNegadas == null) Ajustes.RemetentesImagensNegadas = new List<string>();
            // Legado: interruptor global antigo não vira permissão ampla;
            // imagens voltam desligadas até perguntar por mensagem.
            Ajustes.ImagensRemotas = false;
            if (ContasExcluidas == null) ContasExcluidas = new List<ExclusaoRegistro>();
            if (MensagensExcluidas == null) MensagensExcluidas = new List<ExclusaoRegistro>();
            if (RascunhosExcluidos == null) RascunhosExcluidos = new List<ExclusaoRegistro>();
            foreach (Conta c in Contas)
            {
                if (c.Nome == null) c.Nome = "";
                if (c.Email == null) c.Email = "";
                if (c.Usuario == null) c.Usuario = "";
                if (c.Provedor == null) c.Provedor = "Manual";
                if (c.ProtocoloRecebimento == null) c.ProtocoloRecebimento = "imap";
                if (c.ServidorRecebimento == null) c.ServidorRecebimento = "";
                if (c.ServidorEnvio == null) c.ServidorEnvio = "";
                if (c.UltimoErro == null) c.UltimoErro = "";
                if (c.ChaveCanonica == null) c.ChaveCanonica = "";
            }
            foreach (Mensagem m in Mensagens)
            {
                if (m.Anexos == null) m.Anexos = new List<Anexo>();
                foreach (Anexo a in m.Anexos)
                {
                    if (a.Nome == null) a.Nome = "anexo";
                    if (a.TipoMime == null) a.TipoMime = "application/octet-stream";
                    if (a.ConteudoBase64 == null) a.ConteudoBase64 = "";
                    if (a.ParteServidor == null) a.ParteServidor = "";
                    if (a.Codificacao == null) a.Codificacao = "";
                    if (a.IdConteudo == null) a.IdConteudo = "";
                }
            }
            foreach (Rascunho r in Rascunhos)
            {
                if (r.Anexos == null) r.Anexos = new List<Anexo>();
                foreach (Anexo a in r.Anexos)
                {
                    if (a.ConteudoBase64 == null) a.ConteudoBase64 = "";
                    if (a.ParteServidor == null) a.ParteServidor = "";
                    if (a.Codificacao == null) a.Codificacao = "";
                }
            }
            if (DiagnosticoUltimaSincronizacao == null) DiagnosticoUltimaSincronizacao = "";
            if (Ajustes.TetoPorPasta < 10 || Ajustes.TetoPorPasta > 100000) Ajustes.TetoPorPasta = 50;
            if (Ajustes.TetoPastasSecundarias < 10 || Ajustes.TetoPastasSecundarias > 100000) Ajustes.TetoPastasSecundarias = 20;
            if (Ajustes.IntervaloSegundoPlanoMinutos < 15) Ajustes.IntervaloSegundoPlanoMinutos = 30;
        }
    }

    /// <summary>Presets de provedor. Todos somente TLS; nada de porta em claro.</summary>
    public static class Presets
    {
        // Preset só preenche servidor/porta/TLS conhecidos; usuário, e-mail e
        // senha de aplicativo continuam sendo da pessoa, conferidos no diagnóstico.
        public static Conta Criar(string provedor)
        {
            Conta c = new Conta();
            c.Provedor = provedor;
            switch (provedor)
            {
                case "Gmail":
                    c.ServidorRecebimento = "imap.gmail.com"; c.PortaRecebimento = 993; c.TlsImplicitoRecebimento = true;
                    c.ServidorEnvio = "smtp.gmail.com"; c.PortaEnvio = 465; c.TlsImplicitoEnvio = true;
                    break;
                case "Outlook":
                    c.ServidorRecebimento = "outlook.office365.com"; c.PortaRecebimento = 993; c.TlsImplicitoRecebimento = true;
                    c.ServidorEnvio = "smtp.office365.com"; c.PortaEnvio = 587; c.TlsImplicitoEnvio = false;
                    break;
                case "Yahoo":
                    c.ServidorRecebimento = "imap.mail.yahoo.com"; c.PortaRecebimento = 993; c.TlsImplicitoRecebimento = true;
                    c.ServidorEnvio = "smtp.mail.yahoo.com"; c.PortaEnvio = 465; c.TlsImplicitoEnvio = true;
                    break;
                case "iCloud":
                    c.ServidorRecebimento = "imap.mail.me.com"; c.PortaRecebimento = 993; c.TlsImplicitoRecebimento = true;
                    c.ServidorEnvio = "smtp.mail.me.com"; c.PortaEnvio = 587; c.TlsImplicitoEnvio = false;
                    break;
                default:
                    c.Provedor = "Manual";
                    break;
            }
            return c;
        }

        public static string DicaSenha(string provedor)
        {
            switch (provedor)
            {
                case "Gmail":
                    return "Gmail pessoal: ligue a verificacao em duas etapas e gere uma senha de aplicativo de 16 digitos. A senha principal e recusada. Trocar a senha principal revoga as senhas de aplicativo. Contas de trabalho/escola podem ser restritas pelo administrador.";
                case "Outlook":
                    return "Outlook.com/Hotmail/Live e Microsoft 365 nao aceitam mais IMAP/POP/SMTP so com senha ou senha de aplicativo: a Microsoft exige autenticacao moderna (OAuth2), que este app nao usa. Nao adianta gerar senha de aplicativo para este preset.";
                case "Yahoo":
                    return "Yahoo: gere senha de aplicativo nas configuracoes de seguranca; a senha principal e recusada. Se a opcao nao aparecer, o Yahoo pode exigir uso habitual da conta por alguns dias. Revogue manualmente quando nao usar mais.";
                case "iCloud":
                    return "iCloud: exige verificacao em duas etapas e senha especifica de aplicativo. Nao ha POP. No IMAP o usuario costuma ser so o nome antes do @; no SMTP, o endereco completo.";
                default:
                    return "Use senha de aplicativo revogavel se o provedor oferecer; senao, a senha da conta. A senha principal pode ser recusada. Nunca envie a senha no chat.";
            }
        }
    }
}
