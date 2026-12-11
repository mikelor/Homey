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
    L.tileLayer('/tiles/{z}/{x}/{y}.png', {
        maxZoom: 18,
        attribution: '&copy; OpenStreetMap contributors'
    }).addTo(map);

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
            photoLink.href = '/home/' + encodeURIComponent(p.id);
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
        link.href = '/home/' + encodeURIComponent(p.id);
        link.textContent = 'Open this home';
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

    // Printing: the map is laid out again at the size the page gives it, and shows every pin again afterwards.
    window.addEventListener('beforeprint', function () {
        map.invalidateSize(false);
        if (points.length > 0 && !data.focus) map.fitBounds(L.latLngBounds(points), { padding: [20, 20], maxZoom: 15, animate: false });
    });
    window.addEventListener('afterprint', function () { map.invalidateSize(false); });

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
