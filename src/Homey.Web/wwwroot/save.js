// "Save as HTML": asks for the file in the background so the button can say it is working (a big listing takes a minute),
// then hands the file to the browser as a download. Without JavaScript the form still downloads the file. A refusal comes back as
// the home page with the reason, and is shown by going there. "Pictures only" is a checkbox in the same form.
(function () {
  var form = document.querySelector('form[data-saving]');
  if (!form || !window.fetch || !window.URL || !URL.createObjectURL) return;
  var button = form.querySelector('button');
  var working = false;
  form.addEventListener('submit', function (e) {
    e.preventDefault();
    if (working) return;
    working = true;
    var url = form.action + (form.querySelector('input[name=photos]:checked') ? '?photos=only' : '');
    var label = button.textContent;
    button.textContent = 'Preparing the page… this can take a minute';
    button.disabled = true;
    form.setAttribute('aria-busy', 'true');
    function done() { working = false; button.textContent = label; button.disabled = false; form.removeAttribute('aria-busy'); }
    fetch(url, { credentials: 'same-origin' }).then(function (res) {
      var disposition = res.headers.get('Content-Disposition') || '';
      if (!res.ok || disposition.toLowerCase().indexOf('attachment') < 0) { window.location.href = res.redirected ? res.url : url; return null; }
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
    }).catch(function () { done(); window.location.href = url; });
  });
})();
