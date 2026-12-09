// "Print this page" on the tour-day sheet. The page prints fine from the browser's own print command without this file; this only adds the button.
(function () {
    'use strict';
    var button = document.getElementById('print-sheet');
    if (!button) return;
    button.hidden = false;
    button.addEventListener('click', function () { window.print(); });
})();
