window.plannerManual = {
    scrollTop: function (element) {
        if (!element) return;
        element.scrollTo({ top: 0, behavior: 'auto' });
    },
    scrollToAnchor: function (container, anchor) {
        if (!container || !anchor) return;
        var top = anchor.getBoundingClientRect().top - container.getBoundingClientRect().top + container.scrollTop;
        container.scrollTo({ top: Math.max(0, top), behavior: 'auto' });
    },
    isNarrow: function () {
        return window.matchMedia('(max-width: 1280px)').matches;
    },
    lockBody: function () {
        document.body.classList.add('planner-scroll-lock');
    },
    unlockBody: function () {
        document.body.classList.remove('planner-scroll-lock');
    }
};