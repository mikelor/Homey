// Remembers the sort chosen on the homes list. The page works without this file (the Sort button applies the choice); this only submits on a
// change and, when you open the list with no sort in the address, brings back the last one you chose.
(function () {
    'use strict';
    var KEY = 'homey.sort';
    var form = document.getElementById('sort-form');
    var select = document.getElementById('sort-by');
    if (!form || !select) return;
    var storage;
    try { storage = window.localStorage; } catch (e) { storage = null; }

    var url = new URL(window.location.href);
    if (storage) {
        if (!url.searchParams.has('by')) {
            var saved = storage.getItem(KEY);
            var known = Array.prototype.some.call(select.options, function (o) { return o.value === saved; });
            if (saved && known) { url.searchParams.set('by', saved); window.location.replace(url.toString()); return; }
        } else {
            storage.setItem(KEY, url.searchParams.get('by') || '');
        }
    }
    var button = form.querySelector('button');
    if (button) button.hidden = true;
    select.addEventListener('change', function () { form.submit(); });
})();
