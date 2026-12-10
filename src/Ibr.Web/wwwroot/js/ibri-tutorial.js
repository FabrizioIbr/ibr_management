(function () {
    "use strict";

    let state = {
        targetId: null,
        spotlight: null,
        card: null,
        previousFocus: null,
        scrollHandler: null,
        resizeHandler: null
    };

    function update() {
        if (!state.targetId || !state.spotlight) return false;

        const target = document.getElementById(state.targetId);
        if (!target) {
            state.spotlight.hidden = true;
            return false;
        }

        const rect = target.getBoundingClientRect();
        const visible = rect.width > 0 && rect.height > 0;
        if (!visible) {
            state.spotlight.hidden = true;
            return false;
        }

        state.spotlight.hidden = false;
        state.spotlight.style.top = `${Math.max(6, rect.top - 6)}px`;
        state.spotlight.style.left = `${Math.max(6, rect.left - 6)}px`;
        state.spotlight.style.width = `${Math.min(window.innerWidth - 12, rect.width + 12)}px`;
        state.spotlight.style.height = `${Math.min(window.innerHeight - 12, rect.height + 12)}px`;

        if (state.card) {
            const cardHeight = state.card.offsetHeight || 320;
            const cardWidth = state.card.offsetWidth || 400;
            const below = rect.bottom + 14;
            const above = rect.top - cardHeight - 14;
            let top;
            if (below + cardHeight <= window.innerHeight - 10) {
                top = below;
            } else if (above >= 10) {
                top = above;
            } else {
                top = Math.max(10, window.innerHeight - cardHeight - 14);
            }
            const left = Math.min(
                Math.max(12, rect.left + rect.width / 2 - cardWidth / 2),
                window.innerWidth - cardWidth - 12);
            state.card.style.top = `${top}px`;
            state.card.style.left = `${left}px`;
            state.card.style.bottom = "auto";
            state.card.style.transform = "none";
        }

        return true;
    }

    function attach() {
        state.scrollHandler = () => update();
        state.resizeHandler = () => update();
        window.addEventListener("scroll", state.scrollHandler, true);
        window.addEventListener("resize", state.resizeHandler);
    }

    function detach() {
        if (state.scrollHandler) window.removeEventListener("scroll", state.scrollHandler, true);
        if (state.resizeHandler) window.removeEventListener("resize", state.resizeHandler);
        state.scrollHandler = null;
        state.resizeHandler = null;
    }

    window.ibrIbriTutorial = {
        focus: function (targetId, spotlight, card, preserveFocus) {
            if (!preserveFocus || !state.targetId) {
                if (state.previousFocus === null && document.activeElement instanceof HTMLElement) {
                    state.previousFocus = document.activeElement;
                }
            }

            state.targetId = targetId;
            state.spotlight = spotlight;
            state.card = card;

            if (!state.scrollHandler) attach();

            const target = document.getElementById(targetId);
            if (target) {
                const rect = target.getBoundingClientRect();
                const offscreen = rect.top < 0 || rect.bottom > window.innerHeight;
                if (offscreen) {
                    target.scrollIntoView({ behavior: "smooth", block: "center", inline: "nearest" });
                }
            }

            const found = update();
            window.requestAnimationFrame(() => {
                if (state.card && !found) {
                    state.card.style.top = "auto";
                    state.card.style.left = "50%";
                    state.card.style.bottom = "max(16px, env(safe-area-inset-bottom))";
                    state.card.style.transform = "translateX(-50%)";
                }
                update();
            });
            return found;
        },

        stop: function () {
            const previous = state.previousFocus;
            detach();
            if (state.spotlight) state.spotlight.hidden = true;
            state.targetId = null;
            state.spotlight = null;
            state.card = null;
            state.previousFocus = null;
            if (previous && typeof previous.focus === "function" && document.contains(previous)) {
                try { previous.focus({ preventScroll: true }); } catch (e) { previous.focus(); }
            }
        }
    };
})();
