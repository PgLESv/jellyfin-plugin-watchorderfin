// Watchorderfin: adds a "Watch Order" button to item details pages in jellyfin-web.
(function () {
    'use strict';
    if (window.__watchorderfin) return; // jellyfin-web can evaluate the script more than once
    window.__watchorderfin = true;

    const cache = new Map(); // itemId -> Promise<orders[]>
    const BUTTON_CLASS = 'btnWatchOrder';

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

    function openModal(orders) {
        const close = () => { overlay.remove(); document.removeEventListener('keydown', onKey); };
        const onKey = (e) => { if (e.key === 'Escape') close(); };
        const list = el('div', { className: 'wof-list' });
        const select = el('select', { className: 'wof-select', ariaLabel: 'Ordem' },
            orders.map((o, i) => el('option', { value: String(i), textContent: o.Name })));

        function render(order) {
            list.replaceChildren();
            let group = null;
            order.Entries.forEach((entry, i) => {
                if (entry.Group && entry.Group !== group) {
                    group = entry.Group;
                    list.append(el('h3', { className: 'wof-group', textContent: group }));
                }
                const label = (i + 1) + '. ' + entry.Title;
                if (entry.JellyfinId) {
                    const a = el('a', {
                        className: 'wof-entry wof-have',
                        href: '#/details?id=' + entry.JellyfinId + '&serverId=' + window.ApiClient.serverId(),
                        textContent: label,
                    });
                    a.addEventListener('click', close);
                    list.append(a);
                } else {
                    list.append(el('div', { className: 'wof-entry wof-missing', textContent: label + ' (não está na biblioteca)' }));
                }
            });
        }

        select.addEventListener('change', () => render(orders[Number(select.value)]));
        const closeBtn = el('button', { className: 'wof-close', type: 'button', textContent: '✕', ariaLabel: 'Fechar' });
        closeBtn.addEventListener('click', close);
        const dialog = el('div', { className: 'wof-dialog', role: 'dialog', ariaModal: 'true', ariaLabel: 'Watch Order' }, [
            el('div', { className: 'wof-header' }, [el('h2', { textContent: 'Watch Order' }), closeBtn]),
            orders.length > 1 ? select : el('div', { className: 'wof-subtitle', textContent: orders[0].Name }),
            list,
        ]);
        const overlay = el('div', { className: 'wof-overlay' }, [dialog]);
        overlay.addEventListener('click', (e) => { if (e.target === overlay) close(); });
        document.addEventListener('keydown', onKey);
        render(orders[0]);
        document.body.append(overlay);
        closeBtn.focus();
    }

    function makeButton(id, orders) {
        // same markup jellyfin-web uses for its own detail buttons, so it inherits the theme
        const btn = el('button', { type: 'button', className: 'button-flat detailButton emby-button ' + BUTTON_CLASS, title: 'Watch Order' }, [
            el('div', { className: 'detailButton-content' }, [
                el('span', { className: 'material-icons detailButton-icon format_list_numbered', ariaHidden: 'true' }),
            ]),
        ]);
        btn.dataset.itemId = id;
        btn.addEventListener('click', () => openModal(orders));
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

        const orders = await getOrders(id);
        if (!orders.length || currentItemId() !== id || container.querySelector('.' + BUTTON_CLASS)) return;
        container.append(makeButton(id, orders));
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
.wof-missing{opacity:.5}`,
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
