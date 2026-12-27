"use strict";
const invitation = document.getElementById("invitation");
invitation.elements.namedItem("Code").value = new URLSearchParams(location.hash.slice(1)).get("code") || "";
history.replaceState(null, "", location.pathname);
invitation.requestSubmit();
