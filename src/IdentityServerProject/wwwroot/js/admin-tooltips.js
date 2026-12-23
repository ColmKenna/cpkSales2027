const TOOLTIP_ID = 'sidebar-tooltip';
const TOOLTIP_HIDE_DELAY_MS = 120;
const TOOLTIP_GAP = 8;

document.addEventListener('DOMContentLoaded', initializeTooltips);

function initializeTooltips() {
    const tooltip = document.createElement('div');
    tooltip.id = TOOLTIP_ID;
    tooltip.className = 'tip';
    tooltip.setAttribute('role', 'tooltip');
    document.body.appendChild(tooltip);

    let tooltipTarget = null;
    let hideTimer = null;

    function cancelHide() {
        window.clearTimeout(hideTimer);
        hideTimer = null;
    }

    function hideTooltip() {
        cancelHide();
        tooltip.classList.remove('show');
        removeDescribedByToken(tooltipTarget, TOOLTIP_ID);
        tooltipTarget = null;
    }

    function scheduleHide() {
        cancelHide();
        hideTimer = window.setTimeout(hideTooltip, TOOLTIP_HIDE_DELAY_MS);
    }

    function isShownFor(element) {
        return tooltipTarget === element && tooltip.classList.contains('show');
    }

    function showTooltip(target) {
        if (!target.dataset.tip) {
            return;
        }

        const besideSidebar = isCollapsedSidebarTrigger(target);
        if (besideSidebar && (!document.body.classList.contains('collapsed') || isMobileViewport())) {
            return;
        }

        cancelHide();
        if (tooltipTarget !== target) {
            removeDescribedByToken(tooltipTarget, TOOLTIP_ID);
        }

        tooltipTarget = target;
        tooltip.textContent = target.dataset.tip;
        addDescribedByToken(target, TOOLTIP_ID);

        positionTooltip(tooltip, target, besideSidebar);
        tooltip.classList.add('show');
    }

    // Focus opens the tooltip before the click arrives, so a pointer click has to compare with the state
    // from before the press. Keyboard clicks have no press, and use the current state.
    function toggleOnClick(element) {
        let wasShownOnPointerDown = false;

        element.addEventListener('pointerdown', () => {
            wasShownOnPointerDown = isShownFor(element);
        });
        element.addEventListener('click', event => {
            const isKeyboardClick = event.detail === 0;
            if (isKeyboardClick ? isShownFor(element) : wasShownOnPointerDown) {
                hideTooltip();
            } else {
                showTooltip(element);
            }
            wasShownOnPointerDown = false;
        });
    }

    document.querySelectorAll('[data-tip]').forEach(element => {
        element.addEventListener('mouseenter', () => showTooltip(element));
        element.addEventListener('mouseleave', scheduleHide);
        element.addEventListener('focus', () => showTooltip(element));
        element.addEventListener('blur', hideTooltip);

        if (!isCollapsedSidebarTrigger(element)) {
            toggleOnClick(element);
        }
    });

    tooltip.addEventListener('mouseenter', cancelHide);
    tooltip.addEventListener('mouseleave', scheduleHide);

    document.addEventListener('click', event => {
        if (!tooltip.contains(event.target) && !tooltipTarget?.contains(event.target)) {
            hideTooltip();
        }
    });
    document.addEventListener('keydown', event => {
        if (event.key === 'Escape') {
            hideTooltip();
        }
    });
    document.getElementById('burger')?.addEventListener('click', hideTooltip);
    document.querySelector('.sidebar-scroll')?.addEventListener('scroll', hideTooltip);
    window.addEventListener('scroll', hideTooltip, {passive: true});

    let lastViewportWidth = window.innerWidth;
    let lastViewportHeight = window.innerHeight;
    window.addEventListener('resize', () => {
        if (window.innerWidth !== lastViewportWidth || window.innerHeight !== lastViewportHeight) {
            lastViewportWidth = window.innerWidth;
            lastViewportHeight = window.innerHeight;
            hideTooltip();
        }
    });
}

function isCollapsedSidebarTrigger(element) {
    return element.dataset.tipScope
        ? element.dataset.tipScope === 'collapsed-sidebar'
        : Boolean(element.closest('#sidebar'));
}

function positionTooltip(tooltip, target, besideSidebar) {
    const targetBounds = target.getBoundingClientRect();
    const {offsetWidth: width, offsetHeight: height} = tooltip;
    const viewportWidth = window.innerWidth || document.documentElement.clientWidth || 0;
    const viewportHeight = window.innerHeight || document.documentElement.clientHeight || 0;

    let placement = 'right';
    let left = targetBounds.right + TOOLTIP_GAP;
    let top = targetBounds.top + targetBounds.height / 2 - height / 2;

    if (!besideSidebar) {
        placement = 'top';
        left = targetBounds.left + targetBounds.width / 2 - width / 2;
        top = targetBounds.top - height - TOOLTIP_GAP;
        if (top < TOOLTIP_GAP) {
            placement = 'bottom';
            top = targetBounds.bottom + TOOLTIP_GAP;
        }
    }

    tooltip.dataset.placement = placement;
    tooltip.style.top = `${keepInsideViewport(top, height, viewportHeight)}px`;
    tooltip.style.left = `${keepInsideViewport(left, width, viewportWidth)}px`;
}

function keepInsideViewport(start, size, viewportSize) {
    if (viewportSize <= 0) {
        return start;
    }

    const lastStart = Math.max(TOOLTIP_GAP, viewportSize - size - TOOLTIP_GAP);
    return Math.min(Math.max(start, TOOLTIP_GAP), lastStart);
}
