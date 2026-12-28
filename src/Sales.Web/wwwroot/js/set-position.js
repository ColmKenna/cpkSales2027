// Reads where the device is and sends that with the form.
(() => {
    const form = document.getElementById("set-position");
    const button = form.querySelector("button");
    const progress = document.getElementById("position-progress");

    function stop(message) {
        progress.textContent = message;
        button.ariaDisabled = "false";
    }

    form.addEventListener("submit", event => {
        event.preventDefault();
        if (button.ariaDisabled === "true")
            return;
        button.ariaDisabled = "true";
        progress.textContent = "Finding your position…";
        readPosition(
            coords => {
                form.elements.latitude.value = coords.latitude;
                form.elements.longitude.value = coords.longitude;
                form.elements.accuracy.value = coords.accuracy;
                progress.textContent = "Saving your position…";

                // Unlike requestSubmit, this does not raise the submit event again.
                form.submit();
            },
            stop);
    });

    // The browser can bring the page back as it was when the rep left it.
    addEventListener("pageshow", event => {
        if (event.persisted)
            stop("Tap this while you are at the Location.");
    });
})();
