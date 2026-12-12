// Watchorderfin: adds a "Watch Order" button to item details pages in jellyfin-web.
(function () {
    'use strict';
    if (window.__watchorderfin) return; // jellyfin-web can evaluate the script more than once
    window.__watchorderfin = true;

    const cache = new Map(); // itemId -> Promise<orders[]>
    const BUTTON_CLASS = 'btnWatchOrder';
    const PLUGIN_ID = '859beff4-73a0-416b-8b79-e6bceec77bab';
    let adminPromise = null;

    function isAdmin() {
        if (!adminPromise) {
            adminPromise = window.ApiClient.getCurrentUser()
                .then((u) => !!(u && u.Policy && u.Policy.IsAdministrator))
                .catch(() => false);
        }
        return adminPromise;
    }

    function newId() {
        // crypto.randomUUID needs https; LAN servers are often plain http
        return Date.now().toString(16) + Math.random().toString(16).slice(2, 10);
    }

    function pad(n) { return String(n == null ? 0 : n).padStart(2, '0'); }

    // the line a manual order stores for an entry of an automatic order
    function refOf(entry) {
        if (entry.Ref) return entry.Ref;
        if (entry.Kind === 'anime' && entry.AniListId) return 'anilist:' + entry.AniListId;
        if (entry.Kind === 'movie' && entry.TmdbId) return 'tmdb:movie:' + entry.TmdbId;
        if (entry.Kind === 'episode' && entry.TmdbId) return 'tmdb:tv:' + entry.TmdbId + ' S' + pad(entry.Season) + 'E' + pad(entry.Episode);
        return entry.JellyfinId ? 'jellyfin:' + entry.JellyfinId : null;
    }

    function line(ref, title, note) {
        const clean = (t) => String(t).replace(/\|/g, '/').trim();
        return ref + ' | ' + clean(title) + (note ? ' | ' + clean(note) : '');
    }

    function editLink(orderId) {
        return '#/configurationpage?name=Watchorderfin&edit=' + encodeURIComponent(orderId);
    }

    async function saveManualOrders(change) {
        const config = await window.ApiClient.getPluginConfiguration(PLUGIN_ID);
        config.ManualOrders = change(config.ManualOrders || []);
        await window.ApiClient.updatePluginConfiguration(PLUGIN_ID, config);
    }

    function currentItemId() {
        const hash = window.location.hash;
        if (!hash.includes('/details')) return null;
        return new URLSearchParams(hash.split('?')[1] || '').get('id');
    }

    function getOrders(id) {
        if (!cache.has(id)) {
            const p = window.ApiClient.getJSON(window.ApiClient.getUrl('WatchOrder/' + id)).catch(() => []);
            cache.set(id, p);
            // an empty answer may be a temporary AniList rate limit: ask again on the next visit
            p.then((orders) => { if (!orders.length) cache.delete(id); });
        }
        return cache.get(id);
    }

    function el(tag, props, children) {
        const node = Object.assign(document.createElement(tag), props || {});
        (children || []).forEach((c) => c && node.append(c));
        return node;
    }

    const SEERR_STATUS = { 2: 'Pendente', 3: 'Processando', 4: 'Parcialmente disponível', 5: 'Disponível no Seerr' };

    // fills in Seerr's status after the list is shown, so a slow Seerr never delays the dialog
    async function showStatuses(buttons) {
        if (!buttons.length) return;
        try {
            const statuses = await window.ApiClient.ajax({
                type: 'POST',
                url: window.ApiClient.getUrl('WatchOrder/Request/Status'),
                data: JSON.stringify(buttons.slice(0, 50).map((b) => b.request)),
                contentType: 'application/json',
                dataType: 'json',
            });
            statuses.forEach((status, i) => {
                const label = SEERR_STATUS[status];
                if (!label) return;
                const btn = buttons[i].button;
                btn.textContent = label;
                btn.title = label;
                btn.disabled = true;
            });
        } catch (e) {
            // status is a nicety: the Solicitar buttons still work
        }
    }

    function withNote(node, entry) {
        if (entry.Note) node.append(' ', el('span', { className: 'wof-note', textContent: entry.Note }));
        return node;
    }

    function openModal(itemId, orders, admin) {
        const close = () => { overlay.remove(); document.removeEventListener('keydown', onKey); };
        const onKey = (e) => { if (e.key === 'Escape') close(); };
        const list = el('div', { className: 'wof-list' });
        const top = el('div'); // the Continue button, kept outside the scrolling list
        const select = el('select', { className: 'wof-select', ariaLabel: 'Ordem' },
            orders.map((o, i) => el('option', { value: String(i), textContent: o.Name })));

        function render(order) {
            list.replaceChildren();
            top.replaceChildren();
            const requestButtons = [];
            let group = null;
            const href = (entry) => '#/details?id=' + entry.JellyfinId + '&serverId=' + window.ApiClient.serverId();
            const next = order.Entries.find((e) => e.JellyfinId && e.Played === false);
            let nextLink = null;
            if (next) {
                const started = order.Entries.some((e) => e.Played);
                const go = el('a', { className: 'wof-btn wof-continue', href: href(next), textContent: (started ? 'Continuar: ' : 'Começar: ') + next.Title });
                go.addEventListener('click', close);
                top.append(go);
            }
            order.Entries.forEach((entry, i) => {
                if (entry.Group && entry.Group !== group) {
                    group = entry.Group;
                    list.append(el('h3', { className: 'wof-group', textContent: group }));
                }
                const label = (i + 1) + '. ' + entry.Title;
                if (entry.JellyfinId) {
                    const a = el('a', {
                        className: 'wof-entry wof-have' + (entry.Played ? ' wof-played' : '') + (entry === next ? ' wof-next' : ''),
                        href: href(entry),
                        textContent: (entry.Played ? '✓ ' : '') + label + (entry === next ? '  — próximo' : ''),
                    });
                    a.addEventListener('click', close);
                    if (entry === next) nextLink = a;
                    list.append(withNote(a, entry));
                } else if (entry.Request) {
                    const ask = el('button', { type: 'button', className: 'wof-btn wof-request', textContent: 'Solicitar' });
                    const what = entry.Request.Season ? 'temporada ' + entry.Request.Season : entry.Request.MediaType === 'tv' ? 'série' : 'filme';
                    ask.title = 'Pedir ' + what + ' no Seerr';
                    ask.addEventListener('click', async () => {
                        ask.disabled = true;
                        ask.textContent = '...';
                        try {
                            const r = await window.ApiClient.ajax({
                                type: 'POST',
                                url: window.ApiClient.getUrl('WatchOrder/Request'),
                                data: JSON.stringify(entry.Request),
                                contentType: 'application/json',
                                dataType: 'json',
                            });
                            ask.textContent = r.Message;
                            ask.title = r.Message;
                            if (!r.Ok) { ask.disabled = false; ask.classList.add('wof-error'); }
                        } catch (e) {
                            ask.textContent = 'Erro';
                            ask.disabled = false;
                        }
                    });
                    requestButtons.push({ button: ask, request: entry.Request });
                    list.append(el('div', { className: 'wof-entry wof-row' }, [
                        withNote(el('span', { className: 'wof-missing', textContent: label + ' (não está na biblioteca)' }), entry),
                        ask,
                    ]));
                } else {
                    list.append(withNote(el('div', { className: 'wof-entry wof-missing', textContent: label + ' (não está na biblioteca)' }), entry));
                }
            });
            showStatuses(requestButtons);
            // bring the next entry into view once the dialog is on screen
            if (nextLink) requestAnimationFrame(() => nextLink.scrollIntoView({ block: 'center' }));
        }

        let current = orders[0];
        const adminBox = el('div', { className: 'wof-admin' });
        select.addEventListener('change', () => { current = orders[Number(select.value)]; render(current); if (admin) renderAdmin(); });

        async function reopen() {
            cache.delete(itemId);
            close();
            const fresh = await getOrders(itemId);
            openModal(itemId, fresh, admin);
        }

        // admin tools: add this item to a manual order, copy an automatic order, edit a manual one
        async function renderAdmin() {
            const config = await window.ApiClient.getPluginConfiguration(PLUGIN_ID);
            const manual = config.ManualOrders || [];
            const target = el('select', { className: 'wof-select', ariaLabel: 'Ordem manual' }, [
                el('option', { value: '', textContent: '+ Nova ordem' }),
            ].concat(manual.map((o) => el('option', { value: o.Id, textContent: o.Name || 'Sem nome' }))));
            const name = el('input', { className: 'wof-input', placeholder: 'Nome da nova ordem', ariaLabel: 'Nome da nova ordem' });
            target.addEventListener('change', () => { name.hidden = !!target.value; });
            const status = el('span', { className: 'wof-status', role: 'status' });

            const add = el('button', { type: 'button', className: 'wof-btn wof-btn-primary', textContent: 'Adicionar este item' });
            add.addEventListener('click', async () => {
                if (!target.value && !name.value.trim()) { name.focus(); status.textContent = 'Dê um nome para a nova ordem.'; return; }
                add.disabled = true;
                try {
                    const refs = await window.ApiClient.ajax({
                        type: 'POST',
                        url: window.ApiClient.getUrl('WatchOrder/Manual/Refs'),
                        data: JSON.stringify([itemId]),
                        contentType: 'application/json',
                        dataType: 'json',
                    });
                    const row = line(refs[0].Ref, refs[0].Title);
                    const chosen = manual.find((o) => o.Id === target.value);
                    if (chosen && (chosen.Entries || '').split('\n').some((l) => l.split('|')[0].trim() === refs[0].Ref)) {
                        status.textContent = 'Este item já está nessa ordem.';
                        add.disabled = false;
                        return;
                    }
                    await saveManualOrders((all) => {
                        const existing = all.find((o) => o.Id === target.value);
                        if (existing) existing.Entries = (existing.Entries ? existing.Entries.replace(/\s+$/, '') + '\n' : '') + row;
                        else all.push({ Id: newId(), Name: name.value.trim(), Entries: row });
                        return all;
                    });
                    await reopen();
                } catch (e) {
                    add.disabled = false;
                    status.textContent = 'Erro ao salvar.';
                }
            });

            const actions = [];
            if (current && current.Source === 'Manual') {
                actions.push(el('a', { className: 'wof-btn', href: editLink(current.Id.replace(/^manual-/, '')), textContent: 'Editar esta ordem' }));
            } else if (current) {
                const copy = el('button', { type: 'button', className: 'wof-btn', textContent: 'Copiar como ordem manual' });
                copy.addEventListener('click', async () => {
                    copy.disabled = true;
                    const id = newId();
                    const rows = current.Entries.map((e) => { const r = refOf(e); return r && line(r, e.Title, e.Note); }).filter(Boolean);
                    try {
                        await saveManualOrders((all) => all.concat([{ Id: id, Name: current.Name + ' (cópia)', Entries: rows.join('\n') }]));
                        close();
                        window.location.hash = editLink(id);
                    } catch (e) {
                        copy.disabled = false;
                        status.textContent = 'Erro ao salvar.';
                    }
                });
                actions.push(copy);
            }

            adminBox.replaceChildren(
                el('div', { className: 'wof-admin-title', textContent: 'Administrador' }),
                el('div', { className: 'wof-admin-row' }, [target, name, add]),
                el('div', { className: 'wof-admin-row' }, actions.concat([status])),
            );
        }
        const closeBtn = el('button', { className: 'wof-close', type: 'button', textContent: '✕', ariaLabel: 'Fechar' });
        closeBtn.addEventListener('click', close);
        const dialog = el('div', { className: 'wof-dialog', role: 'dialog', ariaModal: 'true', ariaLabel: 'Watch Order' }, [
            el('div', { className: 'wof-header' }, [el('h2', { textContent: 'Watch Order' }), closeBtn]),
            orders.length > 1 ? select : orders.length ? el('div', { className: 'wof-subtitle', textContent: orders[0].Name }) : null,
            top,
            list,
            admin ? adminBox : null,
        ]);
        const overlay = el('div', { className: 'wof-overlay' }, [dialog]);
        overlay.addEventListener('click', (e) => { if (e.target === overlay) close(); });
        document.addEventListener('keydown', onKey);
        if (orders.length) render(orders[0]);
        else list.append(el('div', { className: 'wof-subtitle', textContent: 'Nenhuma ordem para este item ainda.' }));
        if (admin) renderAdmin();
        document.body.append(overlay);
        closeBtn.focus();
    }

    function makeButton(id, orders, admin) {
        // same markup jellyfin-web uses for its own detail buttons, so it inherits the theme
        const btn = el('button', { type: 'button', className: 'button-flat detailButton emby-button ' + BUTTON_CLASS, title: 'Watch Order' }, [
            el('div', { className: 'detailButton-content' }, [
                el('span', { className: 'material-icons detailButton-icon format_list_numbered', ariaHidden: 'true' }),
            ]),
        ]);
        btn.dataset.itemId = id;
        // ask again on every open: what the user watched changes, and the server keeps its own cache
        btn.addEventListener('click', async () => {
            cache.delete(id);
            const fresh = await getOrders(id);
            openModal(id, fresh.length ? fresh : orders, admin);
        });
        return btn;
    }

    async function update() {
        const id = currentItemId();
        if (!id || !window.ApiClient) return;
        // jellyfin-web keeps old pages in the DOM hidden; only touch the visible one
        const container = document.querySelector('.itemDetailPage:not(.hide) .mainDetailButtons');
        if (!container) return;
        const existing = container.querySelector('.' + BUTTON_CLASS);
        if (existing && existing.dataset.itemId === id) return;
        if (existing) existing.remove();

        const [orders, admin] = await Promise.all([getOrders(id), isAdmin()]);
        // admins always get the button, so they can start a manual order from any item
        if ((!orders.length && !admin) || currentItemId() !== id || container.querySelector('.' + BUTTON_CLASS)) return;
        container.append(makeButton(id, orders, admin));
    }

    const style = el('style', {
        textContent: `
.wof-overlay{position:fixed;inset:0;background:rgba(0,0,0,.7);z-index:10000;display:flex;align-items:center;justify-content:center}
.wof-dialog{background:#202020;color:#fff;border-radius:.5em;width:min(40em,92vw);max-height:85vh;display:flex;flex-direction:column;padding:1em 1.5em}
.wof-header{display:flex;justify-content:space-between;align-items:center}
.wof-header h2{margin:.2em 0}
.wof-close{background:none;border:0;color:inherit;font-size:1.4em;cursor:pointer}
.wof-select{margin:.5em 0;padding:.4em;background:#303030;color:#fff;border:1px solid #555;border-radius:.3em}
.wof-subtitle{opacity:.8;margin:.5em 0}
.wof-list{overflow-y:auto}
.wof-group{font-size:1em;margin:1em 0 .3em;opacity:.8}
.wof-entry{display:block;padding:.35em .2em;border-bottom:1px solid #333;color:inherit;text-decoration:none}
a.wof-entry:hover,a.wof-entry:focus{background:#00a4dc33}
.wof-missing{opacity:.5}
.wof-played{opacity:.6}
.wof-note{font-size:.8em;font-weight:normal;padding:.05em .45em;border-radius:.6em;background:#ffffff22;white-space:nowrap}
.wof-next{background:#00a4dc22;border-left:3px solid #00a4dc;font-weight:bold}
a.wof-continue{display:block;margin:.2em 0 .6em;text-align:center;text-decoration:none}
.wof-admin{border-top:1px solid #444;margin-top:.8em;padding-top:.6em}
.wof-admin-title{font-size:.8em;opacity:.6;margin-bottom:.4em}
.wof-admin-row{display:flex;gap:.5em;flex-wrap:wrap;align-items:center;margin:.3em 0}
.wof-admin .wof-select,.wof-input{margin:0;padding:.4em;background:#303030;color:#fff;border:1px solid #555;border-radius:.3em;font:inherit}
.wof-input{flex:1;min-width:10em}
.wof-btn{background:#3a3a3a;color:#fff;border:0;border-radius:.3em;padding:.45em .8em;cursor:pointer;font:inherit;text-decoration:none}
.wof-btn:hover,.wof-btn:focus-visible{background:#4a4a4a}
.wof-btn-primary{background:#00a4dc}
.wof-btn:disabled{opacity:.5;cursor:default}
.wof-status{opacity:.8;font-size:.9em}
.wof-row{display:flex;align-items:center;gap:.5em;justify-content:space-between}
.wof-request{flex:none;padding:.25em .7em;font-size:.85em}
.wof-error{background:#7a2a2a}`,
    });
    document.head.append(style);

    let scheduled = false;
    new MutationObserver(() => {
        if (scheduled) return;
        scheduled = true;
        requestAnimationFrame(() => { scheduled = false; update(); });
    }).observe(document.body, { childList: true, subtree: true });
    window.addEventListener('hashchange', update);
})();
