// "Select several" on the homes list. The page works without this file (tick boxes, press a button); this only adds Select all and a count.
(function () {
    'use strict';
    var boxes = function () { return Array.prototype.slice.call(document.querySelectorAll('input[type=checkbox][name=id][form=bulk]')); };
    var all = document.getElementById('select-all');
    var count = document.getElementById('selected-count');
    if (!all || !count || boxes().length === 0) return;

    var idle = count.textContent;
    function update() {
        var n = boxes().filter(function (b) { return b.checked; }).length;
        count.textContent = n === 0 ? idle : n + (n === 1 ? ' home selected' : ' homes selected');
        all.textContent = n === boxes().length ? 'Clear all' : 'Select all';
    }
    all.hidden = false;

    // "Show selected on map": opens the map with just the ticked homes (the page works without this; the map needs scripts anyway).
    var mapButton = document.getElementById('show-on-map');
    if (mapButton) {
        mapButton.hidden = false;
        mapButton.addEventListener('click', function () {
            var ids = boxes().filter(function (b) { return b.checked; }).map(function (b) { return b.value; });
            if (ids.length === 0) { count.textContent = 'Tick at least one home first.'; return; }
            window.location.href = mapButton.getAttribute('data-map') + '&ids=' + ids.join(',');
        });
    }
    all.addEventListener('click', function () {
        var everyone = boxes().every(function (b) { return b.checked; });
        boxes().forEach(function (b) { b.checked = !everyone; });
        update();
    });
    document.addEventListener('change', function (e) {
        if (e.target && e.target.name === 'id') update();
    });
})();
