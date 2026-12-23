// Şablon düzenleyicisi (ADR-0066): alan işaretini gövde alanında imlecin olduğu yere ekler; alana hiç odaklanılmadıysa sona ekler.
// Alan listesindeki düğmeye tıklamak alanı odaktan çıkarır, bu yüzden alana bir kez odaklanıldığı işaretlenir (seçim aralığı odak gidince de korunur).
document.addEventListener('focusin', function (event) {
    if (event.target && (event.target.tagName === 'TEXTAREA' || event.target.tagName === 'INPUT')) { event.target.__touched = true; }
});

window.modulixTemplateEditor = {
    // Gönderim penceresinin zengin metin alanı (contenteditable). Yazılan HTML sunucuda doldurulup temizlenmiştir; gönderimde sunucu yeniden temizler.
    setHtml: function (id, html) {
        var element = document.getElementById(id);
        if (!element) { return ''; }
        element.innerHTML = html;
        return element.innerHTML;
    },
    getHtml: function (id) {
        var element = document.getElementById(id);
        return element ? element.innerHTML : '';
    },
    insertAtCaret: function (id, text) {
        var element = document.getElementById(id);
        if (!element) { return null; }
        var value = element.value || '';
        var focused = element.__touched === true;
        var start = focused ? element.selectionStart : value.length;
        var end = focused ? element.selectionEnd : value.length;
        element.value = value.slice(0, start) + text + value.slice(end);
        var caret = start + text.length;
        element.focus();
        element.setSelectionRange(caret, caret);
        // Blazor @bind değeri input olayıyla okur.
        element.dispatchEvent(new Event('input', { bubbles: true }));
        return element.value;
    }
};
