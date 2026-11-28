// Atajo global de búsqueda: Ctrl+K (o Cmd+K) y "/" enfocan el primer buscador
// marcado con [data-search-shortcut]. No secuestra la tecla mientras se escribe.
(function () {
    function isTyping(element) {
        if (!element) return false;
        const tag = (element.tagName || "").toLowerCase();
        return tag === "input" || tag === "textarea" || tag === "select" || element.isContentEditable;
    }

    function focusElement(input) {
        if (!input) return false;
        input.focus();
        if (typeof input.select === "function") input.select();
        return true;
    }

    function focusSearch() {
        const input = document.querySelector("[data-search-shortcut]");
        if (focusElement(input)) return true;

        // Dentro de un portal el buscador vive en el selector: se abre y luego se enfoca.
        const trigger = document.querySelector("[data-search-trigger]");
        if (trigger) {
            trigger.click();
            window.setTimeout(function () {
                focusElement(document.querySelector("[data-search-shortcut]"));
            }, 80);
            return true;
        }

        return false;
    }

    document.addEventListener("keydown", function (event) {
        const isK = event.key === "k" || event.key === "K";
        if ((event.ctrlKey || event.metaKey) && isK) {
            if (focusSearch()) event.preventDefault();
            return;
        }

        if (event.key === "/" && !event.ctrlKey && !event.metaKey && !event.altKey && !isTyping(event.target)) {
            if (focusSearch()) event.preventDefault();
        }
    });
})();
