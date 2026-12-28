// Runs the grid of products and branches: a quantity under "All" fills the branches that were not adjusted, the totals
// follow, and each row is saved when the rep leaves a box. The grid is shown only on wide screens and only with scripts;
// without either, the page has one product at a time. QuantitySummary in MultiBranchModels.cs words totals the same way.
(() => {
    const grid = document.getElementById("branch-grid");
    const status = document.getElementById("grid-status");
    const retry = document.getElementById("grid-retry");
    const review = document.getElementById("split-review");
    const productsTab = document.getElementById("products-tab");
    const grandTotal = document.getElementById("grid-total");
    const token = grid.querySelector('input[name="__RequestVerificationToken"]').value;

    // Whole thousandths, the smallest amount that can be ordered, because fractions such as 0.1 are not exact.
    const thousandths = text => Math.round(Number(text) * 1000);
    const maximum = thousandths(grid.dataset.maximum);

    const rows = [...grid.querySelectorAll("tr[data-product]")].map(element => ({
        element,
        all: element.querySelector("[data-all]"),
        cells: [...element.querySelectorAll("[data-branch]")],
        total: element.querySelector("[data-row-total]"),
        problem: element.querySelector("[data-problem]"),
        remove: element.querySelector("[data-remove]"),
        minimum: thousandths(element.dataset.minimum),
        step: thousandths(element.dataset.step),
        isOnOrder: element.dataset.onOrder === "True",
        // Changed since it was last sent.
        isChanged: false,
        needsRetry: false
    }));
    const rowOf = new Map(rows.map(row => [row.element, row]));
    const units = new Map(rows.map(row => [row.element.dataset.unit, row.element.dataset]));
    const columnTotals = [...grid.querySelectorAll("[data-column-total]")];

    // The same quantities that the server accepts, and NaN for any other.
    function read(row, box) {
        const text = box.value.trim();
        if (text === "")
            return 0;
        const quantity = /^(\d+(\.\d{0,3}0*)?|\.\d{1,3}0*)$/.test(text) ? thousandths(text) : NaN;
        const fits = quantity === 0 ||
            quantity >= row.minimum && quantity <= maximum && (quantity - row.minimum) % row.step === 0;
        return fits ? quantity : NaN;
    }

    // A branch that keeps its own quantity.
    const isOwn = box => box.classList.contains("adjusted");

    const quantityOf = (row, cell) => !row.all ? thousandths(cell.dataset.quantity)
        : isOwn(cell) && cell.value.trim() !== "" ? read(row, cell)
        : read(row, row.all);

    // Such as "138 units and 2.5 kg", in the order that the server lists the units. A wrong quantity has no total.
    function addUp(parts) {
        const sums = new Map();
        for (const [unit, quantity] of parts)
            sums.set(unit, (sums.get(unit) ?? 0) + quantity);
        if ([...sums.values()].some(Number.isNaN))
            return "–";
        const texts = ["Each", "Kilogram", "Litre", "Metre"].filter(unit => sums.get(unit) > 0).map(unit => {
            const sum = sums.get(unit);
            const { one, many } = units.get(unit);
            return `${sum / 1000}${unit === "Each" ? sum === 1000 ? " unit" : " units" : sum === 1000 ? one : many}`;
        });
        return texts.join(" and ") || "0 units";
    }

    const parts = row => row.cells.map(cell => [row.element.dataset.unit, quantityOf(row, cell)]);

    function updateTotals() {
        const split = rows.map(parts);
        columnTotals.forEach((total, i) => total.textContent = addUp(split.map(row => row[i])));
        if (grandTotal)
            grandTotal.textContent = addUp(split.flat());
    }

    function updateRow(row) {
        const mine = parts(row);
        row.total.textContent = mine.every(([, quantity]) => quantity === 0) && !row.isOnOrder ? "" : addUp(mine);
        for (const box of [row.all, ...row.cells]) {
            const isWrong = (box === row.all || isOwn(box)) && Number.isNaN(read(row, box));
            if (isWrong)
                box.setAttribute("aria-invalid", "true");
            else
                box.removeAttribute("aria-invalid");
            const notes = [isOwn(box) && "adjusted-note", isWrong && !row.problem.hidden && row.problem.id].filter(Boolean);
            if (notes.length > 0)
                box.setAttribute("aria-describedby", notes.join(" "));
            else
                box.removeAttribute("aria-describedby");
        }
    }

    // Every branch that was not adjusted shows the quantity for all of them.
    function fill(row) {
        const quantity = read(row, row.all);
        for (const cell of row.cells.filter(cell => !isOwn(cell)))
            cell.value = quantity > 0 ? String(quantity / 1000) : "";
    }

    function showProblem(row, text) {
        row.problem.textContent = text;
        row.problem.hidden = text === "";
        if (row.all)
            updateRow(row);
    }

    // One row at a time and in turn, so that an older answer never comes after a newer one.
    const waiting = new Set();
    let saving = null;
    let hasSaved = false;

    function save(row) {
        waiting.add(row);
        saving ??= saveWaiting().finally(() => saving = null);
    }

    async function saveWaiting() {
        status.textContent = "Saving…";
        if (document.activeElement === retry)
            status.focus();
        retry.hidden = true;
        for (const row of waiting) {
            waiting.delete(row);
            await send(row);
        }
        const failed = rows.filter(row => row.needsRetry).length;
        retry.hidden = failed === 0;
        const unsaved = rows.filter(row => !row.problem.hidden).length;
        status.textContent = unsaved === 0 ? "All changes are saved."
            : `${unsaved === 1 ? "1 product is" : `${unsaved} products are`} not saved. See the message beside ${unsaved === 1 ? "it" : "each"}.`;
    }

    async function send(row) {
        const body = new FormData();
        body.append("__RequestVerificationToken", token);
        body.append("ProductId", row.element.dataset.product);
        body.append("OrderUnit", row.element.dataset.unit);
        if (row.all) {
            body.append("AllQuantity", row.all.value);
            row.cells.filter(isOwn).forEach((cell, i) => {
                body.append(`Entries[${i}].BranchId`, cell.dataset.branch);
                body.append(`Entries[${i}].Quantity`, cell.value);
            });
        }

        row.isChanged = false;
        row.needsRetry = false;
        let answer = null;
        try {
            // A sign-in that has ended answers with a redirect to another site.
            const response = await fetch(grid.dataset.save, { method: "POST", body, redirect: "manual" });
            if (response.headers.get("Content-Type")?.includes("json"))
                answer = await response.json();
            else
                answer = { problem: "Not saved. Reload this page, then try again." };
        } catch {
            answer = { problem: "Not saved, because there is no connection. Try again.", canRetry: true };
        }

        if (answer.problem) {
            row.needsRetry = answer.canRetry === true;
            showProblem(row, answer.problem);
            if (row.element.contains(document.activeElement))
                row.problem.scrollIntoView({ block: "nearest" });
            return;
        }

        hasSaved = true;
        row.isOnOrder = answer.isOnOrder;
        showProblem(row, "");
        if (row.all)
            row.remove.hidden = !row.isOnOrder;
        else
            takeOut(row);
        const count = rows.filter(each => each.isOnOrder).length;
        productsTab.textContent = `Products (${count})`;
        review.hidden = count === 0;
    }

    // A product that can't be ordered any more has no boxes to come back to.
    function takeOut(row) {
        const hadFocus = row.element.contains(document.activeElement);
        rows.splice(rows.indexOf(row), 1);
        row.element.remove();
        if (hadFocus)
            grid.querySelector(".table-scroll").focus();
        updateTotals();
    }

    grid.addEventListener("input", event => {
        const row = rowOf.get(event.target.closest("tr"));
        if (event.target === row.all)
            fill(row);
        else
            event.target.classList.toggle("adjusted", event.target.value.trim() !== "");
        row.isChanged = true;
        updateRow(row);
        updateTotals();
    });

    grid.addEventListener("focusout", event => {
        const row = rowOf.get(event.target.closest("tr"));
        if (!row?.all || !event.target.matches("input"))
            return;
        fill(row);
        if (row.isChanged)
            save(row);
    });

    grid.addEventListener("click", event => {
        const button = event.target.closest("[data-remove]");
        if (!button)
            return;
        const row = rowOf.get(button.closest("tr"));
        if (row.all) {
            row.all.value = "";
            for (const cell of row.cells)
                cell.classList.remove("adjusted");
            fill(row);
            updateRow(row);
            updateTotals();
            row.all.focus();
        }
        save(row);
    });

    retry.addEventListener("click", () => rows.filter(row => row.needsRetry).forEach(save));

    // Moves between the boxes as in a spreadsheet. Left and right first move within what was typed.
    grid.addEventListener("focusin", event => {
        if (event.target.matches("input"))
            event.target.select();
    });
    grid.addEventListener("keydown", event => {
        const box = event.target;
        if (!box.matches("input") || event.ctrlKey || event.altKey || event.metaKey || event.isComposing)
            return;
        const isEnter = event.key === "Enter";
        if (event.shiftKey && !isEnter)
            return;

        const editable = rows.filter(row => row.all);
        const row = rowOf.get(box.closest("tr"));
        const boxes = each => [each.all, ...each.cells];
        const column = boxes(row).indexOf(box);
        const step = event.key === "ArrowDown" || isEnter && !event.shiftKey ? 1 : event.key === "ArrowUp" || isEnter ? -1 : 0;
        let target;
        if (step !== 0) {
            const next = editable[editable.indexOf(row) + step];
            target = next && boxes(next)[column];
        } else if (box.selectionStart !== box.selectionEnd)
            return;
        else if (event.key === "ArrowLeft" && box.selectionStart === 0)
            target = boxes(row)[column - 1];
        else if (event.key === "ArrowRight" && box.selectionEnd === box.value.length)
            target = boxes(row)[column + 1];
        else
            return;
        event.preventDefault();
        target?.focus();
    });

    // Leaving the page waits for what is being saved, so that Split Review and a search show it.
    const isPlainClick = event =>
        event.button === 0 && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey;
    document.addEventListener("click", async event => {
        const link = event.target.closest?.("a[href]");
        if (!link || !saving || !isPlainClick(event) || link.target && link.target !== "_self")
            return;
        event.preventDefault();
        await saving;
        location.assign(link.href);
    });
    document.addEventListener("submit", async event => {
        if (!saving)
            return;
        event.preventDefault();
        await saving;
        event.target.requestSubmit(event.submitter);
    });
    window.addEventListener("beforeunload", event => {
        if (saving || rows.some(row => row.isChanged || !row.problem.hidden))
            event.preventDefault();
    });

    // The list for narrow screens was written before the grid saved anything.
    const isWide = matchMedia("(min-width: 64rem)");
    isWide.addEventListener("change", async () => {
        await saving;
        if (!isWide.matches && hasSaved)
            location.reload();
    });

    updateTotals();
})();
