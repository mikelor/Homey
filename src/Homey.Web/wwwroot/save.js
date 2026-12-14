// "Save as HTML": asks for the file in the background so the button can say it is working (a big listing takes a minute),
// then hands the file to the browser as a download. Without JavaScript the link still downloads the file. A refusal comes back as
// the home page with the reason, and is shown by going there.
(function () {
  var link = document.querySelector('a[data-saving]');
  if (!link || !window.fetch || !window.URL || !URL.createObjectURL) return;
  var working = false;
  link.addEventListener('click', function (e) {
    e.preventDefault();
    if (working) return;
    working = true;
    var label = link.textContent;
    link.textContent = 'Preparing the page… this can take a minute';
    link.setAttribute('aria-busy', 'true');
    function done() { working = false; link.textContent = label; link.removeAttribute('aria-busy'); }
    fetch(link.href, { credentials: 'same-origin' }).then(function (res) {
      var disposition = res.headers.get('Content-Disposition') || '';
      if (!res.ok || disposition.toLowerCase().indexOf('attachment') < 0) { window.location.href = res.redirected ? res.url : link.href; return null; }
      var match = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition);
      return res.blob().then(function (blob) {
        var a = document.createElement('a');
        a.href = URL.createObjectURL(blob);
        a.download = match ? decodeURIComponent(match[1]) : 'home.html';
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(function () { URL.revokeObjectURL(a.href); }, 10000);
        done();
      });
    }).catch(function () { done(); window.location.href = link.href; });
  });
})();
