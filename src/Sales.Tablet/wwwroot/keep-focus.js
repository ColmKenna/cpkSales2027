// A button that goes away when it is pressed, such as Add, takes the focus with it. A keyboard or screen reader then starts again
// at the top of the page. This puts the focus on what is left of the same list item, or on the heading above it instead. A page that
// has a better place moves the focus there itself, after this.
(() => {
    let path = [];

    document.addEventListener("focusin", event => {
        path = [];
        for (let node = event.target; node; node = node.parentElement)
            path.push(node);
    });

    new MutationObserver(() => {
        if (path.length === 0 || path[0].isConnected || document.activeElement !== document.body)
            return;

        const nearest = path.find(node => node.isConnected);
        const target = nearest.closest("li")
            ?? nearest.closest("section")?.querySelector("h2")
            ?? document.querySelector("h1");
        if (!target)
            return;

        target.tabIndex = -1;
        target.focus({ preventScroll: true });
    }).observe(document.body, { childList: true, subtree: true });
})();
