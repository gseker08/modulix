// Belge şablonunun zengin metin düzenleyicisi (ADR-0066 dilim d4): contenteditable yüzey, harici kütüphane yok.
// Saklanan biçim değişmez: izinli HTML + {{…}} işaretleri. İşaretler yüzeyde bölünemez çip olarak görünür, değere yalnız {{anahtar}} yazılır.
// Güvenlik: yüzeye giren her HTML (kayıtlı gövde, HTML kaynağı, yapıştırma) betik çalıştırmayan ayrık belgede çözümlenir ve
// aşağıdaki izin listesinden createElement ile yeniden kurulur; canlı DOM'a ham dize yazılmaz. Sunucu temizliği asıl güvencedir.
// Listeler Modulix.Core/Templates/HtmlSanitizer.cs ile aynıdır (img hariç); DocumentEditorTextTests karşılaştırır.
(function () {
    'use strict';

    const ALLOWED_TAGS = ['p', 'br', 'b', 'strong', 'i', 'em', 'u', 'a', 'ul', 'ol', 'li', 'table', 'thead', 'tbody', 'tr', 'td', 'th',
        'span', 'div', 'h1', 'h2', 'h3', 'h4', 'hr'];
    const ALLOWED_ATTRIBUTES = {
        a: ['href', 'title'],
        td: ['colspan', 'rowspan', 'align'],
        th: ['colspan', 'rowspan', 'align'],
        table: ['border', 'cellpadding', 'cellspacing', 'width', 'align'],
        div: ['align'],
        p: ['align']
    };
    // İçeriğiyle birlikte atılanlar.
    const DROPPED_TAGS = ['script', 'style', 'iframe', 'object', 'embed', 'noscript', 'template', 'textarea', 'title', 'head', 'svg', 'math',
        'applet', 'frameset', 'meta', 'link', 'base', 'xml'];
    const SAFE_SCHEMES = ['http://', 'https://', 'mailto:', 'tel:'];
    const BLOCKS_TO_DIV = ['h5', 'h6', 'blockquote', 'pre', 'section', 'article', 'header', 'footer'];
    const HEADINGS = ['h1', 'h2', 'h3', 'h4'];
    const BLOCKS = ['p', 'div', 'ul', 'ol', 'li', 'table', 'thead', 'tbody', 'tr', 'td', 'th', 'h1', 'h2', 'h3', 'h4', 'hr'];
    const ALIGN_HOSTS = ['p', 'div', 'td', 'th', 'li', 'h1', 'h2', 'h3', 'h4'];
    const TOKEN = /\{\{\s*([A-Za-z0-9_.\-]+)\s*\}\}/g;
    const WHOLE_TOKEN = /^\{\{\s*([A-Za-z0-9_.\-]+)\s*\}\}$/;
    const HTML_NAMESPACE = 'http://www.w3.org/1999/xhtml';

    const instances = new Map();

    function tagOf(node) {
        return node && node.nodeType === 1 ? node.localName : '';
    }

    function isSafeUrl(url) {
        const compact = url.replace(/[\u0000-\u0020\u007f-\u009f\s]/g, '').toLowerCase();
        return WHOLE_TOKEN.test(url.trim()) || SAFE_SCHEMES.some(scheme => compact.startsWith(scheme));
    }

    function isChip(node) {
        return tagOf(node) === 'span' && WHOLE_TOKEN.test(node.getAttribute('data-mx-token') || '');
    }

    // ---- Temizleyici ----

    // source'un çocuklarını izin listesine göre target'ın belgesinde yeniden kurar. options.chips: çip span'ları işaret metnine döner.
    function rebuild(source, target, options) {
        const doc = target.ownerDocument;
        source.childNodes.forEach(node => {
            if (node.nodeType === 3) {
                target.appendChild(doc.createTextNode(node.nodeValue));
                return;
            }

            if (node.nodeType !== 1 || node.namespaceURI !== HTML_NAMESPACE) {
                return;
            }

            const original = node.localName;
            if (DROPPED_TAGS.includes(original)) {
                return;
            }

            if (options.chips && isChip(node)) {
                target.appendChild(doc.createTextNode(node.getAttribute('data-mx-token')));
                return;
            }

            const name = BLOCKS_TO_DIV.includes(original) ? 'div' : original;
            const style = node.getAttribute('style') !== null ? node.style : null;
            const unbold = style && (name === 'b' || name === 'strong') && (style.fontWeight === 'normal' || style.fontWeight === '400');
            if (!ALLOWED_TAGS.includes(name) || unbold) {
                rebuild(node, styled(target, style, name), options);
                return;
            }

            const element = doc.createElement(name);
            (ALLOWED_ATTRIBUTES[name] || []).forEach(attribute => {
                const value = node.getAttribute(attribute);
                if (value !== null && (attribute !== 'href' || isSafeUrl(value))) {
                    element.setAttribute(attribute, value);
                }
            });

            // Tarayıcının birleştirirken eklediği yalnız stil taşıyan span'lar birikmesin.
            if (name === 'span' && style && element.attributes.length === 0) {
                rebuild(node, styled(target, style, name), options);
                return;
            }

            const align = style ? style.textAlign : '';
            const aligned = ['left', 'center', 'right', 'justify'].includes(align);
            let parent = target;
            if (aligned && (ALLOWED_ATTRIBUTES[name] || []).includes('align') && name !== 'table') {
                if (!element.hasAttribute('align')) {
                    element.setAttribute('align', align);
                }
            }
            else if (aligned && HEADINGS.includes(name)) {
                parent = target.appendChild(doc.createElement('div'));
                parent.setAttribute('align', align);
            }

            parent.appendChild(element);
            let inner = element;
            if (aligned && name === 'li') {
                inner = element.appendChild(doc.createElement('div'));
                inner.setAttribute('align', align);
            }

            if (name !== 'br' && name !== 'hr') {
                rebuild(node, ['b', 'strong', 'table', 'tbody', 'thead', 'tr', 'ul', 'ol'].includes(name) ? inner : styled(inner, style, name), options);
            }
        });
    }

    // style içindeki kalın/italik/altı çizili etikete çevrilir; içeriğin ekleneceği en iç öğeyi döndürür.
    function styled(target, style, name) {
        if (!style) {
            return target;
        }

        let inner = target;
        const wrap = tag => { inner = inner.appendChild(inner.ownerDocument.createElement(tag)); };
        const weight = style.fontWeight;
        if ((weight === 'bold' || weight === 'bolder' || Number(weight) >= 600) && !HEADINGS.includes(name) && name !== 'th') {
            wrap('b');
        }

        if (style.fontStyle === 'italic' && name !== 'i' && name !== 'em') {
            wrap('i');
        }

        if ((style.textDecorationLine || style.textDecoration || '').includes('underline') && name !== 'u' && name !== 'a') {
            wrap('u');
        }

        return inner;
    }

    // Düzenleme sırasında p içine düşen liste, tablo ya da paragraf dışarı alınır (yeniden açılınca boş paragraf oluşmasın).
    function liftBlocks(container) {
        const doc = container.ownerDocument;
        const nested = Array.from(container.querySelectorAll('p')).reverse();
        nested.forEach(paragraph => {
            if (!Array.from(paragraph.childNodes).some(child => BLOCKS.includes(tagOf(child)))) {
                return;
            }

            const align = paragraph.getAttribute('align');
            let run = null;
            const parts = [];
            Array.from(paragraph.childNodes).forEach(child => {
                if (BLOCKS.includes(tagOf(child))) {
                    run = null;
                    let block = child;
                    if (align) {
                        block = doc.createElement('div');
                        block.setAttribute('align', align);
                        block.appendChild(child);
                    }

                    parts.push(block);
                    return;
                }

                if (!run) {
                    run = doc.createElement('p');
                    if (align) {
                        run.setAttribute('align', align);
                    }

                    parts.push(run);
                }

                run.appendChild(child);
            });

            const kept = parts.filter(part => part.localName !== 'p' || part.textContent !== '' || part.childElementCount > 1
                || (part.childElementCount === 1 && part.firstElementChild.localName !== 'br'));
            paragraph.replaceWith(...kept);
        });
    }

    // Bir düğümün çocuklarını saklanacak HTML dizesine çevirir (ayrık belgede kurulur, yalnız okunur).
    function serialize(source) {
        const container = document.implementation.createHTMLDocument('').createElement('div');
        rebuild(source, container, { chips: true });
        liftBlocks(container);
        return container.innerHTML;
    }

    function parse(html) {
        return new DOMParser().parseFromString(html || '', 'text/html').body;
    }

    // ---- Çipler ----

    function createChip(state, raw) {
        const chip = document.createElement('span');
        chip.className = 'doc-chip';
        chip.setAttribute('contenteditable', 'false');
        chip.setAttribute('data-mx-token', raw);
        decorate(state, chip);
        return chip;
    }

    function decorate(state, chip) {
        const match = WHOLE_TOKEN.exec(chip.getAttribute('data-mx-token') || '');
        if (!match) {
            return;
        }

        const key = match[1];
        const label = state.fields.get(key);
        const line = key.startsWith('satir.');
        const record = line || key.startsWith('alan.');
        // Alan kataloğu yüklenemediyse ya da kayıt türü seçilmediyse "bilinmeyen" hükmü verilmez.
        const unknown = label === undefined && state.fields.size > 0 && (state.checkRecordFields || !record);
        const warn = unknown || (line && !chip.closest('tr'));
        const text = label === undefined ? key : label;
        if (chip.textContent !== text) {
            chip.textContent = text;
        }

        chip.classList.toggle('is-unknown', warn);
        if (warn) {
            chip.setAttribute('title', state.unknownTitle);
        }
        else {
            chip.removeAttribute('title');
        }
    }

    function refreshChips(state) {
        state.element.querySelectorAll('span[data-mx-token]').forEach(chip => decorate(state, chip));
    }

    // Yalnız metin düğümlerindeki işaretler çipe döner; öznitelik değerlerine dokunulmaz.
    function chipify(state) {
        const walker = document.createTreeWalker(state.element, NodeFilter.SHOW_TEXT);
        const nodes = [];
        while (walker.nextNode()) {
            const node = walker.currentNode;
            if (node.nodeValue.includes('{{') && !node.parentElement.closest('span[data-mx-token]')) {
                nodes.push(node);
            }
        }

        nodes.forEach(node => {
            const value = node.nodeValue;
            const fragment = document.createDocumentFragment();
            let last = 0;
            for (const match of value.matchAll(TOKEN)) {
                fragment.appendChild(document.createTextNode(value.slice(last, match.index)));
                const chip = createChip(state, match[0]);
                fragment.appendChild(chip);
                last = match.index + match[0].length;
            }

            if (last > 0) {
                fragment.appendChild(document.createTextNode(value.slice(last)));
                const parent = node.parentNode;
                parent.replaceChild(fragment, node);
                // Satır denetimi ancak çip ağaca girdikten sonra doğru sonuç verir.
                parent.querySelectorAll('span[data-mx-token]').forEach(chip => decorate(state, chip));
            }
        });
    }

    function load(state, html) {
        const fragment = document.createDocumentFragment();
        const holder = document.createElement('div');
        rebuild(parse(html), holder, { chips: false });
        while (holder.firstChild) {
            fragment.appendChild(holder.firstChild);
        }

        state.element.replaceChildren(fragment);
        chipify(state);
        state.range = null;
    }

    // ---- Seçim ve bildirim ----

    function editable(state) {
        return state.element.getAttribute('contenteditable') === 'true';
    }

    function contains(state, node) {
        return node === state.element || state.element.contains(node);
    }

    function currentRange(state) {
        const selection = document.getSelection();
        if (selection.rangeCount === 0) {
            return null;
        }

        const range = selection.getRangeAt(0);
        return contains(state, range.startContainer) && contains(state, range.endContainer) ? range : null;
    }

    function select(state, range) {
        const selection = document.getSelection();
        selection.removeAllRanges();
        selection.addRange(range);
        state.range = range.cloneRange();
    }

    function caretInside(state, node, atStart) {
        const range = document.createRange();
        range.selectNodeContents(node);
        range.collapse(atStart !== false);
        select(state, range);
    }

    // Son imleç konumunu geri yükler; yoksa (hiç odaklanılmadıysa) gövdenin sonuna gider.
    function restore(state) {
        const saved = state.range;
        state.element.focus({ preventScroll: true });
        if (saved && contains(state, saved.startContainer) && contains(state, saved.endContainer)) {
            select(state, saved);
            return saved;
        }

        const last = state.element.lastElementChild;
        const host = last && ['p', 'div'].includes(last.localName) && last === state.element.lastChild ? last : state.element;
        caretInside(state, host, false);
        return document.getSelection().getRangeAt(0);
    }

    function closest(state, node, selector) {
        const element = node && node.nodeType === 1 ? node : node && node.parentElement;
        const found = element ? element.closest(selector) : null;
        return found && found !== state.element && state.element.contains(found) ? found : null;
    }

    function emit(state) {
        refreshChips(state);
        // WASM'de eşzamanlı çağrı: kaydetme düğmesine basıldığında değer güncel olur.
        state.dotNet.invokeMethod('OnInput', serialize(state.element));
        report(state);
    }

    function report(state) {
        const range = currentRange(state);
        if (!range) {
            return;
        }

        const host = closest(state, range.startContainer, '[align]:not(table)');
        const align = host ? host.getAttribute('align').toLowerCase() : 'left';
        const current = {
            bold: document.queryCommandState('bold'),
            italic: document.queryCommandState('italic'),
            underline: document.queryCommandState('underline'),
            ul: document.queryCommandState('insertUnorderedList'),
            ol: document.queryCommandState('insertOrderedList'),
            align: align,
            inTable: closest(state, range.startContainer, 'tr') !== null
        };
        const stamp = JSON.stringify(current);
        if (stamp !== state.stamp) {
            state.stamp = stamp;
            state.dotNet.invokeMethodAsync('OnState', current).catch(() => {});
        }
    }

    // Birden çok DOM değişikliğini tek bildirimle yapar.
    function quietly(state, action) {
        state.quiet = true;
        try {
            action();
        }
        finally {
            state.quiet = false;
        }

        emit(state);
    }

    // ---- Hizalama ----

    function alignHosts(state, range) {
        const nodes = [];
        if (!range.collapsed) {
            const walker = document.createTreeWalker(state.element, NodeFilter.SHOW_TEXT | NodeFilter.SHOW_ELEMENT);
            while (walker.nextNode()) {
                const node = walker.currentNode;
                const leaf = node.nodeType === 3 ? node.nodeValue.trim() !== '' : node.localName === 'br';
                if (leaf && range.intersectsNode(node) && !(node === range.endContainer && range.endOffset === 0)) {
                    nodes.push(node);
                }
            }
        }

        if (nodes.length === 0) {
            const container = range.startContainer;
            nodes.push(container.nodeType === 1 && container.childNodes.length > 0
                ? container.childNodes[Math.min(range.startOffset, container.childNodes.length - 1)]
                : container);
        }

        return nodes;
    }

    function setAlign(state, node, value) {
        if (!node.isConnected) {
            return;
        }

        let host = node === state.element ? null : closest(state, node, ALIGN_HOSTS.join(','));
        if (!host) {
            // Kökteki serbest satır: bitişik satır içi düğümler bir div içine alınır.
            let first = node;
            while (first !== state.element && first.parentNode !== state.element) {
                first = first.parentNode;
            }

            if (first === state.element) {
                host = state.element.appendChild(document.createElement('div'));
                host.appendChild(document.createElement('br'));
            }
            else if (BLOCKS.includes(tagOf(first))) {
                return;
            }
            else {
                const inline = sibling => sibling && !BLOCKS.includes(tagOf(sibling));
                while (inline(first.previousSibling) && tagOf(first.previousSibling) !== 'br') {
                    first = first.previousSibling;
                }

                host = document.createElement('div');
                state.element.insertBefore(host, first);
                let next = first;
                while (inline(next)) {
                    const following = next.nextSibling;
                    host.appendChild(next);
                    if (tagOf(next) === 'br') {
                        break;
                    }

                    next = following;
                }
            }
        }
        else if (host.localName === 'li') {
            let inner = host.firstElementChild;
            if (!inner || inner.localName !== 'div') {
                inner = document.createElement('div');
                Array.from(host.childNodes).filter(child => !['ul', 'ol'].includes(tagOf(child))).forEach(child => inner.appendChild(child));
                host.insertBefore(inner, host.firstChild);
            }

            host = inner;
        }
        else if (HEADINGS.includes(host.localName)) {
            let wrapper = host.parentElement;
            if (wrapper === state.element || wrapper.localName !== 'div' || wrapper.children.length !== 1) {
                wrapper = document.createElement('div');
                host.replaceWith(wrapper);
                wrapper.appendChild(host);
            }

            host = wrapper;
        }

        host.setAttribute('align', value);
    }

    function align(state, value) {
        const range = restore(state);
        const points = [range.startContainer, range.startOffset, range.endContainer, range.endOffset];
        const nodes = alignHosts(state, range);
        quietly(state, () => {
            nodes.forEach(node => setAlign(state, node, value));
            if (points[0].isConnected && points[2].isConnected) {
                const next = document.createRange();
                try {
                    next.setStart(points[0], points[1]);
                    next.setEnd(points[2], points[3]);
                    select(state, next);
                }
                catch {
                    caretInside(state, points[0], false);
                }
            }
        });
    }

    function exec(state, command) {
        const native = { bold: 'bold', italic: 'italic', underline: 'underline', ul: 'insertUnorderedList', ol: 'insertOrderedList' }[command];
        if (!native) {
            if (['left', 'center', 'right', 'justify'].includes(command)) {
                align(state, command);
            }

            return;
        }

        restore(state);
        document.execCommand('styleWithCSS', false, false);
        // execCommand input olayı üretir; bildirim oradan gider.
        document.execCommand(native, false, null);
        report(state);
    }

    // ---- Tablo ----

    function cell(tag, content) {
        const element = document.createElement(tag);
        element.appendChild(content || document.createElement('br'));
        return element;
    }

    function tableElement(header, body) {
        const table = document.createElement('table');
        table.setAttribute('border', '1');
        table.setAttribute('cellpadding', '4');
        table.setAttribute('cellspacing', '0');
        table.setAttribute('width', '100%');
        const head = table.appendChild(document.createElement('thead')).appendChild(document.createElement('tr'));
        header.forEach(item => head.appendChild(item));
        const rows = table.appendChild(document.createElement('tbody'));
        body.forEach(cells => {
            const row = rows.appendChild(document.createElement('tr'));
            cells.forEach(item => row.appendChild(item));
        });
        return table;
    }

    function placeTable(state, table) {
        const range = restore(state);
        const start = range.startContainer;
        let anchor = null;
        // Tablo içindeyken yeni tablo en dıştaki tablonun ardına; paragraf, başlık ya da listedeyken o bloğun ardına gider.
        for (let node = start; node && node !== state.element; node = node.parentNode) {
            if (['table', 'p', 'h1', 'h2', 'h3', 'h4', 'ul', 'ol'].includes(tagOf(node))) {
                anchor = node;
                if (node.localName === 'table') {
                    for (let outer = node.parentElement; outer !== state.element; outer = outer.parentElement) {
                        anchor = outer.localName === 'table' ? outer : anchor;
                    }

                    break;
                }
            }
        }

        if (anchor) {
            const blank = anchor.localName === 'p' && anchor.textContent.trim() === '' && !anchor.querySelector('[data-mx-token]');
            anchor.after(table);
            if (blank) {
                anchor.remove();
            }
        }
        else {
            range.collapse(false);
            range.insertNode(table);
        }

        if (!table.nextSibling) {
            table.after(cell('p'));
        }

        caretInside(state, table.querySelector('th, td'));
    }

    function insertTable(state, rows, cols) {
        const count = Math.max(1, cols);
        const make = tag => Array.from({ length: count }, () => cell(tag));
        quietly(state, () => placeTable(state, tableElement(make('th'), Array.from({ length: Math.max(1, rows - 1) }, () => make('td')))));
    }

    function insertLineTable(state, columns) {
        const header = columns.map(column => cell('th', document.createTextNode(column.label)));
        const line = columns.map(column => cell('td', createChip(state, '{{' + column.key + '}}')));
        quietly(state, () => placeTable(state, tableElement(header, [line])));
    }

    function tableRow(state, action) {
        const range = restore(state);
        const row = closest(state, range.startContainer, 'tr');
        if (!row) {
            return;
        }

        const table = row.closest('table');
        quietly(state, () => {
            if (action === 'add') {
                const added = document.createElement('tr');
                const width = Array.from(row.cells).reduce((total, item) => total + item.colSpan, 0);
                for (let i = 0; i < Math.max(1, width); i++) {
                    added.appendChild(cell('td'));
                }

                if (row.parentElement.localName === 'thead') {
                    const body = table.tBodies[0] || table.appendChild(document.createElement('tbody'));
                    body.insertBefore(added, body.firstChild);
                }
                else {
                    row.after(added);
                }

                caretInside(state, added.cells[0]);
                return;
            }

            const index = row.rowIndex;
            const section = row.parentElement;
            row.remove();
            if (section !== table && section.children.length === 0) {
                section.remove();
            }

            if (table.rows.length === 0) {
                const paragraph = cell('p');
                table.replaceWith(paragraph);
                caretInside(state, paragraph);
            }
            else {
                caretInside(state, table.rows[Math.min(index, table.rows.length - 1)].cells[0] || table);
            }
        });
    }

    // ---- Alan, pano ----

    function insertField(state, key) {
        if (!editable(state)) {
            return false;
        }

        const saved = state.range && contains(state, state.range.startContainer) ? state.range : null;
        if (key.startsWith('satir.') && !(saved && closest(state, saved.startContainer, 'tr'))) {
            return false;
        }

        const range = restore(state);
        const inside = closest(state, range.startContainer, 'span[data-mx-token]');
        if (inside) {
            range.setStartAfter(inside);
            range.collapse(true);
        }

        const chip = createChip(state, '{{' + key + '}}');
        quietly(state, () => {
            range.deleteContents();
            range.insertNode(chip);
            range.setStartAfter(chip);
            range.collapse(true);
            select(state, range);
        });
        return true;
    }

    function plainText(node) {
        let text = '';
        node.childNodes.forEach(child => {
            if (child.nodeType === 3) {
                text += child.nodeValue;
                return;
            }

            const name = tagOf(child);
            text += name === 'br' ? '\n' : plainText(child);
            if (name === 'td' || name === 'th') {
                text += '\t';
            }
            else if (['p', 'div', 'li', 'tr', 'h1', 'h2', 'h3', 'h4'].includes(name)) {
                text += '\n';
            }
        });
        return text;
    }

    function escapeText(text) {
        const holder = document.implementation.createHTMLDocument('').createElement('div');
        holder.textContent = text;
        return holder.innerHTML;
    }

    function textToHtml(text) {
        const paragraphs = text.replace(/\r\n?/g, '\n').split(/\n{2,}/);
        const lines = paragraph => paragraph.split('\n').map(escapeText).join('<br>');
        return paragraphs.length === 1 ? lines(paragraphs[0]) : paragraphs.map(paragraph => '<p>' + lines(paragraph) + '</p>').join('');
    }

    function copy(state, event, cut) {
        const range = currentRange(state);
        if (!range || range.collapsed) {
            return;
        }

        event.preventDefault();
        const holder = document.implementation.createHTMLDocument('').createElement('div');
        rebuild(range.cloneContents(), holder, { chips: true });
        event.clipboardData.setData('text/plain', plainText(holder));
        event.clipboardData.setData('text/html', holder.innerHTML);
        if (cut && editable(state)) {
            document.execCommand('delete');
        }
    }

    function paste(state, event) {
        event.preventDefault();
        if (!editable(state) || !event.clipboardData) {
            return;
        }

        const html = event.clipboardData.getData('text/html');
        // serialize çıktısı izin listesinden geçmiştir; insertHTML yalnız onunla çağrılır.
        const clean = serialize(html ? parse(html) : parse(textToHtml(event.clipboardData.getData('text/plain'))));
        if (!clean) {
            return;
        }

        quietly(state, () => {
            document.execCommand('insertHTML', false, clean);
            const range = currentRange(state);
            const marker = document.createElement('span');
            if (range) {
                range.collapse(false);
                range.insertNode(marker);
            }

            chipify(state);
            if (marker.isConnected) {
                const next = document.createRange();
                next.setStartBefore(marker);
                next.collapse(true);
                marker.remove();
                select(state, next);
            }
        });
    }

    // ---- Kurulum ----

    function setFields(state, fields, checkRecordFields) {
        state.fields = new Map((fields || []).map(field => [field.key, field.label]));
        state.checkRecordFields = !!checkRecordFields;
        refreshChips(state);
    }

    function init(handle, element, dotNet, options) {
        dispose(handle);
        const abort = new AbortController();
        const state = {
            element: element, dotNet: dotNet, abort: abort, range: null, stamp: '', quiet: false,
            unknownTitle: options.unknownTitle || '', fields: new Map(), checkRecordFields: false
        };
        instances.set(handle, state);
        setFields(state, options.fields, options.checkRecordFields);
        load(state, options.html);
        document.execCommand('defaultParagraphSeparator', false, 'p');

        const on = (target, type, listener) => target.addEventListener(type, listener, { signal: abort.signal });
        on(element, 'input', () => { if (!state.quiet) { emit(state); } });
        on(element, 'focus', () => state.dotNet.invokeMethodAsync('OnFocus').catch(() => {}));
        on(document, 'selectionchange', () => {
            const range = currentRange(state);
            if (range) {
                state.range = range.cloneRange();
                report(state);
            }
        });
        on(element, 'keydown', event => {
            const command = (event.ctrlKey || event.metaKey) && !event.altKey && { b: 'bold', i: 'italic', u: 'underline' }[event.key.toLowerCase()];
            if (command) {
                event.preventDefault();
                if (editable(state)) {
                    exec(state, command);
                }
            }
        });
        // Düzenleyicide bağlantıya tıklamak sayfadan çıkarmaz.
        const stopLink = event => { if (event.target.closest && event.target.closest('a')) { event.preventDefault(); } };
        on(element, 'click', stopLink);
        on(element, 'auxclick', stopLink);
        // Sürükle-bırak kapalıdır: bırakılan içerik temizleyiciden geçmeden yüzeye giremez.
        on(element, 'dragstart', event => event.preventDefault());
        on(element, 'drop', event => event.preventDefault());
        on(element, 'beforeinput', event => { if (event.inputType === 'insertFromDrop') { event.preventDefault(); } });
        on(element, 'copy', event => copy(state, event, false));
        on(element, 'cut', event => copy(state, event, true));
        on(element, 'paste', event => paste(state, event));
    }

    function dispose(handle) {
        const state = instances.get(handle);
        if (state) {
            state.abort.abort();
            instances.delete(handle);
        }
    }

    // Örnek bulunamazsa (kapatılmışsa) çağrı yok sayılır; salt okunurda değiştiren komutlar çalışmaz.
    function withState(handle, action, changes) {
        const state = instances.get(handle);
        return state && (!changes || editable(state)) ? action(state) : undefined;
    }

    window.modulixDocumentEditor = {
        init: init,
        setHtml: (handle, html) => withState(handle, state => { load(state, html); }),
        getHtml: handle => withState(handle, state => serialize(state.element)) || '',
        setFields: (handle, fields, checkRecordFields) => withState(handle, state => setFields(state, fields, checkRecordFields)),
        insertField: (handle, key) => withState(handle, state => insertField(state, key)) === true,
        exec: (handle, command) => withState(handle, state => exec(state, command), true),
        insertTable: (handle, rows, cols) => withState(handle, state => insertTable(state, rows, cols), true),
        insertLineTable: (handle, columns) => withState(handle, state => insertLineTable(state, columns), true),
        tableRow: (handle, action) => withState(handle, state => tableRow(state, action), true),
        dispose: dispose
    };
})();
