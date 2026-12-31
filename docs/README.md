# Site do CorreioX — GitHub Pages

Site estático do CorreioX para Windows Phone / Windows 10 Mobile, em pt-BR,
visual Metro sóbrio, responsivo, sem CDN e sem rastreadores. Não usa JavaScript.
As únicas requisições externas são os links clicáveis para o GitHub/Releases.

## Arquivos

| Arquivo | Conteúdo |
|---|---|
| `index.html` | Apresentação e a história da mudança de foco do projeto |
| `provedores.html` | Gmail, Outlook, Yahoo, iCloud e configuração manual (orientação geral) |
| `baixar.html` | Baixar binário das Releases e instalar por sideload |
| `publicar-binarios.html` | Guia do mantenedor para publicar binários nas Releases |
| `instalacao.html` | Compilar a partir do código-fonte e instalar, sem loja |
| `seguranca.html` | TLS, `PasswordVault`, estado local cifrado, HTML sem script, limites |
| `privacidade.html` | Sem telemetria, sem nuvem própria, dados só no aparelho |
| `termos.html` | GPL v3, uso pessoal/comunitário, sem garantia |
| `roteiro.html` | Estado 0.2.7.0 e roteiro de teste no Lumia |
| `estilo.css` | Folha de estilo única (claro/escuro conforme o sistema) |
| `.nojekyll` | Impede o processamento Jekyll no GitHub Pages |
| `README.md` | Este arquivo (não é página do site) |
| `assets/icone-original.jpg` | Ícone oficial original, enviado por Gabriel, sem alteração |
| `assets/logo-correiox.png` / `hero-correiox.png` | Envelope+coração centralizados, sem o texto “Email”, para logo/hero |
| `assets/favicon.*` / `apple-touch-icon.png` | Favicons derivados do mesmo ícone |
| `assets/social-correiox.png` | Imagem social 1200×630 |

## Repositório, clone e binários

- Repositório: <https://github.com/devv-gabriel/correio-x>
- Releases/binários: <https://github.com/devv-gabriel/correio-x/releases>
  (binários ficam lá quando publicados por Gabriel; não inventar release existente)
- Clone:

```powershell
git clone https://github.com/devv-gabriel/correio-x.git
cd correio-x
```

Para publicar binários, siga `publicar-binarios.html`: gerar Release ARM, exportar
somente o `.cer` público, montar ZIP com `.appx` + dependências ARM +
`SHA256SUMS`, testar, criar tag/Release e baixar de volta para conferir o hash.
Nunca publicar `.pfx`, senha do certificado ou dados.

## Como publicar o site (manual, quando você decidir)

Nada foi publicado automaticamente. Para publicar no GitHub Pages:

1. Copie todo o conteúdo desta pasta para `docs/` do repositório
   `devv-gabriel/correio-x`, incluindo `.nojekyll` e `assets/`.
2. Faça commit e push pelo seu fluxo.
3. No GitHub, abra **Settings → Pages** do repositório.
4. Em **Build and deployment**, escolha **Deploy from a branch**, branch `main`
   e pasta `/docs`, e salve.
5. Aguarde a publicação e confira página inicial, download, GitHub, Releases e
   comando clone.

Como o site é só HTML e CSS relativos, ele também funciona aberto direto do
disco ou em qualquer hospedagem estática, sem etapa de compilação.

## Conferência antes de publicar

- Abra cada página e clique em todos os links do menu e do rodapé.
- Confira em largura de celular e de computador, e nos modos claro e escuro.
- Releia provedores: as orientações são gerais de propósito; se alguma regra
  de provedor tiver mudado, atualize o texto antes de publicar.
- Não acrescente rastreador, fonte externa ou script de terceiro sem atualizar
  `privacidade.html` antes.

## Licença

O CorreioX é publicado sob a GNU GPL v3. Este site acompanha o projeto e pode
ser reutilizado nos mesmos termos.
