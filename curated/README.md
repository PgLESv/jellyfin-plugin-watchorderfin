# Ordens curadas

`orders.json` é baixado pelo plugin uma vez por dia (configurável em "URL das ordens curadas").
Cada ordem usa o mesmo formato de linha das ordens manuais:

```json
[{ "id": "slug-unico", "name": "Nome exibido", "entries": ["tmdb:movie:1726 | Homem de Ferro", "tmdb:tv:1399 S01", "anilist:16498"] }]
```

Referências: `tmdb:movie:N`, `tmdb:tv:N [S01[E02]]`, `anilist:N`, `anidb:N`. Não use `jellyfin:` aqui: ids do Jellyfin
valem só num servidor. Para sugerir uma ordem, abra um pull request.
