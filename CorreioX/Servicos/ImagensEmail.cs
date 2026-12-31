// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: regras puras de imagens de e-mail (0.3.0): permissão por
// remetente, URLs remotas, cid: embutido e cache limitado.
// Invariantes: imagem remota desligada por padrão; nada baixa sem
// permissão nesta mensagem ou remetente permitido; "nunca" vence.
// Limites: no máximo 30 imagens por mensagem, 2 MB por imagem e
// 20 MB de cache cifrado; HTTP só é aceito após permissão explícita,
// HTTPS é o caminho normal e cookies nunca são usados pela tela.
using System;
using System.Collections.Generic;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public enum PermissaoImagens { Perguntar, Permitidas, Negadas }

    public static class ImagensEmail
    {
        public const int MaximoPorMensagem = 30;
        public const int MaximoBytesImagem = 2 * 1024 * 1024;
        public const int MaximoBytesCache = 20 * 1024 * 1024;

        public static string NormalizarRemetente(string email)
        {
            return (email ?? "").Trim().Trim('<', '>').ToLowerInvariant();
        }

        public static PermissaoImagens Decidir(Ajustes ajustes, string remetente)
        {
            string chave = NormalizarRemetente(remetente);
            if (ajustes == null || chave.Length == 0) return PermissaoImagens.Perguntar;
            if (Contem(ajustes.RemetentesImagensNegadas, chave))
                return PermissaoImagens.Negadas;
            if (Contem(ajustes.RemetentesImagensPermitidas, chave))
                return PermissaoImagens.Permitidas;
            return PermissaoImagens.Perguntar;
        }

        private static bool Contem(List<string> lista, string chave)
        {
            if (lista == null) return false;
            foreach (string item in lista)
                if (NormalizarRemetente(item) == chave) return true;
            return false;
        }

        public static void Registrar(Ajustes ajustes, string remetente, bool permitir)
        {
            if (ajustes == null) return;
            string chave = NormalizarRemetente(remetente);
            if (chave.Length == 0) return;
            if (ajustes.RemetentesImagensPermitidas == null)
                ajustes.RemetentesImagensPermitidas = new List<string>();
            if (ajustes.RemetentesImagensNegadas == null)
                ajustes.RemetentesImagensNegadas = new List<string>();
            ajustes.RemetentesImagensPermitidas.RemoveAll(
                x => NormalizarRemetente(x) == chave);
            ajustes.RemetentesImagensNegadas.RemoveAll(
                x => NormalizarRemetente(x) == chave);
            (permitir ? ajustes.RemetentesImagensPermitidas
                      : ajustes.RemetentesImagensNegadas).Add(chave);
        }

        public static bool UrlRemotaAceitavel(string url)
        {
            Uri uri;
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out uri))
                return false;
            if (uri.Scheme != "https" && uri.Scheme != "http") return false;
            if (string.IsNullOrEmpty(uri.Host)) return false;
            // Credencial embutida na URL é sinal de golpe/confusão.
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            return true;
        }

        public static List<string> ExtrairRemotas(string html)
        {
            List<string> urls = new List<string>();
            if (string.IsNullOrEmpty(html)) return urls;
            int i = 0;
            while (i < html.Length && urls.Count < MaximoPorMensagem)
            {
                int inicio = html.IndexOf("<img", i, StringComparison.OrdinalIgnoreCase);
                if (inicio < 0) break;
                int fim = html.IndexOf('>', inicio);
                if (fim < 0) break;
                string tag = html.Substring(inicio, fim - inicio + 1);
                string src = Mime.ValorAtributo(tag, "src");
                if (UrlRemotaAceitavel(src) && !urls.Contains(src)) urls.Add(src);
                i = fim + 1;
            }
            return urls;
        }

        public static bool TipoImagemAceitavel(string tipoMime, byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 ||
                bytes.Length > MaximoBytesImagem) return false;
            string tipo = (tipoMime ?? "").Split(';')[0].Trim().ToLowerInvariant();
            if (tipo != "image/png" && tipo != "image/jpeg" &&
                tipo != "image/gif" && tipo != "image/webp" &&
                tipo != "image/bmp") return false;
            // Assinatura mínima: servidor não transforma HTML em "imagem".
            if (tipo == "image/png")
                return bytes.Length > 4 && bytes[0] == 0x89 && bytes[1] == 0x50;
            if (tipo == "image/jpeg")
                return bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8;
            if (tipo == "image/gif")
                return bytes.Length > 3 && bytes[0] == (byte)'G' &&
                       bytes[1] == (byte)'I' && bytes[2] == (byte)'F';
            return true;
        }

        public static void GuardarCache(Estado estado, string url,
            string tipoMime, byte[] bytes)
        {
            if (estado == null || !UrlRemotaAceitavel(url) ||
                !TipoImagemAceitavel(tipoMime, bytes)) return;
            estado.GarantirListas();
            estado.CacheImagens.RemoveAll(x => x.Url == url);
            estado.CacheImagens.Add(new ImagemCache
            {
                Url = url,
                TipoMime = tipoMime.Split(';')[0].Trim().ToLowerInvariant(),
                ConteudoBase64 = Convert.ToBase64String(bytes),
                BaixadaUtc = DateTime.UtcNow
            });
            // Poda mais antigas até caber; cache nunca expulsa e-mail.
            estado.CacheImagens.Sort((a, b) =>
                a.BaixadaUtc.CompareTo(b.BaixadaUtc));
            long total = 0;
            foreach (ImagemCache item in estado.CacheImagens)
                total += item.ConteudoBase64 == null
                    ? 0 : item.ConteudoBase64.Length * 3L / 4;
            while (total > MaximoBytesCache && estado.CacheImagens.Count > 0)
            {
                ImagemCache velha = estado.CacheImagens[0];
                total -= velha.ConteudoBase64 == null
                    ? 0 : velha.ConteudoBase64.Length * 3L / 4;
                estado.CacheImagens.RemoveAt(0);
            }
        }

        public static Dictionary<string, string> MapaDataUri(Estado estado)
        {
            Dictionary<string, string> mapa =
                new Dictionary<string, string>(StringComparer.Ordinal);
            if (estado == null || estado.CacheImagens == null) return mapa;
            foreach (ImagemCache item in estado.CacheImagens)
                if (!string.IsNullOrEmpty(item.Url) &&
                    !string.IsNullOrEmpty(item.ConteudoBase64))
                    mapa[item.Url] = "data:" + item.TipoMime +
                        ";base64," + item.ConteudoBase64;
            return mapa;
        }
    }
}
