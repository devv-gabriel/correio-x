// CorreioX para Lumia - Gabriel Santos - GNU GPL v3
// Toast e Live Tile apos sincronizar, na tela ou em segundo plano.
using System;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using CorreioX.Dominio;

namespace CorreioX.Servicos
{
    public static class Notificacoes
    {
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
