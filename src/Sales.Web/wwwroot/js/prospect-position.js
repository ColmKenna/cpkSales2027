// Puts the device's position on the form, which sends it when the rep saves the Prospect. Without this script the
// buttons stay hidden, because nothing else can read the position.
(() => {
    const section = document.getElementById("prospect-position");
    const [latitude, longitude, accuracy] = ["Latitude", "Longitude", "Accuracy"].map(name => section.querySelector(`[name="${name}"]`));
    const read = document.getElementById("read-position");
    const remove = document.getElementById("remove-position");
    const progress = document.getElementById("position-progress");

    function show(message) {
        progress.textContent = message;
        read.ariaDisabled = "false";
        read.textContent = latitude.value ? "Read my position again" : "Use my position";
        remove.hidden = !latitude.value;
    }

    read.addEventListener("click", () => {
        if (read.ariaDisabled === "true")
            return;
        read.ariaDisabled = "true";
        progress.textContent = "Finding your position…";
        readPosition(
            coords => {
                if (coords.accuracy > Number(section.dataset.maxAccuracy)) {
                    show("Your device could only tell roughly where you are. Turn on precise location for this site, or move outside, and try again.");
                    return;
                }

                latitude.value = coords.latitude;
                longitude.value = coords.longitude;
                accuracy.value = coords.accuracy;
                show(`Position added: ${coords.latitude.toFixed(5)}, ${coords.longitude.toFixed(5)}, to within about ${Math.ceil(coords.accuracy)} m.`);
            },
            show);
    });

    remove.addEventListener("click", () => {
        latitude.value = longitude.value = accuracy.value = "";
        show("Position removed.");
        read.focus();
    });

    show(progress.textContent);
    read.hidden = false;
})();
