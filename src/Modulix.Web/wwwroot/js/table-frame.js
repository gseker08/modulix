// Uzun tablo çerçevesi (.table-frame): masaüstünde tablo sayfayı aşağı uzatmaz, kendi çerçevesinde kayar; başlık satırı ve altındaki
// sayfalama görünür kalır. Çerçevenin yüksekliği sayfanın taştığı kadar kısaltılır (en az 240 px). Telefonda (768 px altı) tablo
// kart listesidir, çerçeve devre dışıdır. Tablo olmayan uzun listelerde .scroll-frame aynı kuralı kullanır (adı data-label). Bileşen koduna dokunmaz; Blazor çizimini DOM'dan izler
// (docs/design-system/component-catalog.md → "Uzun tablo çerçevesi").
(function () {
    const least = 240;
    const desktop = window.matchMedia('(min-width: 768px)');
    let queued = false;

    function visibleFrames() {
        return Array.from(document.querySelectorAll('.content .table-frame, .content .scroll-frame'))
            .filter(frame => frame.offsetParent !== null && !frame.closest('.mx-modal'));
    }

    function fit() {
        queued = false;
        const frames = visibleFrames();
        if (frames.length === 0) {
            return;
        }

        const positions = frames.map(frame => frame.scrollTop);
        frames.forEach(frame => { frame.style.maxHeight = ''; });

        if (desktop.matches) {
            const page = document.documentElement;
            const heights = new Map(frames.map(frame => [frame, frame.offsetHeight]));
            let excess = page.scrollHeight - window.innerHeight;

            // Önce en uzun tablo kısalır; yan yana duran tablolarda kazanç ölçülerek ilerlenir.
            for (const frame of [...frames].sort((a, b) => heights.get(b) - heights.get(a))) {
                const height = heights.get(frame);
                if (excess <= 0 || height <= least) {
                    break;
                }

                frame.style.maxHeight = Math.max(least, height - excess) + 'px';
                excess = page.scrollHeight - window.innerHeight;
            }
        }

        frames.forEach((frame, index) => {
            frame.scrollTop = positions[index];
            describe(frame);
        });
    }

    // Kayan çerçeveye klavyeyle de girilebilir; adı tablonun başlığından gelir.
    function describe(frame) {
        if (frame.scrollHeight > frame.clientHeight + 1 || frame.scrollWidth > frame.clientWidth + 1) {
            const name = frame.dataset.label ?? frame.querySelector('caption')?.textContent.trim();
            frame.tabIndex = 0;
            if (name) {
                frame.setAttribute('role', 'region');
                frame.setAttribute('aria-label', name);
            }
        } else {
            frame.removeAttribute('tabindex');
            frame.removeAttribute('role');
            frame.removeAttribute('aria-label');
        }
    }

    function queue() {
        if (!queued) {
            queued = true;
            requestAnimationFrame(fit);
        }
    }

    new MutationObserver(records => {
        if (records.some(record => !(record.target instanceof Element && record.target.closest('.mx-modal, .row-menu')))) {
            queue();
        }
    }).observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['hidden', 'open', 'aria-expanded'] });

    window.addEventListener('resize', queue);
    document.fonts?.ready.then(queue);
})();
