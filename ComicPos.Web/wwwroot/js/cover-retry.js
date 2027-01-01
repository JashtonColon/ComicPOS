// A cover that fails to load once gets more chances (2027-01-01: Space Usagi and
// Project Perseus said "No cover" on the Dashboard, yet their series page had the
// picture). Each <img>'s own onerror swaps in no-cover.svg for good, so one miss -
// say, while the Sunday scan is moving that file - stuck until a page reload. This
// asks again in the background and puts the real cover in when it answers.
// One listener for every page. Capture (true): image errors don't bubble.
// Loaded in App.razor's <head>, not with site.js at the bottom: a cover can
// already have failed by the time site.js runs.
(function () {
    const PLACEHOLDER = '/img/no-cover.svg';
    const DELAYS = [2000, 5000, 15000, 60000];
    document.addEventListener('error', function (e) {
        const img = e.target;
        if (!(img instanceof HTMLImageElement) || img.closest('.zoom-overlay')) return; // the zoom has its own fallback
        const url = img.getAttribute('src') || '';
        if (!url.startsWith('/api/cover-image/')) return;
        img.classList.add('is-placeholder');
        img.src = PLACEHOLDER;
        let tries = 0;
        const again = () => setTimeout(() => {
            // Page closed, or Blazor reused this <img> for another book: leave it alone.
            const stillOurs = () => img.isConnected && img.getAttribute('src') === PLACEHOLDER;
            if (!stillOurs()) return;
            const retryUrl = url + (url.includes('?') ? '&' : '?') + 'retry=' + (tries + 1);
            const test = new Image();
            test.onload = () => { if (stillOurs()) img.src = retryUrl; };
            test.onerror = () => { if (++tries < DELAYS.length) again(); };
            test.src = retryUrl;
        }, DELAYS[tries]);
        again();
    }, true);
    // A real cover arrived (a retry, or Blazor reusing this <img>): drop the placeholder look.
    document.addEventListener('load', function (e) {
        const img = e.target;
        if (img instanceof HTMLImageElement && (img.getAttribute('src') || '').startsWith('/api/cover-image/'))
            img.classList.remove('is-placeholder');
    }, true);
})();
