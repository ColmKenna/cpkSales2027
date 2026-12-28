// Highlights the selected Location in place lets visits be dragged onto days, and zooms the map. Without this
// script a selection loads the page again, a day is chosen on a form, and the map shows everything at once.
(() => {
    const planner = document.getElementById("planner");

    // The same stop can appear on multiple days. Link each control to its own form.
    for (const [index, link] of planner.querySelectorAll("a[data-location]:not(.pin)").entries()) {
        const panel = link.parentElement.querySelector(":scope > .visit-day");
        if (!panel)
            continue;
        panel.id = "visit-panel-" + index;
        link.setAttribute("aria-controls", panel.id);
        link.setAttribute("aria-expanded", String(link.hasAttribute("aria-current")));
    }

    function select(id) {
        for (const element of planner.querySelectorAll("[data-location]")) {
            if (element.hasAttribute("aria-controls"))
                element.setAttribute("aria-expanded", String(element.dataset.location === id));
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
        const panel = document.getElementById(link.getAttribute("aria-controls"));
        if (panel) {
            const name = link.getAttribute("aria-label") || link.textContent.trim();
            document.getElementById("planner-selection").textContent = "Showing details for " + name;
            if (link.classList.contains("pin") && event.detail === 0)
                panel.focus();
        }

        // Side by side, the other half shows the Location too. On a phone this would jump away from what was tapped.
        if (matchMedia("(min-width: 46.01rem)").matches)
            for (const section of planner.children)
                if (!section.contains(link))
                    section.querySelector("a[data-location][aria-current]")?.scrollIntoView({ block: "nearest" });
    });

    // A visit has the id of its stop, and the day that it is moved from unless it needs one.
    const form = document.getElementById("dropped-visit");
    const unscheduled = document.getElementById("unscheduled");
    let dragged = null;
    let target = null;

    // The day beneath the pointer, or the unscheduled visits, unless the visit is there already. Days that have passed and
    // days off have an empty date.
    function findTarget(event) {
        const place = event.target.closest?.('[data-day]:not([data-day=""]), #unscheduled');
        return dragged && place && (place.dataset.day ?? "") !== (dragged.dataset.from ?? "") ? place : null;
    }

    function mark(place) {
        target?.classList.remove("drop-target");
        target = place;
        target?.classList.add("drop-target");
    }

    document.getElementById("drag-help").hidden = !matchMedia("(any-pointer: fine)").matches;
    for (const visit of planner.querySelectorAll("[data-visit]"))
        visit.draggable = true;
    planner.addEventListener("dragstart", event => {
        dragged = event.target.closest?.("[data-visit]");
        if (dragged) {
            event.dataTransfer.effectAllowed = "move";
            event.dataTransfer.setData("text/plain", "");
        }
    });
    planner.addEventListener("dragover", event => {
        mark(findTarget(event));
        if (target)
            event.preventDefault();
    });
    planner.addEventListener("dragleave", event => {
        if (!planner.contains(event.relatedTarget))
            mark(null);
    });
    planner.addEventListener("dragend", () => {
        mark(null);
        dragged = null;
    });
    planner.addEventListener("drop", event => {
        const place = findTarget(event);
        if (!place)
            return;

        event.preventDefault();
        form.elements.stop.value = dragged.dataset.visit;
        form.elements.from.value = dragged.dataset.from ?? "";
        form.elements.day.value = place.dataset.day ?? "";
        if (place === unscheduled)
            form.action = form.dataset.unschedule;
        form.requestSubmit();
    });

    // The page loads again when a day is saved. It should then look the way that the rep left it.
    const frame = document.getElementById("map");
    const towns = planner.querySelector(".towns");
    const viewKey = "planner-view";
    let zoom = 1;
    let setZoom = () => { };
    document.addEventListener("submit", () => sessionStorage.setItem(viewKey, JSON.stringify({
        page: scrollY, towns: towns?.scrollTop, zoom, left: frame?.scrollLeft, top: frame?.scrollTop
    })));

    function restoreView() {
        const view = JSON.parse(sessionStorage.getItem(viewKey));
        sessionStorage.removeItem(viewKey);
        if (!view || !document.getElementById("planner-saved"))
            return;

        towns?.scrollTo(0, view.towns ?? 0);
        setZoom(view.zoom);
        frame?.scrollTo(view.left ?? 0, view.top ?? 0);

        // The offer to move more visits is at the top.
        if (!document.getElementById("town-move"))
            scrollTo(0, view.page);
    }

    if (!frame) {
        restoreView();
        return;
    }

    const maxZoom = 32;
    const buttons = document.getElementById("map-zoom");
    const map = frame.firstElementChild;
    setZoom = value => {
        zoom = value;
        map.style.width = `${zoom * 100}%`;
        for (const button of buttons.children)
            button.ariaDisabled = String(Number(button.dataset.zoom) > 1 ? zoom >= maxZoom : zoom <= 1);
    };
    buttons.hidden = false;
    restoreView();
    buttons.addEventListener("click", event => {
        const button = event.target.closest("[data-zoom]");
        if (!button || button.ariaDisabled === "true")
            return;

        // Zooms on the selected pin, or else on the middle of what is in view.
        const pin = map.querySelector("[aria-current]");
        const x = pin ? pin.offsetLeft / map.offsetWidth : (frame.scrollLeft + frame.clientWidth / 2) / map.offsetWidth;
        const y = pin ? pin.offsetTop / map.offsetHeight : (frame.scrollTop + frame.clientHeight / 2) / map.offsetHeight;
        setZoom(zoom * Number(button.dataset.zoom));
        frame.scrollTo(x * map.offsetWidth - frame.clientWidth / 2, y * map.offsetHeight - frame.clientHeight / 2);
    });
})();
