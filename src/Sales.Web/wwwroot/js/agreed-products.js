// Keeps the Agreed Ranges that the rep closed closed when the page loads again, which it does for every product that is
// added. Without this script they open again. It is not on a page that was searched, so a match is never hidden.
(() => {
    const key = `closed-ranges:${location.pathname.match(/\/locations\/\d+/)[0]}`;
    const sections = [...document.querySelectorAll(".agreed-products")];
    const target = document.getElementById(location.hash.slice(1));
    const closed = JSON.parse(sessionStorage.getItem(key) ?? "[]");
    for (const section of sections)
        section.open = !closed.includes(section.id) || section.contains(target);

    // The browser went to the product before the sections above it closed.
    if (closed.length > 0)
        target?.scrollIntoView();

    for (const section of sections)
        section.addEventListener("toggle", () => sessionStorage.setItem(
            key, JSON.stringify(sections.filter(other => !other.open).map(other => other.id))));
})();
