// Kept in step with the 768px media queries in admin.css and the mobile-breakpoint
// attributes on every <ck-responsive-table>. See the note in admin.css for the full set.
const MOBILE_BREAKPOINT = 768;

document.addEventListener('DOMContentLoaded', initializeAdminPage);

function initializeAdminPage() {
    initializeSidebar();
    initializeUserMenu();
    initializeCopyButtons();
}

function isMobileViewport() {
    return window.innerWidth <= MOBILE_BREAKPOINT;
}

function initializeSidebar() {
    const storageKey = 'admin_sidebar_collapsed';
    document.documentElement.classList.remove('sidebar-collapsed-preload');

    const burger = document.getElementById('burger');
    const sidebar = document.getElementById('sidebar');
    const sidebarClose = document.getElementById('sidebarClose');
    const sidebarBackdrop = document.getElementById('sidebarBackdrop');
    const skipLink = document.querySelector('.skip-link');
    const header = document.querySelector('header.header');
    const main = document.querySelector('main.main');
    const sideUser = document.querySelector('.side-user');

    function syncSideUserFocusability(focusable) {
        if (!sideUser) {
            return;
        }

        if (focusable) {
            sideUser.setAttribute('tabindex', '0');
        } else {
            if (document.activeElement === sideUser) {
                sideUser.blur();
            }
            sideUser.removeAttribute('tabindex');
        }
    }

    function setInert(element, value) {
        element?.toggleAttribute('inert', value);
    }

    function setSidebarDialogAttributes(isDialog) {
        if (!sidebar) {
            return;
        }

        if (isDialog) {
            sidebar.setAttribute('role', 'dialog');
            sidebar.setAttribute('aria-modal', 'true');
            sidebar.setAttribute('aria-label', 'Admin navigation');
        } else {
            sidebar.removeAttribute('role');
            sidebar.removeAttribute('aria-modal');
            sidebar.removeAttribute('aria-label');
        }
    }

    // One path for every desktop collapse, mobile open/close, and resize
    // transition so CSS classes, aria-expanded, dialog ARIA, and inert stay in lockstep.
    function syncSidebarState() {
        const mobile = isMobileViewport();
        if (!mobile || !sidebar) {
            document.body.classList.remove('sidebar-open');
        }

        const open = document.body.classList.contains('sidebar-open');
        const collapsed = document.body.classList.contains('collapsed');
        burger?.setAttribute('aria-expanded', String(mobile ? open : !collapsed));
        setSidebarDialogAttributes(open);
        setInert(sidebar, mobile && !open);
        [header, main, skipLink].forEach(element => setInert(element, open));
        syncSideUserFocusability(!mobile && collapsed);
    }

    function setDesktopCollapsed(collapsed) {
        document.body.classList.toggle('collapsed', collapsed);
        document.documentElement.classList.remove('sidebar-collapsed-preload');

        try {
            localStorage.setItem(storageKey, String(collapsed));
        } catch {
        }

        syncSidebarState();
    }

    function setMobileOpen(open) {
        document.body.classList.toggle('sidebar-open', open);
        syncSidebarState();

        if (open) {
            const focusTarget = sidebarClose
                || sidebar?.querySelector('a, button, [tabindex]:not([tabindex="-1"])')
                || sidebar;
            focusTarget?.focus();
        } else {
            burger?.focus();
        }
    }

    function closeMobileSidebar() {
        if (document.body.classList.contains('sidebar-open')) {
            setMobileOpen(false);
        }
    }

    try {
        if (localStorage.getItem(storageKey) === 'true') {
            document.body.classList.add('collapsed');
        }
    } catch {
    }

    syncSidebarState();

    burger?.addEventListener('click', () => {
        if (isMobileViewport()) {
            setMobileOpen(!document.body.classList.contains('sidebar-open'));
        } else {
            setDesktopCollapsed(!document.body.classList.contains('collapsed'));
        }
    });
    sidebarClose?.addEventListener('click', closeMobileSidebar);
    sidebarBackdrop?.addEventListener('click', closeMobileSidebar);
    document.addEventListener('keydown', event => {
        if (event.key === 'Escape') {
            closeMobileSidebar();
        }
    });

    window.addEventListener('resize', syncSidebarState);
}

function initializeUserMenu() {
    const userMenu = document.getElementById('userMenu');
    const userButton = document.getElementById('userBtn');

    if (!userMenu || !userButton) {
        return;
    }

    // One path for every open and close, so the class the CSS reads and the
    // aria-expanded the button reports can never drift apart.
    function setOpen(open) {
        userMenu.classList.toggle('open', open);
        userButton.setAttribute('aria-expanded', String(open));
    }

    userButton.addEventListener('click', () => {
        setOpen(!userMenu.classList.contains('open'));
    });

    document.addEventListener('click', event => {
        if (!userMenu.contains(event.target)) {
            setOpen(false);
        }
    });

    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || !userMenu.classList.contains('open')) {
            return;
        }

        // Closing hides the menu, so focus inside it has to be moved somewhere
        // deliberate rather than being dropped back to the document.
        const closingFocusedMenu = userMenu.contains(document.activeElement);
        setOpen(false);

        if (closingFocusedMenu) {
            userButton.focus();
        }
    });
}

function addDescribedByToken(element, token) {
    if (!element || !token) {
        return;
    }

    const existing = (element.getAttribute('aria-describedby') || '')
        .split(/\s+/)
        .filter(Boolean);
    if (!existing.includes(token)) {
        existing.push(token);
        element.setAttribute('aria-describedby', existing.join(' '));
    }
}

function removeDescribedByToken(element, token) {
    if (!element || !token || !element.hasAttribute('aria-describedby')) {
        return;
    }

    const remaining = (element.getAttribute('aria-describedby') || '')
        .split(/\s+/)
        .filter(id => id && id !== token);
    if (remaining.length > 0) {
        element.setAttribute('aria-describedby', remaining.join(' '));
    } else {
        element.removeAttribute('aria-describedby');
    }
}

let liveStatusFrame = null;

function announceStatus(message) {
    const liveRegion = document.getElementById('admin-live-status');
    if (!liveRegion) {
        return;
    }

    if (liveStatusFrame !== null) {
        window.cancelAnimationFrame(liveStatusFrame);
        liveStatusFrame = null;
    }

    liveRegion.textContent = '';
    if (!message) {
        return;
    }

    liveStatusFrame = window.requestAnimationFrame(() => {
        liveStatusFrame = null;
        liveRegion.textContent = message;
    });
}

function initializeCopyButtons() {
    document.querySelectorAll('[data-copy-target]').forEach(button => {
        const originalLabel = (button.dataset.copyOriginalLabel || button.textContent || '').trim();
        if (originalLabel) {
            button.dataset.copyOriginalLabel = originalLabel;
            if (!button.hasAttribute('aria-label')) {
                button.setAttribute('aria-label', originalLabel);
            }
        }

        button.addEventListener('click', () => {
            const target = document.getElementById(button.dataset.copyTarget);
            if (!target) {
                return;
            }

            const textToCopy = target.value !== undefined ? target.value : (target.textContent || '');
            if (!navigator.clipboard || typeof navigator.clipboard.writeText !== 'function') {
                announceStatus('Unable to copy to clipboard');
                return;
            }

            navigator.clipboard.writeText(textToCopy).then(() => {
                const labelToRestore = button.dataset.copyOriginalLabel || originalLabel;
                if (button._copyResetTimer) {
                    window.clearTimeout(button._copyResetTimer);
                }

                button.textContent = 'Copied!';
                announceStatus('Copied to clipboard');

                button._copyResetTimer = window.setTimeout(() => {
                    button._copyResetTimer = null;
                    if (labelToRestore) {
                        button.textContent = labelToRestore;
                    }
                }, 2000);
            }).catch(() => {
                announceStatus('Unable to copy to clipboard');
            });
        });
    });
}
