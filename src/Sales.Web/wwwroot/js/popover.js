// Keeps the keyboard inside the open popover. Without this script it still works, but does not hold the focus.
(() => {
    const dialog = document.getElementById("popover");
    dialog.removeAttribute("open");
    dialog.showModal();
    dialog.querySelector("input:not([type=hidden])")?.select();

    // Escape does what the button that closes the popover does, so that the page behind is shown without it.
    dialog.addEventListener("cancel", event => {
        event.preventDefault();
        document.getElementById("popover-close").click();
    });
})();
