// Liste satırına (table.record-table) çift tıklama satırın kaydını düzenlemek için açar. Sırayla: satırın [data-row-open] işareti
// (RowMenu RowOpen, düzenle ikonlu IconAction), yoksa kayıt adı bağlantısı/düğmesi (td.primary); ikisi de yoksa bir şey olmaz.
// Yetki kararı sunucu tarafı bileşendedir: izni olmayan kullanıcıda işaret hiç çizilmez
// (docs/design-system/component-catalog.md → "Satıra çift tıklama").
(function () {
    const interactive = 'a, button, input, select, textarea, label, summary, [role="menu"], .row-menu, [contenteditable="true"]';

    document.addEventListener('dblclick', event => {
        const target = event.target;
        if (!(target instanceof Element)) {
            return;
        }

        const row = target.closest('table.record-table > tbody > tr');
        if (!row) {
            return;
        }

        const control = target.closest(interactive);
        if (control && row.contains(control)) {
            return;
        }

        // İç içe tablonun satırlarındaki hedefler sayılmaz.
        const own = selector => Array.from(row.querySelectorAll(selector))
            .find(el => el.closest('tr') === row && !el.disabled);

        const open = own('[data-row-open]') ?? own('td.primary a[href], td.primary > .btn-link');
        if (!open) {
            return;
        }

        window.getSelection()?.removeAllRanges();
        open.click();
    });
})();
