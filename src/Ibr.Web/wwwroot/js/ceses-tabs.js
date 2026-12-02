(function () {
    function getRoot(rootId) {
        return document.getElementById(rootId);
    }

    function getScroller(root) {
        return root.querySelector('.rz-tabview-nav-wrapper')
            || root.querySelector('.rz-tabview-nav');
    }

    function update(root) {
        var scroller = getScroller(root);
        if (!scroller) return;

        var hasOverflow = scroller.scrollWidth > scroller.clientWidth + 1;
        root.classList.toggle('is-overflowing', hasOverflow);

        var previous = root.querySelector('[data-tabs-prev]');
        var next = root.querySelector('[data-tabs-next]');
        if (previous) previous.disabled = !hasOverflow || scroller.scrollLeft <= 1;
        if (next) next.disabled = !hasOverflow
            || scroller.scrollLeft + scroller.clientWidth >= scroller.scrollWidth - 1;
    }

    function bind(root) {
        var scroller = getScroller(root);
        if (!scroller) return;

        if (!scroller.dataset.cesesTabsBound) {
            scroller.addEventListener('scroll', function () { update(root); }, { passive: true });
            scroller.dataset.cesesTabsBound = '1';
        }

        if (!root.dataset.cesesTabsResize) {
            window.addEventListener('resize', function () { update(root); });
            root.dataset.cesesTabsResize = '1';
        }
    }

    window.cesesTabs = {
        init: function (rootId) {
            var root = getRoot(rootId);
            if (!root) return;
            bind(root);
            update(root);
            window.setTimeout(function () { update(root); window.cesesTabs.scrollSelectedIntoView(rootId); }, 80);
        },

        scroll: function (rootId, direction) {
            var root = getRoot(rootId);
            if (!root) return;
            var scroller = getScroller(root);
            if (!scroller) return;
            var amount = Math.max(180, Math.round(scroller.clientWidth * 0.6));
            scroller.scrollBy({ left: direction * amount, behavior: 'smooth' });
            window.setTimeout(function () { update(root); }, 220);
        },

        scrollSelectedIntoView: function (rootId) {
            var root = getRoot(rootId);
            if (!root) return;
            var selected = root.querySelector('.rz-tabview-nav li.rz-tabview-selected')
                || root.querySelector('.rz-tabview-nav .rz-tabview-selected');
            if (selected) selected.scrollIntoView({ block: 'nearest', inline: 'nearest' });
            window.setTimeout(function () { update(root); }, 50);
        },

        scrollElementIntoView: function (elementId) {
            var element = document.getElementById(elementId);
            if (element) element.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        },
    };
})();
