// Asks the device where it is. The browser asks the rep for permission the first time.
// onRead gets the coordinates, and onProblem a message that says what the rep can do.
function readPosition(onRead, onProblem) {
    navigator.geolocation.getCurrentPosition(
        ({ coords }) => onRead(coords),
        error => onProblem(error.code === error.PERMISSION_DENIED
            ? "This site is not allowed to use your location. Allow it in your browser's settings and try again."
            : "Your device could not find where you are. Move outside or near a window and try again."),
        { enableHighAccuracy: true, maximumAge: 0, timeout: 20000 });
}
