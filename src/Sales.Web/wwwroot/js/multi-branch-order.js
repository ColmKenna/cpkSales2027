// Keeps the summary and the empty boxes up to date while the rep types quantities for the branches. Without this script
// the summary is there once the quantities are saved. QuantitySummary in MultiBranchModels.cs says the same in the same words.
(() => {
    const form = document.querySelector(".branch-quantities");
    const all = document.getElementById("all-quantity");
    const boxes = [...form.querySelectorAll(".branch-quantity")];
    const summary = document.getElementById("branch-summary");
    const { one, many } = form.dataset;

    // Whole thousandths, the smallest amount that can be ordered, because fractions such as 0.1 are not exact.
    const thousandths = text => Math.round(Number(text) * 1000);
    const minimum = thousandths(form.dataset.minimum);
    const step = thousandths(form.dataset.step);
    const maximum = thousandths(form.dataset.maximum);
    const count = branches => branches === 1 ? "1 branch" : `${branches} branches`;

    // The same quantities that the server accepts, and NaN for any other.
    function read(box, whenEmpty) {
        const text = box.value.trim();
        if (text === "")
            return whenEmpty;
        const quantity = /^(\d+(\.\d{0,3}0*)?|\.\d{1,3}0*)$/.test(text) ? thousandths(text) : NaN;
        const fits = quantity === 0 || quantity >= minimum && quantity <= maximum && (quantity - minimum) % step === 0;
        return fits ? quantity : NaN;
    }

    function describe() {
        const forAll = read(all, 0);
        const quantities = boxes.map(box => read(box, forAll));
        if (Number.isNaN(forAll) || quantities.some(Number.isNaN) || quantities.every(quantity => quantity === 0))
            return `For ${count(boxes.length)}`;

        const same = quantities.filter(quantity => quantity === forAll).length;
        const others = quantities.length - same;
        if (forAll === 0)
            return `Only for ${count(others)}`;
        if (same === 0)
            return `${count(others)}, ${others === 1 ? "adjusted" : "all adjusted"}`;
        const shared = `${forAll / 1000}${forAll === 1000 ? one : many} × ${count(same)}`;
        return others === 0 ? shared : `${shared}, ${others} adjusted`;
    }

    function update() {
        for (const box of boxes)
            box.placeholder = all.value.trim() || "Same";
        const text = describe();
        if (summary.textContent !== text)
            summary.textContent = text;
    }

    form.addEventListener("input", update);

    // Going back to the page brings back what was typed, after this script has run.
    window.addEventListener("pageshow", update);
})();
