(() => {
    const modal = window.blazorBootstrap?.modal;
    if (!modal) return;

    const initialize = modal.initialize;
    modal.initialize = (id, useStaticBackdrop, closeOnEscape, dotNetHelper) => {
        const element = document.getElementById(id);
        if (!element?.hasAttribute("data-skip-modal-callbacks")) {
            initialize(id, useStaticBackdrop, closeOnEscape, dotNetHelper);
            return;
        }

        window.bootstrap?.Modal?.getOrCreateInstance(element, {
            backdrop: useStaticBackdrop ? "static" : true,
            keyboard: closeOnEscape
        });
    };
})();
