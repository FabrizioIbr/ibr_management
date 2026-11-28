// Comportamiento responsive del sidebar de los portales (PortalLayout.razor).
// El CSS define el dibujo (rail en escritorio, gaveta en m贸vil); este archivo sincroniza
// el estado de la gaveta con el navegador: bloquear el scroll, aislar el fondo, cerrar con Esc
// o al pasar a escritorio, devolver el foco al bot贸n que la abri贸 y mostrar el tooltip del rail.
(function () {
    const MOBILE_QUERY = "(max-width: 960px)";
    const COMPACT_QUERY = "(min-width: 961px) and (max-width: 1199px)";

    let dotNet = null;
    let mobileQuery = null;
    let onMediaChange = null;
    let onKeyDown = null;
    let onPointerOver = null;
    let onPointerOut = null;
    let onFocusIn = null;
    let onFocusOut = null;
    let tipEl = null;

    function invoke(method) {
        if (!dotNet) return;
        try {
            dotNet.invokeMethodAsync(method).catch(function () { });
        } catch (error) {
            // El circuito ya cay贸: no hay nada que notificar.
        }
    }

    function isRail() {
        const shell = document.querySelector(".portal-shell");
        return !!shell && shell.classList.contains("portal-shell--nav-collapsed");
    }

    function findTarget(node) {
        return node && node.closest ? node.closest("[data-tip]") : null;
    }

    // Tooltip instant谩neo a la derecha del icono cuando el sidebar est谩 colapsado.
    function showTip(target) {
        if (!isRail() || !target) return;
        const text = target.getAttribute("data-tip");
        if (!text) return;

        if (!tipEl) {
            tipEl = document.createElement("div");
            tipEl.className = "portal-rail-tip";
            tipEl.setAttribute("role", "tooltip");
            document.body.appendChild(tipEl);
        }

        const rect = target.getBoundingClientRect();
        tipEl.textContent = text;
        tipEl.style.top = (rect.top + rect.height / 2) + "px";
        tipEl.style.left = (rect.right + 10) + "px";
        tipEl.classList.add("is-visible");
    }

    function hideTip() {
        if (tipEl) tipEl.classList.remove("is-visible");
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

            onPointerOver = function (event) {
                const target = findTarget(event.target);
                if (target) showTip(target);
            };
            onPointerOut = function (event) {
                if (findTarget(event.target)) hideTip();
            };
            onFocusIn = function (event) {
                const target = findTarget(event.target);
                if (target) showTip(target);
            };
            onFocusOut = function (event) {
                if (findTarget(event.target)) hideTip();
            };
            document.addEventListener("pointerover", onPointerOver);
            document.addEventListener("pointerout", onPointerOut);
            document.addEventListener("focusin", onFocusIn);
            document.addEventListener("focusout", onFocusOut);
        },

        // Abre o cierra la gaveta. En escritorio nunca hay gaveta: el CSS ignora el estado.
        applyNavState: function (isOpen, sidebar, menuButton, restoreFocus) {
            document.body.classList.toggle("portal-nav-locked", isOpen);

            // El fondo no debe recibir foco ni clics mientras la gaveta est谩 abierta.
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
            if (onPointerOver) document.removeEventListener("pointerover", onPointerOver);
            if (onPointerOut) document.removeEventListener("pointerout", onPointerOut);
            if (onFocusIn) document.removeEventListener("focusin", onFocusIn);
            if (onFocusOut) document.removeEventListener("focusout", onFocusOut);
            if (tipEl && tipEl.parentNode) tipEl.parentNode.removeChild(tipEl);

            tipEl = null;
            mobileQuery = null;
            onMediaChange = null;
            onKeyDown = null;
            onPointerOver = null;
            onPointerOut = null;
            onFocusIn = null;
            onFocusOut = null;
            dotNet = null;
            document.body.classList.remove("portal-nav-locked");
        }
    };
})();

// L韓ea de tiempo del Centro de Planificaci髇.
(function () {
    window.ibrTimeline = {
        scrollTo: function (element, left) {
            if (!element) return;
            element.scrollTo({ left: Math.max(0, left), behavior: "smooth" });
        },
        scrollBy: function (element, left) {
            if (!element) return;
            element.scrollBy({ left: left, behavior: "smooth" });
        }
    };
})();
