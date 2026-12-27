// Liste hücresinde (table.record-table) "…" ile kısalan metnin tamamını fareyle üstüne gelince tarayıcı ipucu (title) olarak
// gösterir. Elle verilmiş title'a dokunulmaz; telefonda kart listesinde metin sardığı için bir şey yapılmaz
// (docs/design-system/component-catalog.md → "Tek satır kuralı").
(function () {
    const phone = window.matchMedia('(max-width: 767.98px)');

    // Sorumlu hücresinde (OwnerCell) kısalan hücrenin kendisi değil, içindeki ad alanıdır.
    const clipped = cell => [cell, ...cell.querySelectorAll('.owner-cell > span:last-child')]
        .some(el => el.scrollWidth > el.clientWidth);

    document.addEventListener('mouseover', event => {
        const target = event.target;
        if (phone.matches || !(target instanceof Element)) {
            return;
        }

        const cell = target.closest('table.record-table > tbody > tr > td');
        if (!cell || cell.hasAttribute('colspan') || cell.matches('.actions, .row-menu-cell') || (cell.hasAttribute('title') && !cell.dataset.cellTip)) {
            return;
        }

        if (clipped(cell)) {
            cell.title = cell.innerText.trim().replace(/\s+/g, ' ');
            cell.dataset.cellTip = '1';
        } else if (cell.dataset.cellTip) {
            cell.removeAttribute('title');
            delete cell.dataset.cellTip;
        }
    });
})();
