document.addEventListener('DOMContentLoaded', () => {
    initializeScopeDeletionDialog();
    initializeDialogCloseButtons();
});

// Opens a dialog, and returns focus to the button that opened it when it closes.
function openDialog(dialog, trigger) {
    dialog.addEventListener('close', () => {
        if (trigger.isConnected) {
            trigger.focus();
        }
    }, {once: true});
    dialog.showModal();
}

function initializeGuardedDeleteDialog({
    triggerSelector,
    modalId,
    isBlocked = (_button, referenceCount) => referenceCount > 0,
    blockedConfirmMode = 'disable'
} = {}) {
    if (!triggerSelector || !modalId) {
        return;
    }

    document.querySelectorAll(triggerSelector).forEach(button => {
        button.addEventListener('click', () => {
            const dialog = document.getElementById(modalId);
            if (!dialog) {
                return;
            }

            const itemName = button.getAttribute('data-delete-name') || '';
            const referenceCount = parseInt(button.getAttribute('data-reference-count') || '0', 10) || 0;
            const blocked = Boolean(isBlocked(button, referenceCount));

            const nameInput = dialog.querySelector(`#${modalId}-name-input`);
            const nameText = dialog.querySelector(`#${modalId}-name-text`);
            const blockedNameText = dialog.querySelector(`#${modalId}-blocked-name-text`);
            const blockedCount = dialog.querySelector(`#${modalId}-blocked-count`);
            const confirmMessage = dialog.querySelector(`#${modalId}-message`);
            const blockedMessage = dialog.querySelector(`#${modalId}-blocked-message`);
            const confirmButton = dialog.querySelector(`#${modalId}-confirm`);

            if (nameInput) {
                nameInput.value = itemName;
            }
            if (nameText) {
                nameText.textContent = itemName;
            }
            if (blockedNameText) {
                blockedNameText.textContent = itemName;
            }
            if (blockedCount) {
                blockedCount.textContent = referenceCount;
            }
            if (confirmMessage) {
                confirmMessage.hidden = blocked;
            }
            if (blockedMessage) {
                blockedMessage.hidden = !blocked;
            }
            if (confirmButton) {
                if (blockedConfirmMode === 'hide') {
                    confirmButton.style.display = blocked ? 'none' : '';
                } else {
                    confirmButton.disabled = blocked;
                }
            }

            dialog.setAttribute('aria-describedby', blocked ? `${modalId}-blocked-message` : `${modalId}-message`);

            openDialog(dialog, button);
        });
    });
}

function initializeScopeDeletionDialog() {
    initializeGuardedDeleteDialog({
        triggerSelector: '[data-action="delete-scope"]',
        modalId: 'delete-scope-modal',
        isBlocked: (_button, referenceCount) => referenceCount > 0,
        blockedConfirmMode: 'disable'
    });
}

function initializeDialogCloseButtons() {
    document.querySelectorAll('[data-action="close-modal"]').forEach(button => {
        button.addEventListener('click', () => {
            const dialog = button.closest('dialog');
            if (dialog && typeof dialog.close === 'function') {
                dialog.close();
            }
        });
    });
}
