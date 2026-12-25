// Shows or clears the low-stock hint while the rep types a count. Without this script the hint is still right
// whenever the page is shown again. It never ticks Low.
(() => {
    const hints = [...document.querySelectorAll(".low-hint")];

    function update(hint) {
        const count = document.getElementById(hint.dataset.count).value.trim();

        // The same counts that the server accepts, so that a typing mistake never looks like low stock.
        const isCount = hint.dataset.whole === "true"
            ? /^\d+(\.0*)?$/.test(count)
            : /^(\d+(\.\d{0,3}0*)?|\.\d{1,3}0*)$/.test(count);
        const text = isCount && Number(count) <= Number(hint.dataset.level) ? hint.dataset.text : "";
        if (hint.textContent !== text)
            hint.textContent = text;
    }

    document.querySelector(".call-form").addEventListener("input", event => {
        const hint = hints.find(h => h.dataset.count === event.target.id);
        if (hint)
            update(hint);
    });

    // Going back to the page brings back what was typed, after this script has run.
    window.addEventListener("pageshow", () => hints.forEach(update));
})();
