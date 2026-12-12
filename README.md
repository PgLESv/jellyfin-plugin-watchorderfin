# Watchorderfin

Plugin do Jellyfin (12.4+) que adiciona um botão **Watch Order** na página de filmes, séries e episódios.
Veja o plano completo em [ESBOCO.md](ESBOCO.md).

## MVP (o que já faz)

- **Filmes / coleções:** ordem de lançamento da coleção do TMDB a que o filme pertence.
- **Séries:** ordens alternativas de episódios do TMDB (episode groups: Absolute, DVD, Story arc...).
- Cada entrada leva ao item no Jellyfin, se ele estiver na biblioteca e visível para o usuário.

## Instalação para teste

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
