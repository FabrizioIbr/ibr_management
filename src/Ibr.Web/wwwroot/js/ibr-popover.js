// Popover de saldo: posiciona el panel junto al punto del clic y lo mantiene dentro de la ventana.
// No conoce datos: solo calcula coordenadas.
window.ibrPopover = {
    place: function (panel, x, y) {
        if (!panel) return;

        var margin = 8;

        // Se mide con el panel fuera de vista para no provocar un salto visible.
        panel.style.visibility = "hidden";
        panel.style.left = "0px";
        panel.style.top = "0px";

        var rect = panel.getBoundingClientRect();
        var width = rect.width;
        var height = rect.height;
        var viewportWidth = window.innerWidth || document.documentElement.clientWidth;
        var viewportHeight = window.innerHeight || document.documentElement.clientHeight;

        var left = x + margin;
        var top = y + margin;

        // Si no cabe a la derecha, se abre hacia la izquierda del clic.
        if (left + width > viewportWidth - margin) {
            left = Math.max(margin, x - width - margin);
        }

        // Si no cabe abajo, se abre hacia arriba.
        if (top + height > viewportHeight - margin) {
            top = Math.max(margin, y - height - margin);
        }

        panel.style.left = Math.round(left) + "px";
        panel.style.top = Math.round(top) + "px";
        panel.style.visibility = "visible";
    }
};
