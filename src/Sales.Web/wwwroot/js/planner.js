// Highlights the selected Location in place and zooms the map. Without this script a selection loads the page again,
// and the map shows everything at once.
(() => {
    const planner = document.getElementById("planner");

    function select(id) {
        for (const element of planner.querySelectorAll("[data-location]")) {
            if (element.dataset.location === id)
                element.setAttribute("aria-current", "true");
            else
                element.removeAttribute("aria-current");
        }

        // The other week, the other view and reloading the page keep the selection.
        for (const link of document.querySelectorAll("[data-keeps-selection]")) {
            const target = new URL(link.href);
            target.searchParams.set("selected", id);
            link.href = target;
        }
        const here = new URL(location.href);
        here.searchParams.set("selected", id);
        history.replaceState(null, "", here);
    }

    planner.addEventListener("click", event => {
        const link = event.target.closest("a[data-location]");
        if (!link || event.button || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey)
            return;

        event.preventDefault();
        select(link.dataset.location);

        // Side by side, the other half shows the Location too. On a phone this would jump away from what was tapped.
        if (matchMedia("(min-width: 46.01rem)").matches)
            for (const section of planner.children)
                if (!section.contains(link))
                    section.querySelector("a[data-location][aria-current]")?.scrollIntoView({ block: "nearest" });
    });

    const frame = document.getElementById("map");
    if (!frame)
        return;

    const maxZoom = 32;
    const buttons = document.getElementById("map-zoom");
    const map = frame.firstElementChild;
    let zoom = 1;
    buttons.hidden = false;
    buttons.addEventListener("click", event => {
        const button = event.target.closest("[data-zoom]");
        if (!button)
            return;

        // Zooms on the selected pin, or else on the middle of what is in view.
        const pin = map.querySelector("[aria-current]");
        const x = pin ? pin.offsetLeft / map.offsetWidth : (frame.scrollLeft + frame.clientWidth / 2) / map.offsetWidth;
        const y = pin ? pin.offsetTop / map.offsetHeight : (frame.scrollTop + frame.clientHeight / 2) / map.offsetHeight;
        zoom *= Number(button.dataset.zoom);
        map.style.width = `${zoom * 100}%`;
        frame.scrollTo(x * map.offsetWidth - frame.clientWidth / 2, y * map.offsetHeight - frame.clientHeight / 2);
        for (const other of buttons.children)
            other.disabled = Number(other.dataset.zoom) > 1 ? zoom >= maxZoom : zoom <= 1;
    });
})();
