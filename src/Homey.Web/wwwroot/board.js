// Drag to re-rank. Everything works without this file (the arrow buttons post the form); this only adds the drag handle.
// Pointer events, so it works with a finger and with a mouse. The new order is sent by submitting the same form.
(function () {
    'use strict';
    document.documentElement.classList.add('js');

    var list = document.getElementById('ranking');
    if (!list) return;
    var form = list.closest('form');
    var dragging = null;
    var before = '';

    function order() {
        return Array.prototype.map.call(list.children, function (li) { return li.getAttribute('data-id'); }).join(',');
    }

    function renumber() {
        Array.prototype.forEach.call(list.children, function (li, i) {
            var n = li.querySelector('.n');
            if (n) n.textContent = '#' + (i + 1);
            li.classList.toggle('ranked-top', i < 5);
        });
    }

    list.addEventListener('pointerdown', function (e) {
        var grip = e.target.closest('.grip');
        if (!grip) return;
        dragging = grip.closest('li');
        before = order();
        dragging.classList.add('dragging');
        try { grip.setPointerCapture(e.pointerId); } catch (err) { /* keeps working without capture */ }
        e.preventDefault();
    });

    list.addEventListener('pointermove', function (e) {
        if (!dragging) return;
        var others = Array.prototype.filter.call(list.children, function (li) { return li !== dragging; });
        var next = others.find(function (li) {
            var box = li.getBoundingClientRect();
            return e.clientY < box.top + box.height / 2;
        });
        if (next) list.insertBefore(dragging, next); else list.appendChild(dragging);
    });

    function finish() {
        if (!dragging) return;
        dragging.classList.remove('dragging');
        dragging = null;
        renumber();
        if (order() === before) return;           // dropped where it started: nothing to save
        var op = document.createElement('input');
        op.type = 'hidden';
        op.name = 'op';
        op.value = 'reorder';
        form.appendChild(op);
        form.submit();
    }

    list.addEventListener('pointerup', finish);
    list.addEventListener('pointercancel', finish);
})();
