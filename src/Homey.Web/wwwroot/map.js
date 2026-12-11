// The map of homes. The page lists every home below the map, so everything works without this file; this only draws the map.
// Leaflet is served by this site (lib/leaflet), and the tiles come through /tiles, so the browser talks to nobody else.
(function () {
    'use strict';
    if (!window.L) return;
    var holder = document.getElementById('map');
    var dataEl = document.getElementById('map-data');
    if (!holder || !dataEl) return;

    var data;
    try { data = JSON.parse(dataEl.textContent); } catch (e) { return; }
    var pins = data.pins || [];

    var map = L.map(holder, { scrollWheelZoom: true });
    var tiles = L.tileLayer('/tiles/{z}/{x}/{y}.png', {
        maxZoom: 18,
        attribution: '&copy; OpenStreetMap contributors'
    }).addTo(map);

    // A home with a OneHome page opens that (in a new tab, through /onehome, which adds the key on the server); one without opens its page here.
    function homeUrl(p) { return (p.oneHome ? '/onehome/' : '/home/') + encodeURIComponent(p.id); }

    var markers = {};
    var points = [];
    pins.forEach(function (p) {
        // Every pin is a round badge with its number, built as an element so it is only ever text. On the map page it is coloured by
        // the home's stage (the classes s-<stage> in app.css, the same ones the legend uses); on the tour-day sheet it keeps the brand colour.
        var badge = document.createElement('span');
        badge.className = 'stop-badge' + (!data.route && /^[a-z_]+$/.test(p.stage || '') ? ' s-' + p.stage : '');
        badge.textContent = p.n ? String(p.n) : '';
        var size = String(p.n || '').length > 2 ? 36 : 30;
        var marker = L.marker([p.lat, p.lon], { icon: L.divIcon({ className: 'stop-pin', html: badge, iconSize: [size, 30], iconAnchor: [size / 2, 15] }) }).addTo(map);

        // The popup is built from text nodes, never from HTML, so a home's name can never be taken for markup.
        var box = document.createElement('div');
        // The home's photo (kept by Homey, served by /photo) when there is one. The size is fixed up front so the popup does not jump when it loads.
        if (p.hasPhoto) {
            var photoLink = document.createElement('a');
            photoLink.href = homeUrl(p);
            if (p.oneHome) { photoLink.target = '_blank'; photoLink.rel = 'noopener noreferrer'; }
            var photo = document.createElement('img');
            photo.className = 'popup-photo';
            photo.src = '/photo/' + encodeURIComponent(p.id);
            photo.alt = '';
            photo.width = 180;
            photo.height = 135;
            photoLink.appendChild(photo);
            box.appendChild(photoLink);
        }
        var title = document.createElement('strong');
        title.textContent = p.nickname || p.name;      // the nickname leads when there is one; without it the name is the address
        box.appendChild(title);
        [p.nickname ? p.address : null, p.price + (p.stageLabel ? ' · ' + p.stageLabel : '')].forEach(function (line) {
            if (!line) return;
            var row = document.createElement('div');
            row.textContent = line;
            box.appendChild(row);
        });
        var link = document.createElement('a');
        link.href = homeUrl(p);
        link.textContent = p.oneHome ? 'Open in OneHome' : 'Open this home';
        if (p.oneHome) { link.target = '_blank'; link.rel = 'noopener noreferrer'; }
        var wrap = document.createElement('div');
        wrap.appendChild(link);
        box.appendChild(wrap);
        marker.bindPopup(box);

        markers[p.id] = marker;
        points.push([p.lat, p.lon]);
    });

    // The tour-day sheet joins its stops in order with a dashed straight line (not a road route).
    if (data.route && pins.length > 1) {
        var ordered = pins.slice().sort(function (a, b) { return a.n - b.n; }).map(function (p) { return [p.lat, p.lon]; });
        L.polyline(ordered, { color: '#2d4f7c', weight: 3, dashArray: '6 8', opacity: 0.8 }).addTo(map);
    }

    // Printing. The page prints the table on top and the map below it, so the map is fitted to the very homes in the table (every pin), at the size it
    // will have on paper, before the browser takes its picture. "Print this page" does that and waits for the map pictures; Ctrl+P does it too, but
    // the browser may not wait for the pictures. Afterwards the map goes back to where you had it.
    var page = holder.closest('.map-page');
    var saved = null;
    var normalSnap = map.options.zoomSnap;
    function fitEveryHome() {
        // For paper the zoom may be a fraction, so the homes fill the map instead of leaving up to half of it empty at the whole-number zoom below.
        map.options.zoomSnap = 0.1;
        if (points.length > 0) map.fitBounds(L.latLngBounds(points), { padding: [18, 18], maxZoom: 16, animate: false });
    }
    function prepareForPrint() {
        if (saved) return;
        saved = { center: map.getCenter(), zoom: map.getZoom() };
        if (page) page.classList.add('print-prep');
        map.invalidateSize(false);
        fitEveryHome();
    }
    function restoreAfterPrint() {
        if (!saved) return;
        if (page) page.classList.remove('print-prep');
        map.options.zoomSnap = normalSnap;
        map.invalidateSize(false);
        map.setView(saved.center, saved.zoom, { animate: false });
        saved = null;
    }
    window.addEventListener('beforeprint', prepareForPrint);
    window.addEventListener('afterprint', restoreAfterPrint);
    var printButton = document.getElementById('print-map');
    if (printButton) {
        printButton.hidden = false;
        printButton.addEventListener('click', function () {
            prepareForPrint();
            var printed = false;
            function go() { if (printed) return; printed = true; window.print(); }
            if (tiles.isLoading && tiles.isLoading()) tiles.once('load', go); else setTimeout(go, 400);
            setTimeout(go, 5000);
        });
    }
    holder._homeyMap = map;     // for tests and for looking at the map in the browser's tools

    if (data.focus && markers[data.focus]) {
        var m = markers[data.focus];
        map.setView(m.getLatLng(), 16);
        m.openPopup();
    } else if (points.length > 0) {
        map.fitBounds(L.latLngBounds(points), { padding: [30, 30], maxZoom: 15 });
    } else {
        map.setView([36.17, -115.14], 10);   // no homes with a location yet: show the Las Vegas area
    }
})();
