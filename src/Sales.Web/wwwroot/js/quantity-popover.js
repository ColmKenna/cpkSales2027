// Keeps the keyboard inside the quantity popover. Without this script it still works, but does not hold the focus.
(() => {
    const dialog = document.getElementById("quantity-popover");
    dialog.removeAttribute("open");
    dialog.showModal();
    dialog.querySelector("input:not([type=hidden])").select();

    // Escape does what Cancel does, so that the page behind is shown without the popover.
    dialog.addEventListener("cancel", event => {
        event.preventDefault();
        document.getElementById("quantity-cancel").click();
    });
})();
