function setPasswordVisibility(button, input, show) {
    input.type = show ? "text" : "password";
    const label = show ? button.dataset.hideLabel : button.dataset.showLabel;
    if (label) {
        button.setAttribute("aria-label", label);
        button.title = label;
    }
    const icon = button.querySelector("i");
    if (icon) {
        icon.className = show ? "bi bi-eye-slash" : "bi bi-eye";
    }
}

document.addEventListener("click", event => {
    const button = event.target.closest("button[data-password-toggle]");
    if (!button || button.disabled) return;

    const input = document.getElementById(button.dataset.passwordToggle);
    if (!input || input.disabled) return;

    setPasswordVisibility(button, input, input.type === "password");
});

document.addEventListener("hidden.bs.modal", event => {
    const modal = event.target;
    if (!(modal instanceof Element)) return;
    for (const button of modal.querySelectorAll("button[data-password-toggle]")) {
        const input = document.getElementById(button.dataset.passwordToggle);
        if (input && input.type !== "password") {
            setPasswordVisibility(button, input, false);
        }
    }
});
