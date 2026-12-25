// Shows the price, and the prompt for the next quantity break, while the rep types a quantity. Without this script the
// popover has those for the quantity that it opened with. The server works out every one; this only picks among them.
(() => {
    const input = document.querySelector("#popover input[data-minimum]");
    const prices = [...document.querySelectorAll("#quantity-prices > *")];
    const prompts = [...document.querySelectorAll("#break-prompts > *")];

    // Whole thousandths, the smallest amount that can be ordered, because fractions such as 0.1 are not exact.
    const thousandths = text => Math.round(Number(text) * 1000);
    const minimum = thousandths(input.dataset.minimum);
    const step = thousandths(input.dataset.step);

    function update() {
        // The same quantities that the server accepts, so that a typing mistake never gets a prompt or another price.
        const text = input.value.trim();
        const quantity = /^(\d+(\.\d{0,3}0*)?|\.\d{1,3}0*)$/.test(text) ? thousandths(text) : NaN;
        const fits = quantity >= minimum && (quantity - minimum) % step === 0;

        // Without such a quantity, the price is for the least that can be ordered.
        const priced = fits ? quantity : minimum;
        const current = prices.findLast(price => thousandths(price.dataset.from) <= priced);
        for (const price of prices)
            price.hidden = price !== current;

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
