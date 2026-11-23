window.ibrPlan = {
    focusFirst: function (root) {
        if (!root) return;
        var input = root.querySelector('input.rz-inputtext, input[type="text"]');
        if (!input) return;
        input.focus();
        if (typeof input.select === 'function') {
            input.select();
        }
    }
};
