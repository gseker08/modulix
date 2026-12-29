// Kaydırma kabı (.table-responsive, .table-frame) içindeki satır menüsü (.row-menu-list): kap overflow-x: auto olduğundan mutlak konumlu menü kabın
// kenarında kırpılırdı. Menü açılınca fixed konuma alınır, düğmenin altına (sığmazsa üstüne) sağa yaslı yerleşir; kap ya da sayfa
// kayarsa menü kapanır (arka plan katmanına tıklanır). Bileşen koduna dokunmaz; Blazor çizimini DOM'dan izler
// (docs/design-system/component-catalog.md → "Satır menüsü kaydırma kabında").
(function () {
    const host = '.table-responsive, .table-frame';

    function place(menu) {
        const button = menu.closest('.row-menu')?.querySelector('button[aria-haspopup]');
        if (!button || !menu.closest(host)) {
            return;
        }

        const anchor = button.getBoundingClientRect();
        menu.style.position = 'fixed';
        menu.style.left = 'auto';
        menu.style.right = Math.max(8, document.documentElement.clientWidth - anchor.right) + 'px';
        menu.style.top = (anchor.bottom + 6) + 'px';
        menu.dataset.fixed = 'true';

        // Altına sığmıyorsa ve üstte yer varsa düğmenin üstüne açılır.
        const height = menu.getBoundingClientRect().height;
        if (anchor.bottom + 6 + height > window.innerHeight - 8 && anchor.top - 6 - height >= 8) {
            menu.style.top = (anchor.top - 6 - height) + 'px';
        }
    }

    new MutationObserver(records => {
        for (const record of records) {
            for (const node of record.addedNodes) {
                if (node.nodeType !== 1) {
                    continue;
                }

                if (node.matches('.row-menu-list')) {
                    place(node);
                } else {
                    node.querySelectorAll('.row-menu-list').forEach(place);
                }
            }
        }
    }).observe(document.body, { childList: true, subtree: true });

    // Açık menü varken kap ya da sayfa kayarsa (menünün kendi kaydırması hariç) menü yerinden oynar: kapat.
    function closeOnScroll(event) {
        const menu = document.querySelector('.row-menu-list[data-fixed]');
        if (!menu || (event.target instanceof Node && menu.contains(event.target))) {
            return;
        }

        menu.parentElement?.querySelector('.view-selector-backdrop')?.click();
    }

    window.addEventListener('scroll', closeOnScroll, true);
    window.addEventListener('resize', closeOnScroll);
})();
