# Plano: o que falta do esboço

Sete pendências, entregues em três versões. Cada versão é publicada, instalada no servidor (com a sua autorização) e
verificada no navegador antes da próxima começar.

| Versão | Itens | Por que nessa ordem |
|---|---|---|
| **v0.9.0** ✔ | 1. Liga/desliga por fonte · 2. Cache em disco | Base para o resto: controla o que roda e torna o primeiro acesso rápido. |
| **v0.10.0** ✔ | 3. Progresso assistido · 4. Episódios pelo ID do TMDB | Mudam a forma como as entradas são ligadas à biblioteca. Vale testar juntos. |
| **v0.11.0** ✔ | 5. Nota por entrada · 6. `imdb:` e linhas só com título · 7. Exportar e importar JSON | Tudo no formato das ordens manuais e no editor. |

---

## v0.9.0

### 1. Liga/desliga por fonte

**Problema:** o AnimeFillerList lê HTML (o esboço pedia que viesse desligado), e não há como desligar uma fonte que
atrapalhe.

**Como fazer:**
- Configuração: um campo booleano por fonte automática: `EnableTmdbCollections`, `EnableTmdbEpisodeGroups`,
  `EnableAniList`, `EnableWikidata` e `EnableFillerList`. As ordens curadas continuam controladas pela URL (vazia = desligado).
- Padrões: todas ligadas, menos o `EnableFillerList`, que vem **desligado**. **No seu servidor, o filler some até você
  marcar a caixa.**
- `WatchOrderService.GetOrdersAsync`: cada fonte só roda com a chave dela ligada.
- Página de configuração: uma seção "Fontes" com uma caixa por fonte e uma linha explicando cada uma.

**Pronto quando:** desmarcar uma fonte a tira do modal na próxima abertura, sem reiniciar.

### 2. Cache em disco

**Problema:** o cache é só em memória, então a primeira abertura depois de um reinício levou 17 s (Black Clover).

**Como fazer:**
- Um serviço novo, `DiskCache`, guarda o texto da resposta em `<pasta de dados do plugin>/cache/<hash da chave>.json`,
  com a data de expiração. Ele mantém uma camada em memória por cima.
- Quem passa a usar o cache:
  - `TmdbClient`: 24 h.
  - `AniListClient`: 7 dias, por anime. Isso também evita bater no limite do AniList depois de reiniciar.
  - `WikidataOrders`: 7 dias.
  - `FillerList`: 7 dias.
- O status do Seerr continua só em memória, por 2 minutos, porque muda o tempo todo.
- Limpeza: ao iniciar, apaga os arquivos vencidos.
- Gravação atômica (grava num arquivo temporário e renomeia) e erros de disco ignorados com log: o cache nunca derruba
  uma resposta.

**Pronto quando:** depois de reiniciar o Jellyfin, o Black Clover abre em menos de 2 s; teste unitário de gravar,
ler e expirar.

---

## v0.10.0

### 3. Progresso assistido

**Problema:** o modal não mostra o que o usuário já viu nem por onde continuar.

**Como fazer:**
- `WatchOrderEntry` ganha o campo `Played`, que só vale para entradas na biblioteca.
- No servidor, ao ligar uma entrada à biblioteca, `Played` é preenchido com o `UserData` do usuário (`IUserDataManager`):
  - Filme e episódio: o `Played` do próprio item.
  - Série e temporada: vistas quando não sobra nenhum episódio regular não visto. São consultadas com
    `IsPlayed = false` e `Limit = 1`, uma consulta por entrada.
- No modal:
  - ✓ nas entradas vistas, com o texto esmaecido.
  - A primeira entrada não vista da biblioteca é marcada como **Próximo** e a lista rola até ela ao abrir.
  - Um botão no topo, **Continuar: <título>**, leva direto a ela.
- O `client.js` deixa de guardar as ordens entre aberturas do modal: o status de visto muda, e o servidor já tem cache.

**Pronto quando:** depois de assistir um episódio, a próxima abertura do modal mostra o ✓ nele e marca o seguinte como
Próximo.

### 4. Episódios pelo ID do TMDB

**Problema:** se a numeração da biblioteca não bate com a da fonte, o episódio aparece como "não está na biblioteca".
Isso acontece, por exemplo, com uma ordem do TVDB, ou com especiais.

**Como fazer:**
- `TmdbOrders.FromEpisodeGroup` guarda o ID do episódio no TMDB (`id` de cada episódio do grupo) num campo interno
  `TmdbEpisodeId`.
- No `Resolve`, quando `(temporada, episódio)` não é encontrado, procura um episódio cujo `ProviderIds.Tmdb` seja
  esse ID, dentro da mesma série.
- Anime do Shokofin não muda: os episódios não têm ID do TMDB.

**Pronto quando:** existe um teste com um episódio de numeração diferente encontrado pelo ID. No servidor, as ordens do
South Park ligam pelo menos o mesmo número de episódios de antes.

---

## v0.11.0

### 5. Nota por entrada

**Problema:** não há como marcar uma entrada como "opcional", "filler" ou "assistir depois do ep. 12".

**Como fazer:**
- Formato da linha: um segundo `|` separa a nota: `tmdb:tv:84958 S01E03 | Loki S01E03 | opcional`.
  - Linhas antigas continuam válidas.
  - O editor já troca `|` por `/` nos títulos, então não há conflito.
- `ManualLine` e `WatchOrderEntry` ganham o campo `Note`.
- O AnimeFillerList passa a usar a nota "canon + filler" em vez de colocar isso no título.
- Editor: um campo curto de nota em cada linha, com sugestões (opcional, filler, recap) por `datalist`.
- Modal: a nota aparece como uma etiqueta ao lado do título.

**Pronto quando:** a nota sai no modal, é gravada pelo editor e o teste do parser cobre linhas com e sem nota.

### 6. `imdb:` e linhas só com título ao colar

**Problema:** muitas listas da internet trazem só IDs do IMDb ou só o nome do filme.

**Como fazer:**
- `imdb:tt0371746`:
  1. Procura na biblioteca pelo provider `Imdb`.
  2. Se não achar, usa o TMDB `find/{id}?external_source=imdb_id` para virar `tmdb:movie` ou `tmdb:tv`, o que também
     permite pedir no Seerr.
- Linha só com título, como `Homem de Ferro (2008)`:
  - A prévia busca no TMDB (`search/multi`, usando o ano quando houver) e devolve até 5 candidatos com o status
    **Confirmar**.
  - No editor, a linha mostra uma lista para escolher o candidato.
  - Ao salvar, a linha vira a referência escolhida (`tmdb:movie:1726 | Homem de Ferro (2008)`).
  - Linhas não confirmadas não são salvas: o editor avisa antes de gravar.
- `ManualOrderParser`: uma linha sem referência reconhecida passa a ser "título" (`Source = "title"`) em vez de
  inválida. Só fica inválida a linha vazia de conteúdo.

**Pronto quando:** colar uma lista com `imdb:`, títulos e referências normais gera uma prévia correta, e as linhas por
título só entram depois de confirmadas.

### 7. Exportar e importar JSON

**Problema:** não há como compartilhar uma ordem nem mandá-la para o arquivo curado.

**Como fazer:**
- Tudo acontece no navegador, sem endpoint novo:
  - **Exportar:** baixa `<nome>.json` no formato do `curated/orders.json` (`id`, `name`, `entries`). Sai uma ordem só,
    ou todas pela lista de ordens.
  - **Importar arquivo:** aceita uma ordem ou uma lista de ordens nesse formato.
    - Com o editor aberto, as entradas entram na ordem aberta.
    - Na lista de ordens, cada ordem do arquivo vira uma ordem nova. Se o `id` já existir, um novo é gerado.
- Linhas `jellyfin:` são exportadas com um aviso de que só valem neste servidor.

**Pronto quando:** exportar e importar devolve a mesma ordem, e o arquivo exportado é aceito como `curated/orders.json`.

---

## Para todas as versões

- **Testes:** cada item ganha pelo menos um teste unitário da parte lógica (parser, conversão, cache).
- **Documentação:** README e `ESBOCO.md` atualizados quando a versão sai.
- **Verificação no servidor:** depois de instalar, testo o critério de "pronto" de cada item no navegador.
  - Ordens de teste são apagadas no fim.
  - Nada é pedido no Seerr sem você confirmar.
- **Fora deste plano:** a API do AniDB, o TVDB e a leitura automática do Chiaki, pelas razões no `ESBOCO.md`.
