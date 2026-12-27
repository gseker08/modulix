// Alan açıklaması baloncuğu (.form-text): alanın üstünde yer yoksa balona tip-below sınıfı verip alta açtırır
// (docs/design-system/component-catalog.md). Bileşen koduna dokunmaz; fare ve odak olaylarını belgeden dinler.
(function () {
    const controls = '.form-control, .form-select, input, select, textarea';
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

    function tipOf(field) {
        const children = Array.from(field.children);
        return children.some(child => child.matches(controls))
            ? children.find(child => child.matches('.form-text:not(.text-danger)'))
            : undefined;
    }

    // Yalnızca en yakın alan kapsayıcısına bakılır (doğrudan çocuklar); her fare hareketinde alt ağaç taranmaz.
    function place(event) {
        if (!(event.target instanceof Element)) {
            return;
        }

        // Fare kapsayıcının boşluğundaysa hedef kapsayıcının kendisidir; değilse içindeki etiket ya da giriş alanı.
        const inner = event.target.closest('label, .form-text, ' + controls);
        const field = [event.target, inner?.parentElement].find(candidate => candidate && tipOf(candidate));
        if (!field) {
            return;
        }

        const tip = tipOf(field);
        const room = field.getBoundingClientRect().top - topLimit(field);
        tip.classList.toggle('tip-below', room < tip.offsetHeight + gap);
    }

    document.addEventListener('mouseover', place);
    document.addEventListener('focusin', place);
})();
