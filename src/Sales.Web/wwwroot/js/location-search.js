// Updates the results while the rep types. Without this script the form still searches when it is sent.
(() => {
    const form = document.getElementById("location-search");
    const input = form.querySelector("input");
    const summary = document.getElementById("location-summary");
    const results = document.getElementById("location-results");
    let timer;
    let request;

    async function search() {
        request?.abort();
        const current = request = new AbortController();
        const url = new URL(form.action);
        if (input.value.trim())
            url.searchParams.set("search", input.value);

        try {
            const response = await fetch(url, { signal: current.signal });
            const page = new DOMParser().parseFromString(await response.text(), "text/html");
            const found = page.getElementById("location-results");
            if (!response.ok || !found)
                throw new Error(`The search answered ${response.status}.`);

            summary.textContent = page.getElementById("location-summary").textContent;
            results.replaceChildren(...found.childNodes);

            // Coming back from a Location shows the same search again.
            history.replaceState(null, "", url);
        } catch {
            if (current.signal.aborted)
                return;

            // Results for an earlier search must not look like results for this one.
            summary.textContent = "The results could not be updated. Choose Search to try again.";
            results.replaceChildren();
        }
    }

    input.addEventListener("input", () => {
        clearTimeout(timer);
        timer = setTimeout(search, 200);
    });
    form.addEventListener("submit", () => {
        clearTimeout(timer);
        request?.abort();
    });

    // The rep may have typed before this script loaded.
    if (input.value !== input.defaultValue)
        search();
})();
