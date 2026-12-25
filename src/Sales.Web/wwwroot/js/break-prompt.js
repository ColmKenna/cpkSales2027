// Shows the prompt for the next quantity break while the rep types a quantity. Without this script the popover has
// the prompt for the quantity that it opened with. The server works out every prompt; this only picks one.
(() => {
    const box = document.getElementById("break-prompts");
    const input = document.getElementById(box.dataset.quantity);
    const prompts = [...box.children];

    // Whole thousandths, the smallest amount that can be ordered, because fractions such as 0.1 are not exact.
    const thousandths = text => Math.round(Number(text) * 1000);
    const minimum = thousandths(box.dataset.minimum);
    const step = thousandths(box.dataset.step);

    function update() {
        // The same quantities that the server accepts, so that a typing mistake never gets a prompt.
        const text = input.value.trim();
        const quantity = /^(\d+(\.\d{0,3}0*)?|\.\d{1,3}0*)$/.test(text) ? thousandths(text) : NaN;
        const fits = quantity >= minimum && (quantity - minimum) % step === 0;
        for (const prompt of prompts) {
            const { from, below, target, one, many } = prompt.dataset;
            const isShown = fits && quantity >= Number(from) * 1000 && quantity < thousandths(below);
            if (isShown) {
                const more = thousandths(target) - quantity;
                const amount = `${more / 1000}${more === 1000 ? one : many}`;
                const place = prompt.querySelector("span");
                if (place.textContent !== amount)
                    place.textContent = amount;
            }
            prompt.hidden = !isShown;
        }
    }

    input.addEventListener("input", update);

    // Going back to the page brings back what was typed, after this script has run.
    window.addEventListener("pageshow", update);
})();
