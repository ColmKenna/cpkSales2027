// The app zooms the planner's map by making it wider than its frame. This scrolls the frame, so that the chosen pin stays in the middle
// of it, or else what was there before.
(() => {
    const middles = new WeakMap();

    // A scroll event does not bubble, so this takes it on its way down.
    document.addEventListener("scroll", event => {
        const frame = event.target;
        if (frame instanceof Element && frame.matches(".map-frame"))
            middles.set(frame, {
                x: (frame.scrollLeft + frame.clientWidth / 2) / frame.scrollWidth,
                y: (frame.scrollTop + frame.clientHeight / 2) / frame.scrollHeight
            });
    }, true);

    new MutationObserver(changes => {
        const map = changes.map(change => change.target).find(element => element.matches(".map"));
        if (!map)
            return;

        const frame = map.parentElement;
        const pin = map.querySelector("[aria-current]");
        const middle = pin
            ? { x: pin.offsetLeft / map.offsetWidth, y: pin.offsetTop / map.offsetHeight }
            : middles.get(frame) ?? { x: .5, y: .5 };
        frame.scrollTo(
            middle.x * map.offsetWidth - frame.clientWidth / 2, middle.y * map.offsetHeight - frame.clientHeight / 2);
    }).observe(document.body, { attributes: true, attributeFilter: ["style"], subtree: true });
})();
