// Asks the device where it is and sends that with the form. The browser asks the rep for permission the first time.
(() => {
    const form = document.getElementById("set-position");
    const button = form.querySelector("button");
    const progress = document.getElementById("position-progress");

    function stop(message) {
        progress.textContent = message;
        button.disabled = false;
    }

    form.addEventListener("submit", event => {
        event.preventDefault();
        button.disabled = true;
        progress.textContent = "Finding your position…";
        navigator.geolocation.getCurrentPosition(
            ({ coords }) => {
                form.elements.latitude.value = coords.latitude;
                form.elements.longitude.value = coords.longitude;
                form.elements.accuracy.value = coords.accuracy;
                progress.textContent = "Saving your position…";

                // Unlike requestSubmit, this does not raise the submit event again.
                form.submit();
            },
            error => stop(error.code === error.PERMISSION_DENIED
                ? "This site is not allowed to use your location. Allow it in your browser's settings and try again."
                : "Your device could not find where you are. Move outside or near a window and try again."),
            { enableHighAccuracy: true, maximumAge: 0, timeout: 20000 });
    });

    // The browser can bring the page back as it was when the rep left it.
    addEventListener("pageshow", event => {
        if (event.persisted)
            stop("Tap this while you are at the Location.");
    });
})();
