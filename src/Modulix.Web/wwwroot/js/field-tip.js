// Alan açıklaması baloncuğu (.form-text): alanın üstünde yer yoksa balona tip-below sınıfı verip alta açtırır
// (docs/design-system/component-catalog.md). Bileşen koduna dokunmaz; fare ve odak olaylarını belgeden dinler.
(function () {
    const tipSelector = ':scope > .form-text:not(.text-danger)';
    const controlSelector = ':scope > :is(.form-control, .form-select, input, select, textarea)';
    const gap = 8;

    // Balonun taşmaması gereken üst sınır: bölüm gövdesi, pencere/çekmece ya da yapışkan üst çubuk.
    function topLimit(field) {
        let limit = 0;
        const panel = field.closest('.mx-modal-body, .drawer');
        const header = panel ? null : document.querySelector('.app-header');
        if (panel) {
            limit = panel.getBoundingClientRect().top;
        } else if (header) {
            limit = header.getBoundingClientRect().bottom;
        }

        const body = field.closest('.section-card-body');
        return body ? Math.max(limit, body.getBoundingClientRect().top) : limit;
    }

    function place(event) {
        for (let field = event.target; field instanceof Element; field = field.parentElement) {
            const tip = field.querySelector(tipSelector);
            if (!tip || !field.querySelector(controlSelector)) {
                continue;
            }

            const room = field.getBoundingClientRect().top - topLimit(field);
            tip.classList.toggle('tip-below', room < tip.offsetHeight + gap);
        }
    }

    document.addEventListener('mouseover', place);
    document.addEventListener('focusin', place);
})();
