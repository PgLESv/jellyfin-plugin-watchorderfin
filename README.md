# Watchorderfin

Plugin do Jellyfin (12.4+) que adiciona um botão **Watch Order** na página de filmes, séries e episódios.
Veja o plano completo em [ESBOCO.md](ESBOCO.md).

## O que já faz

- **Filmes / coleções:** ordem de lançamento da coleção do TMDB a que o filme pertence.
- **Séries:** ordens alternativas de episódios do TMDB (episode groups: Absolute, DVD, Story arc...).
- **Anime:** ordem de lançamento da franquia pelas relações do AniList (prequel, sequel, parent, side story).
  O anime é identificado pelo ID do AniDB (Shokofin), do AniList ou do TMDB, usando o mapeamento
  [Fribb/anime-lists](https://github.com/Fribb/anime-lists) (baixado e guardado na pasta do plugin, atualizado semanalmente).
- **Fallbacks de anime:** se o AniList falhar (limite ou fora do ar), as relações vêm do Kitsu, depois do Jikan
  (MyAnimeList) e por último do anime-offline-database (baixado só nesse caso, ~60 MB, sem tipo de relação: só segue
  títulos com a mesma primeira palavra).
- **Wikidata:** franquias pela propriedade "parte da série" (P179) e o número de ordem, inclusive misturando filmes e
  séries (ex.: MCU). Não aparece quando repete a coleção do TMDB.
- **Sem filler (AnimeFillerList):** para animes que o site lista, uma ordem só com episódios canônicos e mistos,
  ligados pela numeração absoluta da biblioteca. O site não tem API: é leitura do HTML, que pode quebrar.
- **Ordens curadas:** o plugin baixa uma vez por dia `curated/orders.json` deste repositório (MCU e Star Wars em
  ordem cronológica, por enquanto), no mesmo formato das ordens manuais. A URL é configurável; vazia desliga.
- **Listas do Trakt e MDBList:** no editor, cole o link de uma lista pública e os itens viram entradas da ordem
  (precisa do Client ID do Trakt ou da chave do MDBList).
- **Ordem manual:** em *Painel > Plugins > Watchorderfin*, crie ordens num editor visual: busque na biblioteca
  (com navegação série → temporada → episódio) ou no TMDB/AniList para o que você não tem, reordene arrastando,
  importe de uma playlist sua ou cole uma lista (`tmdb:movie:N`, `tmdb:tv:N S01E02`, `anilist:N`, `anidb:N`, link do item).
  A ordem aparece em todo item que estiver nela e vem antes das automáticas.
- **Seerr (opcional):** com o endereço e a chave do Seerr configurados, o que não está na biblioteca ganha um botão
  **Solicitar** no Watch Order. O pedido é feito no Seerr como o usuário do Jellyfin que clicou (com as permissões e
  limites dele); a chave fica no servidor. Episódios pedem a temporada inteira; especiais (temporada 0) não são oferecidos.
- **Pelo modal (administradores):** o botão Watch Order aparece em qualquer item; no modal dá para adicionar o item
  a uma ordem manual (ou criar uma nova), copiar uma ordem automática como manual para ajustá-la, e abrir o editor.
- Cada entrada leva ao item no Jellyfin, se ele estiver na biblioteca e visível para o usuário.

## Instalação pelo repositório de plugins

1. Instale o plugin **File Transformation** (https://github.com/IAmParadox27/jellyfin-plugin-file-transformation).
2. Em *Painel > Plugins > Repositórios*, adicione:
   ```
   https://raw.githubusercontent.com/PgLESv/jellyfin-plugin-watchorderfin/main/manifest.json
   ```
3. Instale **Watchorderfin** no catálogo, reinicie o servidor e cole a chave do TMDB na configuração do plugin.

## Publicar uma versão

```
git tag v0.2.0
git push origin v0.2.0
```
A action `Release` testa, compila, cria a release com o zip e adiciona a versão ao `manifest.json`.

## Instalação manual (desenvolvimento)

1. Instale o plugin **File Transformation** (veja o repositório de plugins em https://github.com/IAmParadox27/jellyfin-plugin-file-transformation).
   Ele injeta o script do botão no jellyfin-web.
2. Compile:
   ```
   dotnet publish Jellyfin.Plugin.Watchorderfin -c Release -o out
   ```
3. Copie `out/Jellyfin.Plugin.Watchorderfin.dll` para `<pasta de dados do Jellyfin>/plugins/Watchorderfin/` e reinicie o servidor.
4. Em *Painel > Plugins > Watchorderfin*, cole sua chave da API do TMDB.
5. Recarregue o navegador (Ctrl+F5) e abra um filme de franquia ou uma série com episode groups.

Sem o File Transformation, carregue `/WatchOrder/client.js` com outro injetor (ex.: JavaScript Injector).

## API

- `GET /WatchOrder/{itemId}`: ordens do item, já ligadas à biblioteca (exige login).
- `GET /WatchOrder/client.js`: script do botão.

## Testes

```
dotnet test Jellyfin.Plugin.Watchorderfin.slnx
```
