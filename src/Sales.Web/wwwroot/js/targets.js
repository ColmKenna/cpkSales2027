// Live running totals for Manager Set Targets (M-12). Uses integer cents and thousandths to avoid floating-point drift.
(() => {
    const form = document.getElementById("rep-targets-form");
    if (!form) return;

    const repCount = Number(form.dataset.repCount || 0);
    const currencySymbol = form.dataset.currencySymbol || "€";
    const currencyDecimals = Number(form.dataset.currencyDecimals ?? 2);

    const valueTotalEl = document.getElementById("running-value-total");
    const valueCountEl = document.getElementById("running-value-count");
    const unitsTotalEl = document.getElementById("running-units-total");
    const unitsCountEl = document.getElementById("running-units-count");

    const valueInputs = [...form.querySelectorAll("[data-value-input]")];
    const unitsInputs = [...form.querySelectorAll("[data-units-input]")];

    function parseScaled(text, maxDecimals, scale) {
        const cleaned = (text ?? "").trim();
        if (cleaned === "") return null;
        const pattern = new RegExp(`^\\d+(?:\\.\\d{1,${maxDecimals}})?$`);
        if (!pattern.test(cleaned)) return NaN;
        const num = Number(cleaned);
        if (!Number.isFinite(num) || num <= 0) return NaN;
        return Math.round(num * scale);
    }

    function formatMoney(cents) {
        const amount = cents / 100;
        const formatted = amount.toLocaleString(undefined, {
            minimumFractionDigits: currencyDecimals,
            maximumFractionDigits: currencyDecimals
        });
        return `${currencySymbol}${formatted}`;
    }

    function formatUnits(thousandths) {
        const value = thousandths / 1000;
        return Number.isInteger(value) ? String(value) : value.toFixed(3).replace(/\.?0+$/, "");
    }

    function recalculate() {
        let valueCents = 0;
        let valueCount = 0;
        for (const input of valueInputs) {
            const parsed = parseScaled(input.value, 2, 100);
            if (parsed !== null && !Number.isNaN(parsed)) {
                valueCents += parsed;
                valueCount += 1;
            }
        }

        let unitsThousandths = 0;
        let unitsCount = 0;
        for (const input of unitsInputs) {
            const parsed = parseScaled(input.value, 3, 1000);
            if (parsed !== null && !Number.isNaN(parsed)) {
                unitsThousandths += parsed;
                unitsCount += 1;
            }
        }

        if (valueTotalEl) valueTotalEl.textContent = formatMoney(valueCents);
        if (valueCountEl) valueCountEl.textContent = `${valueCount} of ${repCount}`;
        if (unitsTotalEl) unitsTotalEl.textContent = formatUnits(unitsThousandths);
        if (unitsCountEl) unitsCountEl.textContent = `${unitsCount} of ${repCount}`;
    }

    for (const input of valueInputs) input.addEventListener("input", recalculate);
    for (const input of unitsInputs) input.addEventListener("input", recalculate);
})();
