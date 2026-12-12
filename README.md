# Watchorderfin

Plugin do Jellyfin (12.4+) que adiciona um botão **Watch Order** na página de filmes, séries, temporadas e episódios.
O botão abre a ordem para assistir a franquia. Um título pode ter várias ordens: de lançamento, cronológica, sem filler,
de DVD e outras. Cada entrada leva ao item no Jellyfin. O que não está na biblioteca pode ser pedido no Seerr.

Funciona com bibliotecas comuns (TMDB) e com bibliotecas de anime do [Shokofin](https://github.com/ShokoAnime/Shokofin)
(IDs do AniDB).

## Instalação

1. Instale o plugin **[File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation)**.
   É ele que coloca o botão no jellyfin-web.
2. Em *Painel > Plugins > Repositórios*, adicione:
   ```
   https://raw.githubusercontent.com/PgLESv/jellyfin-plugin-watchorderfin/main/manifest.json
   ```
3. Instale **Watchorderfin** no catálogo e reinicie o servidor.
4. Em *Painel > Plugins > Watchorderfin*, cole a chave da API do TMDB. Depois disso, recarregue o navegador (Ctrl+F5).

Sem o File Transformation, carregue `/WatchOrder/client.js` com outro injetor, como o JavaScript Injector.

## Configuração

| Campo | Obrigatório | Para quê |
|---|---|---|
| Chave da API do TMDB | sim | Coleções, episode groups, busca no editor. Aceita a chave v3 ou o token v4. |
| Endereço e chave do Seerr | não | Botão **Solicitar** para o que falta, com o status do pedido. |
| Client ID do Trakt | não | Importar listas do Trakt no editor. |
| Chave da API do MDBList | não | Importar listas do MDBList no editor. |
| Fontes | — | Uma caixa por fonte automática. Todas vêm ligadas, menos o **Sem filler**, porque ele lê o HTML do AnimeFillerList. |
| URL das ordens curadas | não | Por padrão, [`curated/orders.json`](curated/orders.json) deste repositório. Deixe vazio para desligar. |

## De onde vêm as ordens

| Fonte | O que dá | Observação |
|---|---|---|
| **Ordens manuais** | Qualquer ordem, montada no editor do plugin | Aparecem primeiro. |
| **Ordens curadas** | Ordens prontas: MCU e Star Wars em ordem cronológica, por enquanto | Arquivo JSON baixado uma vez por dia. |
| **TMDB Collections** | Ordem de lançamento dos filmes de uma coleção | |
| **TMDB Episode Groups** | Ordens alternativas de episódios: absoluta, DVD, arcos... | Se a numeração da biblioteca for outra, o episódio é procurado pelo ID dele no TMDB. |
| **AniList** | Ordem de lançamento da franquia de anime, pelas relações prequel, sequel, parent e side story | Se o AniList falhar, usa o Kitsu, depois o Jikan e por último o anime-offline-database. |
| **Wikidata** | Franquias pela propriedade "parte da série" (P179), inclusive misturando filmes e séries, como o MCU | Não aparece quando repete a coleção do TMDB. Títulos ainda não lançados ficam de fora. |
| **AnimeFillerList** | Ordem **sem filler**: episódios canônicos e mistos | O site não tem API, então o plugin lê o HTML. Pode quebrar se o site mudar. |

No modal, cada usuário vê o próprio progresso: ✓ no que já assistiu, a primeira entrada não vista marcada como
**próximo** (a lista rola até ela) e um botão **Continuar** que leva direto a ela. Uma série ou temporada conta como vista
quando todos os episódios regulares foram vistos; especiais não entram na conta.

Para casar anime com a biblioteca, o plugin usa o mapeamento de IDs
[Fribb/anime-lists](https://github.com/Fribb/anime-lists) (AniList, AniDB, MyAnimeList, Kitsu e TMDB). Ele é baixado
para a pasta de dados do plugin e atualizado toda semana. Um OVA que o AniDB cadastra como especial de outro anime é
procurado nos Specials desse anime.

## Ordens manuais

Ficam em *Painel > Plugins > Watchorderfin*, no editor visual. Lá dá para:

- **Buscar na biblioteca**, descendo de série para temporada e episódio.
- **Buscar no TMDB e no AniList** o que você ainda não tem.
- **Reordenar** arrastando ou com ↑ ↓, **editar o título** e pôr uma **nota** em cada entrada (opcional, filler, recap...).
- **Importar** de uma playlist sua, de uma lista do Trakt ou MDBList, ou colando uma lista. Na lista colada valem IDs do
  IMDb e também linhas só com o nome: o editor busca no TMDB e no AniList e você escolhe qual é antes de salvar.
- **Exportar e importar** ordens em JSON, no mesmo formato das ordens curadas.

No modal, administradores também podem:

- **adicionar** o item aberto a uma ordem, ou criar uma ordem nova com ele;
- **copiar** uma ordem automática como manual, para ajustá-la;
- **abrir o editor** direto numa ordem manual.

Uma ordem aparece na página de todo item que faz parte dela, e na série e na temporada dos episódios dela.
Cada linha tem uma referência e, opcionalmente, um título e uma nota:

```
tmdb:movie:1771 | Capitão América: O Primeiro Vingador | opcional
imdb:tt0371746             # vira tmdb:movie:... na prévia, se não estiver na biblioteca
tmdb:tv:84958 S01          # temporada
tmdb:tv:84958 S01E03       # episódio
anilist:16498
anidb:4563
jellyfin:<id do item>      # ou o link da página do item
```

Quando possível, o editor grava IDs do TMDB ou do AniDB, que continuam valendo se a biblioteca for reescaneada.

## Seerr

Com o Seerr configurado:

- **Pedido:** o botão **Solicitar** aparece nas entradas que não estão na biblioteca. O pedido sai no nome do usuário do
  Jellyfin que clicou, com as permissões, os limites e a aprovação automática dele no Seerr.
  - Se esse usuário nunca entrou no Seerr, o pedido não é feito.
  - A chave do Seerr nunca chega ao navegador.
- **Status:** ao abrir o modal, os botões mostram o status atual: Pendente, Processando ou Disponível.
- **O que é pedido:** um episódio pede a temporada inteira. Especiais (temporada 0) não são oferecidos, nem animes cuja
  temporada no TMDB é ambígua no mapeamento.

## Ordens curadas

[`curated/orders.json`](curated/orders.json) usa o mesmo formato de linha das ordens manuais (veja
[curated/README.md](curated/README.md)). Para sugerir uma ordem, abra um pull request.

## API

| Método e rota | Acesso | Para quê |
|---|---|---|
| `GET /WatchOrder/{itemId}` | usuário | Ordens do item, já ligadas à biblioteca do usuário |
| `POST /WatchOrder/Request` | usuário | Pede um filme ou temporada no Seerr |
| `POST /WatchOrder/Request/Status` | usuário | Status no Seerr de várias entradas |
| `POST /WatchOrder/Manual/Preview` | admin | Resolve as linhas de uma ordem manual |
| `POST /WatchOrder/Manual/Refs` | admin | Referência estável (TMDB/AniDB) de itens da biblioteca |
| `GET /WatchOrder/Manual/Search?query=` | admin | Busca no TMDB e no AniList |
| `GET /WatchOrder/Manual/Playlists` | admin | Playlists do admin que têm itens |
| `GET /WatchOrder/Manual/ImportList?url=` | admin | Converte uma lista do Trakt ou MDBList em linhas |
| `GET /WatchOrder/client.js` | anônimo | Script do botão e do modal |

## Desenvolvimento

```
dotnet test Jellyfin.Plugin.Watchorderfin.slnx
dotnet publish Jellyfin.Plugin.Watchorderfin -c Release -o out
```

Para testar sem o repositório de plugins, copie `out/Jellyfin.Plugin.Watchorderfin.dll` para
`<pasta de dados do Jellyfin>/plugins/Watchorderfin/` e reinicie o servidor.

**Publicar uma versão:** crie e envie uma tag. A action `Release` roda os testes, compila, cria a release com o zip e
adiciona a versão ao `manifest.json`.

```
git tag v0.9.0
git push origin v0.9.0
```

O plano original do projeto e as fontes avaliadas estão em [ESBOCO.md](ESBOCO.md).

## Limitações conhecidas

- **Botão:** depende da estrutura do jellyfin-web, que não é uma API oficial. Uma mudança no jellyfin-web pode esconder
  o botão.
- **Cache:** as respostas do TMDB (24 h), do AniList, do Wikidata e do AnimeFillerList (7 dias) ficam em
  `<pasta de dados do plugin>/cache` e sobrevivem a um reinício. O status do Seerr fica só em memória, por 2 minutos.
- **Sem filler:** conta os episódios da biblioteca em ordem absoluta, assumindo um episódio por arquivo. O nome da série
  no Jellyfin precisa bater com o do site.
- **anime-offline-database:** não informa o tipo de relação, então o plugin só segue títulos com a mesma primeira
  palavra.
- **Ordens manuais e curadas:** são resolvidas de novo a cada abertura de página.

## Licença

GPL-3.0, como o template de plugins do Jellyfin.
