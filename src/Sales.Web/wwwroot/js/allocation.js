// Live recalculation for Head Office Allocation View (H-10). Uses integer thousandths to avoid floating-point drift.
(() => {
    const form = document.getElementById("allocation-form");
    if (!form) return;

    const unit = form.dataset.unit || "Each";
    const unitOne = form.dataset.unitOne || "";
    const unitMany = form.dataset.unitMany || "";
    const onHand = thousandths(form.dataset.onHand);

    const liveHeader = document.getElementById("allocation-live-header");
    const overWarning = document.getElementById("allocation-over-warning");
    const overAmount = document.getElementById("allocation-over-amount");
    const poolAvailableEl = document.getElementById("pool-available");
    const poolAllocatedEl = document.getElementById("pool-allocated");
    const poolRemainingEl = document.getElementById("pool-remaining");

    const incomingBoxes = [...form.querySelectorAll("input[data-incoming-qty]")];
    const releaseButtons = [...form.querySelectorAll("[data-release-button]")];
    const rows = [...form.querySelectorAll("[data-order-row]")].map(el => ({
        el,
        outstanding: thousandths(el.dataset.outstanding),
        input: el.querySelector("[data-allocation-input]"),
        error: el.querySelector("[data-row-error]"),
        status: el.querySelector("[data-row-status]")
    }));

    function thousandths(text) {
        const cleaned = (text ?? "").trim();
        if (cleaned === "") return 0;
        const parsed = Number(cleaned);
        return Number.isFinite(parsed) ? Math.round(parsed * 1000) : NaN;
    }

    function format(qtyThousandths) {
        const sign = qtyThousandths < 0 ? "-" : "";
        const abs = Math.abs(qtyThousandths);
        const value = abs / 1000;
        const num = Number.isInteger(value) ? String(value) : value.toFixed(3).replace(/\.?0+$/, "");
        const suffix = unit === "Each" ? "" : (abs === 1000 ? unitOne : unitMany);
        return `${sign}${num}${suffix}`;
    }

    function recalculate() {
        let pool = onHand;
        for (const box of incomingBoxes) {
            if (box.checked) pool += thousandths(box.dataset.incomingQty);
        }

        let allocated = 0;
        let complete = 0;
        let invalid = false;

        for (const row of rows) {
            const text = row.input.value.trim();
            const qty = text === "" ? 0 : (/^\+?(?:\d+(?:\.\d{0,3}0*)?|\.\d{1,3}0*)$/.test(text) ? thousandths(text) : NaN);
            const problem = !Number.isSafeInteger(qty) ? "Enter a valid quantity with up to 3 decimal places."
                : unit === "Each" && qty % 1000 !== 0 ? "Enter a whole number for a product sold as Each."
                : qty > row.outstanding ? `Cannot allocate more than ${format(row.outstanding)} outstanding.`
                : "";
            if (row.error.textContent !== problem)
                row.error.textContent = problem;
            if (problem) {
                invalid = true;
                row.input.setAttribute("aria-invalid", "true");
                row.status.textContent = "";
                continue;
            }

            row.input.removeAttribute("aria-invalid");
            allocated += qty;
            if (qty === row.outstanding)
                complete++;
            const status = qty === row.outstanding ? "Complete"
                : qty > 0 ? `Part (${format(row.outstanding - qty)} still short)`
                : `Short (${format(row.outstanding)} still short)`;
            if (row.status.textContent !== status)
                row.status.textContent = status;
        }

        const stillShort = rows.length - complete;
        const remaining = pool - allocated;

        if (poolAvailableEl) poolAvailableEl.textContent = format(pool);
        if (poolAllocatedEl) poolAllocatedEl.textContent = invalid ? "–" : format(allocated);
        if (poolRemainingEl) poolRemainingEl.textContent = invalid ? "–" : format(remaining);
        if (liveHeader) {
            const label = complete === 1 ? "1 order complete" : `${complete} orders complete`;
            const strong = liveHeader.querySelector("strong") || liveHeader;
            const message = invalid ? "Check the highlighted quantities before releasing orders."
                : `${label}, ${stillShort} still short`;
            if (strong.textContent !== message)
                strong.textContent = message;
        }
        if (overWarning && overAmount) {
            const over = !invalid && allocated > pool;
            overWarning.hidden = !over;
            if (over) overAmount.textContent = format(allocated - pool);
            for (const btn of releaseButtons) btn.disabled = invalid || over;
        }
    }

    for (const box of incomingBoxes) box.addEventListener("change", recalculate);
    for (const row of rows) row.input.addEventListener("input", recalculate);
})();
