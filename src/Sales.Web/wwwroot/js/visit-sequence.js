// Lets today's visits be dragged into another place. Without this script Move up and Move down do the same.
(() => {
    const visits = [...document.querySelectorAll("#visit-sequence [data-visit]")];
    const form = document.getElementById("dropped-visit");
    let dragged = null;
    let target = null;

    // The visit beneath the pointer, and whether the dragged one goes before or after it. Null where it is already.
    function findTarget(event) {
        const visit = event.target.closest?.("[data-visit]");
        if (!dragged || !visit || visit === dragged)
            return null;

        const box = visit.getBoundingClientRect();
        const isBefore = event.clientY < box.top + box.height / 2;
        const from = visits.indexOf(dragged);
        return visits.indexOf(visit) === (isBefore ? from + 1 : from - 1) ? null : { visit, isBefore };
    }

    function mark(place) {
        target?.visit.classList.remove("drop-before", "drop-after");
        target = place;
        target?.visit.classList.add(target.isBefore ? "drop-before" : "drop-after");
    }

    document.getElementById("drag-help").hidden = !matchMedia("(any-pointer: fine)").matches;
    const sequence = document.getElementById("visit-sequence");
    sequence.addEventListener("dragstart", event => {
        dragged = event.target.closest?.('[draggable="true"][data-visit]');
        if (dragged) {
            event.dataTransfer.effectAllowed = "move";
            event.dataTransfer.setData("text/plain", "");
        }
    });
    sequence.addEventListener("dragover", event => {
        mark(findTarget(event));
        if (target)
            event.preventDefault();
    });
    sequence.addEventListener("dragleave", event => {
        if (!sequence.contains(event.relatedTarget))
            mark(null);
    });
    sequence.addEventListener("dragend", () => {
        mark(null);
        dragged = null;
    });
    sequence.addEventListener("drop", event => {
        const place = findTarget(event);
        if (!place)
            return;

        event.preventDefault();
        const before = place.isBefore ? place.visit : visits[visits.indexOf(place.visit) + 1];
        form.elements.locationId.value = dragged.dataset.visit;
        form.elements.beforeId.value = before?.dataset.visit ?? "";
        form.requestSubmit();
    });
})();
