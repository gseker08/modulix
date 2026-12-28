// Lookup bileşeni (ADR-0016) için küçük yardımcılar. Blazor olay başına preventDefault verebilir, tuş başına veremez;
// liste açıkken yön tuşları, Enter ve Esc varsayılanını burada engelleriz (Enter formu göndermesin, yön tuşu imleci oynatmasın).
window.modulixLookup = {
    guard: function (input) {
        if (!input || input.__lookupGuard) { return; }
        input.__lookupGuard = true;
        input.addEventListener('keydown', function (event) {
            if (input.getAttribute('aria-expanded') === 'true'
                && ['ArrowDown', 'ArrowUp', 'Enter', 'Escape'].indexOf(event.key) >= 0) {
                event.preventDefault();
            }
        });
    },
    // Girdinin kendisine değil dış kaba gönderilir: bileşenin arama işleyicisi çalışmaz, olay forma kabarcıklanır.
    changed: function (input) {
        var host = input && input.closest ? input.closest('.lookup, .tag-input') : null;
        if (host) { host.dispatchEvent(new Event('input', { bubbles: true })); }
    },
    // Etiket girişinde Enter formu göndermez, etiketi ekler.
    guardEnter: function (input) {
        if (!input) { return; }
        input.addEventListener('keydown', function (event) {
            if (event.key === 'Enter') { event.preventDefault(); }
        });
    },
    // Seçimi pencerede yapılan alan (PickField) değişince formun "değişti" izlemesi (form üstündeki oninput) haberdar olsun.
    notifyInput: function (element) {
        if (element) { element.dispatchEvent(new Event('input', { bubbles: true })); }
    },
    reveal: function (id) {
        var option = id ? document.getElementById(id) : null;
        if (option && option.scrollIntoView) { option.scrollIntoView({ block: 'nearest' }); }
    }
};

// Penceredeki (Modal) açılır liste: pencere gövdesi taşanı kestiği için gövdeye sığmayan liste görünmez.
// Sığmıyorsa liste akışa alınır (is-inline): pencere listeyle birlikte uzar, en çok ekran boyuna gelince gövde kayar.
// Sığan listede (ör. uzun form penceresi) görünüm değişmez; kendi kayan kayıt penceresinde liste görünür alana kaydırılır. LookupPicker ve RecordPicker aynı lookup-list sınıfını kullanır.
(function () {
    function fit(list) {
        if (list.hidden) { list.classList.remove('is-inline'); return; }
        // Telefonda liste ekranın altına sabitlenir, kesilmez.
        if (getComputedStyle(list).position === 'fixed') { return; }
        var body = list.closest('.mx-modal-body, .mx-modal.record-dialog');
        if (!body) { return; }
        // Kayıt penceresi (RecordDialog) kendisi kayar: liste kesilmez, yalnızca görünür alana kaydırılır.
        var clips = body.classList.contains('mx-modal-body');
        if (clips && !list.classList.contains('is-inline')) {
            if (list.getBoundingClientRect().bottom <= body.getBoundingClientRect().bottom - 4) { return; }
            list.classList.add('is-inline');
        }
        if (list.getBoundingClientRect().bottom > body.getBoundingClientRect().bottom) {
            list.scrollIntoView({ block: 'nearest' });
        }
    }

    document.addEventListener('focusin', function (event) {
        var target = event.target;
        var host = target && target.closest ? target.closest('.mx-modal .lookup') : null;
        var list = host ? host.querySelector('.lookup-list') : null;
        if (!list || list.__fitObserver) { return; }
        list.__fitObserver = new MutationObserver(function () { fit(list); });
        list.__fitObserver.observe(list, { attributes: true, attributeFilter: ['hidden'], childList: true });
        fit(list);
    });
})();
