# Watchorderfin: esboço

> **Status (v0.8):** este é o plano original. As fases 1 a 5 estão prontas e a fase 6 está em parte (o filler está
> feito; o progresso assistido, não). O que existe hoje está descrito no [README](README.md). Ficaram de fora de
> propósito: a API do AniDB (o plugin só usa os IDs dele, via Shokofin e Fribb), o TVDB (a API é paga) e a leitura
> automática do Chiaki (sem API; use "Colar uma lista" no editor).

Plugin do Jellyfin que mostra, na página de um filme, série ou anime, um botão **Watch Order**. Ao clicar, abre uma lista ordenada:
- o item **existe no Jellyfin**: link direto para o item (filme, temporada ou episódio);
- o item **não existe**: botão **Solicitar no Seerr**.

Um mesmo título pode ter **várias ordens** (Lançamento, Cronológica, Sem filler, DVD...). O usuário escolhe numa aba ou num dropdown.

---

## 1. Arquitetura

```
┌──────────── Jellyfin Server ─────────────────────────────┐
│  Plugin (C#, a partir do jellyfin-plugin-template)        │
│   ├─ WatchOrderController  GET  /WatchOrder/{itemId}      │
│   │                        POST /WatchOrder/Request       │
│   ├─ Providers/ (uma classe por fonte, interface comum)   │
│   │    Manual (prioridade), CuratedJson, TraktList,       │
│   │    TmdbCollection, TmdbEpisodeGroups,                 │
│   │    AnimeOfflineDb, AniList, AniDb, Jikan/Kitsu        │
│   ├─ Resolver: entrada da ordem → item da biblioteca      │
│   │            (por ProviderIds: Tmdb/Tvdb/Imdb/AniList)  │
│   ├─ Cache em disco (JSON, TTL configurável)              │
│   └─ configPage.html (chaves TMDB/Trakt, URL+key Seerr)   │
│                                                           │
│  Injeção de UI: plugin File Transformation                │
│   (adiciona <script src="/WatchOrder/client.js"> no       │
│    index.html em memória, sem mexer em arquivo)           │
└───────────────────────────────────────────────────────────┘
          ▲ fetch (token do usuário)          │ HTTP (API key no servidor)
   client.js no jellyfin-web               Seerr /api/v1/request
   (botão em .detailButtons + modal)
```

Decisões:
- **A API key do Seerr fica no servidor.** O navegador chama `POST /WatchOrder/Request` e o plugin repassa ao Seerr. A key nunca vai pro cliente.
- **UI via File Transformation** ([IAmParadox27/jellyfin-plugin-file-transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation)), o mesmo caminho do Jellyfin Enhanced. Plano B: o usuário cola a tag `<script>` em *Painel > Geral > Custom HTML* (ou usa o JavaScript Injector).
- O `client.js` observa a navegação (MutationObserver/`viewshow`), lê o `id` da URL `#/details?id=...` e insere o botão **uma vez só**, com proteção contra duplicar quando o usuário volta pela navegação.

---

## 2. Modelo de dados (a mesma coisa para filme, série e anime)

```jsonc
// GET /WatchOrder/{itemId}  → resposta
{
  "orders": [
    {
      "id": "release",            // release | chronological | no-filler | dvd | ...
      "name": "Ordem de lançamento",
      "source": "tmdb-collection", // de onde veio
      "entries": [
        {
          "kind": "movie",          // movie | series | season | episode | special
          "title": "Homem de Ferro",
          "ids": { "tmdb": 1726, "imdb": "tt0371746" },
          "season": null, "episode": null,
          "note": null,             // ex.: "filler", "opcional", "assistir após ep 12"
          "jellyfinId": "abc123…", // preenchido pelo Resolver; null = não tem
          "request": null           // { "mediaType": "movie", "tmdbId": 1726, "seasons": [] } quando falta
        }
      ]
    }
  ]
}
```

O Seerr trabalha com **TMDB id**, então todo provider tenta terminar com `ids.tmdb` (para anime, via mapeamento; ver 3.3).

---

## 3. Fontes de watch order

| Tipo | Fonte | Dá o quê | Acesso | Observação |
|---|---|---|---|---|
| Filme | **TMDB Collections** (`/collection/{id}`) | filmes da franquia (`parts`) | API oficial, chave grátis | Ordena por data = ordem de lançamento. **Não** tem ordem cronológica. |
| Série | **TMDB Episode Groups** (`/tv/{id}/episode_groups`, `/tv/episode_group/{id}`) | ordens alternativas de episódios: Original air date, Absolute, DVD, Digital, **Story arc**, Production, TV | API oficial | A melhor fonte automática para "ordens diferentes" de série. |
| Série | **TVDB** episode orders (aired / dvd / absolute / alternate) | o mesmo, com outra base | API v4 (paga/assinatura) | Opcional. O Jellyfin já usa isso nas "display orders". |
| Anime | **AniList GraphQL** (`relations`: PREQUEL, SEQUEL, SIDE_STORY, SPIN_OFF, ALTERNATIVE, SUMMARY...) | grafo da franquia, com formato (TV/MOVIE/OVA) e data | API pública e grátis, sem chave | **Fonte principal de anime.** Percorre o grafo e ordena por data = lançamento. Dá para filtrar recap/spin-off. Relações reversas são automáticas, então o grafo costuma vir completo. |
| Anime | **AniDB HTTP API** (`request=anime&aid=`) | `<relatedanime>` (sequel, prequel, side story, summary...), lista de episódios com tipo (regular, especial, OP/ED, recap) e datas | XML. **Exige registrar um client** (`client`/`clientver`/`protover` em toda chamada). Limite rígido de ~1 req a cada 2 s e ban por flood | O melhor para **especiais/OVAs encaixados entre episódios**, porque cada episódio tem tipo. Fazer cache agressivo (dados mudam pouco) e fila com throttle. A base Anime-Lists já mapeia AniDB ↔ TVDB por episódio. |
| Anime | **Jikan** (MyAnimeList, `/v4/anime/{id}/relations`) | relações do MAL | API pública sem chave, faz scraping do MAL | Fallback. Relatos de relações faltando. |
| Anime | **Kitsu** (`/api/edge`, `media-relationships`) | relações sequel/prequel | JSON:API público | Fallback. Valores de `role` não confirmados. |
| Anime | **anime-offline-database** (manami-project) | por anime: `sources` (URLs de AniList/MAL/AniDB/Kitsu...) e `relatedAnime` | um JSON grande no GitHub, atualizado semanalmente | Funciona **offline**: um download só e dá o grafo de relações sem limite de taxa. Bom primeiro nível antes de chamar AniList/AniDB. |
| Anime | **Mapeamento de IDs**: Fribb/anime-lists, Kometa-Team/Anime-IDs, Anime-Lists/anime-lists (AniDB ↔ TVDB por episódio) | AniList/MAL/AniDB ↔ TMDB/TVDB/IMDb | JSON/XML no GitHub | Indispensável para casar com a biblioteca e com o Seerr. |
| Anime | **AnimeFillerList** | episódios filler / canon / misto | só HTML (scraping) | Gera a ordem "sem filler". Frágil; deixar opcional. |
| Anime | **Chiaki.site** (watch order tool) | ordem pronta por franquia | só HTML, sem API pública | Não usar automaticamente; serve para curadoria (ver seção 3.1, colar texto). |
| Qualquer | **Wikidata** (SPARQL; P155 "follows", P156 "followed by", P179 "part of the series") | encadeamento entre obras, inclusive filme ↔ série | API pública, grátis | Bom para franquias mistas sem collection no TMDB. Cobertura irregular. |
| Qualquer | **Wikis Fandom / Wikipedia** (páginas "watch order"/"chronology") | ordens cronológicas escritas por fãs | só HTML | Só curadoria manual (colar texto). |
| Misto (MCU, Star Wars, Monogatari...) | **JSON curado** (repo próprio no GitHub) | qualquer ordem, cronológica incluída, misturando filme e série | arquivo estático | É o único jeito confiável para cronológica/crossover. |
| Misto | **Trakt lists** (`/lists/{id}/items`, `/search/list`) | listas de usuários "X watch order" | API oficial, chave grátis | O admin cola a URL da lista e ela vira uma ordem. |
| Misto | **MDBList** | listas agregadas | API com chave | Alternativa ao Trakt. |
| Misto | **Playlist ou coleção do próprio Jellyfin** | a ordem dos itens da playlist | API interna do Jellyfin | Sem rede. O admin monta a ordem com a UI que já existe no Jellyfin (ver 3.1). |

**Prioridade para anime:** anime-offline-database (offline) → AniList → AniDB (especiais, tipo de episódio) → Jikan/Kitsu (fallback).

**Resumo prático:**
- **Lançamento** sai automático: TMDB Collection (filmes), Episode Groups (séries), AniList/AniDB relations (anime).
- **Cronológica / sem filler / crossover** precisa de curadoria: JSON curado, Trakt list, AnimeFillerList ou **ordem manual** (3.1).

### 3.1 Ordem manual (quando nenhuma fonte resolve)

Quando o Chiaki, uma wiki ou outro site tem a ordem mas não dá para importar automaticamente, o admin cria a ordem à mão. Ela é salva no mesmo formato do JSON curado, num arquivo local (`<config>/plugins/Watchorderfin/orders/*.json`), e **tem prioridade** sobre as fontes automáticas.

Formas de criar, da mais simples para a mais completa:

1. **A partir de uma playlist do Jellyfin.** O admin cria uma playlist (filmes, episódios e temporadas na ordem certa) e, na config do plugin, vincula: "playlist X é a ordem *Cronológica* da franquia Y". Usa a UI de playlist que o Jellyfin já tem, inclusive reordenar arrastando. Limite: só itens que estão na biblioteca.
2. **Colar texto.** Uma caixa de texto onde cada linha é uma entrada, copiada do Chiaki, de uma wiki, do Reddit etc.:
   ```
   tmdb:movie:1771
   tmdb:tv:84958 S01
   tmdb:tv:84958 S01E03  # opcional
   anilist:16498
   anidb:4563
   imdb:tt0371746
   Homem de Ferro (2008)   ← só título: tenta achar na biblioteca/TMDB e pede confirmação
   ```
   O plugin resolve cada linha, mostra uma prévia (achou no Jellyfin, vai pedir no Seerr, ou não achou) e só salva depois que o admin confirma. Linhas por título exigem confirmação, porque o casamento pode errar.
3. **Editor na página de configuração.** Lista com busca (biblioteca + TMDB/AniList para o que ainda não existe), arrastar para reordenar, campo de nota por entrada ("filler", "opcional") e escolha de onde a ordem aparece (quais itens, por TMDB/AniList id ou collection).
4. **Importar/exportar JSON.** Botões para importar um arquivo e para exportar a ordem, para compartilhar ou mandar PR para o repo curado.

Regras:
- Cada ordem manual tem `id`, `name`, `match` (onde aparece) e `entries`, o mesmo formato da seção 3.
- Só administradores criam e editam. Endpoints `POST/PUT/DELETE /WatchOrder/Manual` exigem a policy de admin do Jellyfin.
- Se um item de uma ordem manual some da biblioteca, a entrada continua lá e vira "solicitar no Seerr".

### Formato do JSON curado (proposta)

```jsonc
// watchorders/marvel-cinematic-universe.json
{
  "match": { "tmdbCollection": [131292], "tmdbTv": [84958, 88396], "tmdbMovie": [1726] },
  "orders": [
    { "id": "chronological", "name": "Cronológica",
      "entries": [
        { "kind": "movie",   "ids": { "tmdb": 1771 } },
        { "kind": "season",  "ids": { "tmdb": 202555 }, "season": 1 },
        { "kind": "episode", "ids": { "tmdb": 84958 }, "season": 1, "episode": 1, "note": "opcional" }
      ] }
  ]
}
```

O plugin baixa um índice (`index.json`) de um repo configurável e casa pelo `match`. A comunidade contribui via PR.

---

## 4. Como o Resolver acha o item no Jellyfin

1. Pega os `ProviderIds` do item aberto (Tmdb, Tvdb, Imdb; AniList se o plugin AniList estiver instalado).
2. Pergunta a cada provider: "você tem ordem para esses IDs?" e junta todas as respostas.
3. Para cada entrada: usa `ILibraryManager.GetItemList` filtrando pelo provider id.
   - Episódio: acha a série, depois o episódio por temporada/número. Se a numeração não bater (anime absoluto vs. por temporada), tenta pelo id do episódio no TMDB/TVDB.
4. Não achou: preenche `request` (filme → `movie` + tmdb; série/temporada → `tv` + tmdb + `seasons`).

---

## 5. Integração com o Seerr

- Config: `SeerrUrl`, `SeerrApiKey`.
- `POST /WatchOrder/Request { mediaType, tmdbId, seasons? }` → o plugin chama `POST {SeerrUrl}/api/v1/request` com `{ mediaType, mediaId: tmdbId, seasons }` e header `X-Api-Key`.
- **Pendente:** a request entra no Seerr no nome do dono da API key. Para sair no nome do usuário do Jellyfin, mapear o usuário (Seerr tem `jellyfinUserId` nos usuários) e mandar `userId` no body. Confirmar no `/api-docs` da instância.
- Opcional: `GET /api/v1/movie/{id}` e `/tv/{id}` para mostrar "já solicitado" ou "disponível".

---

## 6. Fases

1. **MVP:** template + controller + client.js com botão e modal; só **TMDB Collection** (filmes) e **TMDB Episode Groups** (séries); links para itens do Jellyfin.
2. **Ordem manual** (playlist do Jellyfin + colar texto). Vem cedo porque cobre qualquer caso que as fontes automáticas não cobrem.
3. Seerr (proxy + botão de solicitar).
4. Anime: anime-offline-database + AniList + mapeamento Fribb; depois AniDB (com client registrado e throttle).
5. JSON curado (repo de comunidade), Trakt list, Wikidata; editor completo na config.
6. Extras: filler (AnimeFillerList), progresso assistido (marcar o que já viu via `UserData`), "próximo da ordem".

## 7. Riscos e pontos em aberto

- Injeção de UI não é API oficial do Jellyfin. Mudanças no jellyfin-web (ex.: seletor `.detailButtons`) quebram o botão.
- File Transformation exige **Jellyfin 10.11+**. Definir a versão mínima do plugin igual.
- Scraping (Chiaki, AnimeFillerList) é frágil e pode violar os termos do site. Usar só para curadoria manual ou deixar desligado por padrão.
- Numeração de anime (absoluta vs. temporadas) é a maior fonte de erro no casamento de episódios.
- AniDB: é preciso registrar o client antes de usar. Passar do limite de taxa dá ban temporário de IP, então só chamar com cache e fila.
- O casamento por título na ordem manual pode errar (remakes, nomes iguais). Por isso sempre há prévia e confirmação antes de salvar.
