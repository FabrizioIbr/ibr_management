// Tooltip de acciones: un único nodo fijo en <body>, posicionado por JS.
// Escapa de cualquier contenedor con overflow (tablas con scroll) y evita recortes.
(function () {
    if (window.matchMedia && window.matchMedia("(hover: none)").matches) return;

    var tip = null;
    var current = null;

    function ensureTip() {
        if (!tip) {
            tip = document.createElement("div");
            tip.className = "ibr-action-tooltip";
            tip.setAttribute("role", "tooltip");
            tip.style.display = "none";
            document.body.appendChild(tip);
        }
        return tip;
    }

    function show(target) {
        var text = target.getAttribute("data-tooltip");
        if (!text) return;

        current = target;
        var el = ensureTip();
        el.textContent = text;
        el.style.display = "block";
        el.style.visibility = "hidden";

        var r = target.getBoundingClientRect();
        var t = el.getBoundingClientRect();
        var margin = 8;
        var gap = 6;

        var left = r.left + (r.width / 2) - (t.width / 2);
        left = Math.max(margin, Math.min(left, window.innerWidth - t.width - margin));

        var top = r.top - t.height - gap;
        if (top < margin) top = r.bottom + gap;
        if (top + t.height > window.innerHeight - margin) {
            top = Math.max(margin, r.top - t.height - gap);
        }

        el.style.left = Math.round(left) + "px";
        el.style.top = Math.round(top) + "px";
        el.style.visibility = "visible";
    }

    function hide() {
        if (tip) tip.style.display = "none";
        current = null;
    }

    function clos(el) {
        return el && el.closest ? el.closest("[data-tooltip]") : null;
    }

    document.addEventListener("mouseover", function (e) {
        var el = clos(e.target);
        if (el && el !== current) show(el);
    });

    document.addEventListener("mouseout", function (e) {
        var el = clos(e.target);
        if (!el) return;
        if (!e.relatedTarget || !el.contains(e.relatedTarget)) hide();
    });

    document.addEventListener("focusin", function (e) {
        var el = clos(e.target);
        if (el) show(el);
    });

    document.addEventListener("focusout", hide);
    document.addEventListener("scroll", hide, true);
    window.addEventListener("resize", hide);
})();
