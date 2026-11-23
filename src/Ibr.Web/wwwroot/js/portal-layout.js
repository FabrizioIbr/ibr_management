// Comportamiento responsive del sidebar de los portales (PortalLayout.razor).
// El CSS define el dibujo (rail en escritorio, gaveta en móvil); este archivo solo sincroniza
// el estado de la gaveta con el navegador: bloquear el scroll, aislar el fondo, cerrar con Esc
// o al pasar a escritorio, y devolver el foco al botón que la abrió.
(function () {
    const MOBILE_QUERY = "(max-width: 960px)";
    const COMPACT_QUERY = "(min-width: 961px) and (max-width: 1199px)";

    let dotNet = null;
    let mobileQuery = null;
    let onMediaChange = null;
    let onKeyDown = null;

    function invoke(method) {
        if (!dotNet) return;
        try {
            dotNet.invokeMethodAsync(method).catch(function () { });
        } catch (error) {
            // El circuito ya cayó: no hay nada que notificar.
        }
    }

    window.ibrPortalLayout = {
        init: function (reference) {
            this.dispose();
            dotNet = reference;

            mobileQuery = window.matchMedia(MOBILE_QUERY);
            onMediaChange = function (event) {
                if (!event.matches) invoke("OnViewportExpanded");
            };
            if (mobileQuery.addEventListener) mobileQuery.addEventListener("change", onMediaChange);
            else mobileQuery.addListener(onMediaChange);

            onKeyDown = function (event) {
                if (event.key === "Escape" || event.key === "Esc") invoke("OnEscapePressed");
            };
            document.addEventListener("keydown", onKeyDown);
        },

        // Abre o cierra la gaveta. En escritorio nunca hay gaveta: el CSS ignora el estado.
        applyNavState: function (isOpen, sidebar, menuButton, restoreFocus) {
            document.body.classList.toggle("portal-nav-locked", isOpen);

            // El fondo no debe recibir foco ni clics mientras la gaveta está abierta.
            const main = document.querySelector(".portal-main");
            if (main) main.toggleAttribute("inert", isOpen);

            if (isOpen) {
                const closeButton = sidebar && sidebar.querySelector(".portal-sidebar__close");
                if (closeButton) closeButton.focus();
            } else if (restoreFocus && menuButton) {
                menuButton.focus();
            }
        },

        // En pantallas de 961 a 1199 px el rail de iconos es el estado inicial razonable.
        isCompactDesktop: function () {
            return window.matchMedia(COMPACT_QUERY).matches;
        },

        dispose: function () {
            if (mobileQuery && onMediaChange) {
                if (mobileQuery.removeEventListener) mobileQuery.removeEventListener("change", onMediaChange);
                else mobileQuery.removeListener(onMediaChange);
            }
            if (onKeyDown) document.removeEventListener("keydown", onKeyDown);

            mobileQuery = null;
            onMediaChange = null;
            onKeyDown = null;
            dotNet = null;
            document.body.classList.remove("portal-nav-locked");
        }
    };
})();
