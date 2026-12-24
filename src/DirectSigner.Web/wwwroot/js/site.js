// Shared behaviour for pages using the layout.

// UI text in the current language: the layout's #ds-text JSON maps the Hungarian text to it.
// {0}, {1}... are replaced by the arguments.
window.dsText = JSON.parse(document.getElementById("ds-text")?.textContent || "{}");
window.dsT = (key, ...args) =>
    ((window.dsText && window.dsText[key]) || key).replace(/\{(\d+)\}/g, (m, i) => String(args[i] ?? m));

// The native file input's button text follows the browser language, so pages use .ds-file-picker instead.
document.addEventListener("change", event => {
    const input = event.target;
    if (!(input instanceof HTMLInputElement) || !input.classList.contains("ds-file-picker-input")) {
        return;
    }
    const name = input.parentElement?.querySelector(".ds-file-picker-name");
    if (name) {
        name.textContent = input.files && input.files.length > 0 ? input.files[0].name : name.dataset.empty;
    }
});

document.addEventListener("submit", event => {
    const form = event.target;
    if (!(form instanceof HTMLFormElement)) {
        return;
    }
    const message = form.dataset.confirm;
    if (message && !window.confirm(message)) {
        event.preventDefault();
    }
});
