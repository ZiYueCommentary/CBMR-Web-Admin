(() => {
    if (!HTMLElement.prototype.showPopover) return;

    const observer = new MutationObserver(records => {
        for (const { target: modal } of records) {
            if (!(modal instanceof HTMLElement) || !modal.isConnected || !modal.classList.contains("modal")) continue;

            if (modal.hasAttribute("popover")) {
                if (modal.style.display === "none") {
                    modal.hidePopover();
                    modal.removeAttribute("popover");
                }
            } else if (modal.style.display === "block" && modal.classList.contains("show")) {
                modal.setAttribute("popover", "manual");
                modal.showPopover();
            }
        }
    });

    observer.observe(document.body, { subtree: true, attributeFilter: ["class", "style"] });
})();
