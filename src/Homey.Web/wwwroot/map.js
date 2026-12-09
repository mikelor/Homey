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

    // Same colours as the legend in app.css (.swatch.s-...).
    var colours = {
        new_candidate: '#6b7785', needs_review: '#d98a00', want_to_tour: '#1f6feb', toured_candidate: '#1a7f4b',
        want_to_offer: '#7b3fc4', offered: '#7b3fc4', under_contract: '#7b3fc4', closed: '#7b3fc4',
        passed: '#9aa5b1', toured_discarded: '#9aa5b1', lost: '#9aa5b1'
    };

    var map = L.map(holder, { scrollWheelZoom: true });
    L.tileLayer('/tiles/{z}/{x}/{y}.png', {
        maxZoom: 18,
        attribution: '&copy; OpenStreetMap contributors'
    }).addTo(map);

    var markers = {};
    var points = [];
    pins.forEach(function (p) {
        var colour = colours[p.stage] || '#6b7785';
        var marker = L.circleMarker([p.lat, p.lon], { radius: 9, weight: 2, color: '#ffffff', fillColor: colour, fillOpacity: 0.95 }).addTo(map);

        // The popup is built from text nodes, never from HTML, so a home's name can never be taken for markup.
        var box = document.createElement('div');
        var title = document.createElement('strong');
        title.textContent = p.name;
        box.appendChild(title);
        [p.address, p.price + (p.stageLabel ? ' · ' + p.stageLabel : '')].forEach(function (line) {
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
