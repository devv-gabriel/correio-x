// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Papel: toast e Live Tile após sincronizar, na tela ou em segundo plano.
// Entradas: quantidade de novas, mensagem mais recente publicada e total de
// não lidas visíveis.
// Saídas: notificação do Windows e bloco atualizado; nada é gravado no
// espelho aqui.
// Invariantes: só avisa do que já foi baixado, gravado, relido e publicado;
// progresso ou lote pendente não vira aviso.
// Limites: depende de permissão/ajuste do usuário e do Windows; tile não é
// garantia de entrega nem de horário.
// Falhas: falha ao montar toast/tile é contida: sincronização e espelho não
// dependem da notificação para valer.
//
// Toast e Live Tile após sincronizar, na tela ou em segundo plano.
using System;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public static class Notificacoes
    {
        // Toast só para nova já publicada; quantidade zero ou sem mensagem
        // não avisa, para não anunciar lote pendente ou só progresso.
        public static void AvisarNovas(int quantidade, Mensagem maisRecente)
        {
            if (quantidade <= 0 || maisRecente == null) return;
            try
            {
                string titulo = quantidade == 1
                    ? "1 mensagem nova"
                    : quantidade + " mensagens novas";
                string corpo = maisRecente.RemetenteTexto + ": " + maisRecente.Assunto;
                string xml = "<toast><visual><binding template=\"ToastGeneric\">" +
                    "<text>" + Mime.EscaparHtml(titulo) + "</text>" +
                    "<text>" + Mime.EscaparHtml(corpo) + "</text>" +
                    "</binding></visual></toast>";
                XmlDocument documento = new XmlDocument();
                documento.LoadXml(xml);
                ToastNotificationManager.CreateToastNotifier()
                    .Show(new ToastNotification(documento));
            }
            catch (Exception) { /* notificacao nunca quebra a sincronizacao */ }
        }

        // Live Tile reflete não lidas visíveis do espelho publicado;
        // falha do tile não volta para a sincronização nem apaga aviso válido.
        public static void AtualizarBloco(int naoLidas, Mensagem maisRecente)
        {
            try
            {
                TileUpdater atualizador = TileUpdateManager.CreateTileUpdaterForApplication();
                if (naoLidas <= 0 || maisRecente == null)
                {
                    atualizador.Clear();
                    return;
                }
                string linha1 = naoLidas == 1 ? "1 nao lida" : naoLidas + " nao lidas";
                string xml = "<tile><visual>" +
                    "<binding template=\"TileMedium\">" +
                    "<text hint-style=\"subtitle\">CorreioX</text>" +
                    "<text>" + Mime.EscaparHtml(linha1) + "</text>" +
                    "<text hint-style=\"captionSubtle\">" + Mime.EscaparHtml(maisRecente.RemetenteTexto) + "</text>" +
                    "</binding>" +
                    "<binding template=\"TileWide\">" +
                    "<text hint-style=\"subtitle\">CorreioX - " + Mime.EscaparHtml(linha1) + "</text>" +
                    "<text>" + Mime.EscaparHtml(maisRecente.RemetenteTexto) + "</text>" +
                    "<text hint-style=\"captionSubtle\">" + Mime.EscaparHtml(maisRecente.Assunto) + "</text>" +
                    "</binding>" +
                    "</visual></tile>";
                XmlDocument documento = new XmlDocument();
                documento.LoadXml(xml);
                atualizador.Update(new TileNotification(documento));
            }
            catch (Exception) { }
        }
    }

}
