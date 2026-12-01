// Group trees: expand and collapse subgroups in place, and fill in a new group's path from its name.
(function () {
    function setOpen(button, open) {
        var item = button.parentNode.parentNode;
        var children = null;
        for (var i = 0; i < item.children.length; i++) {
            if (item.children[i].className.indexOf('group-children') >= 0) {
                children = item.children[i];
            }
        }
        if (!children) {
            return;
        }
        button.setAttribute('aria-expanded', open ? 'true' : 'false');
        children.hidden = !open;
        var icon = button.querySelector('i');
        if (icon) {
            icon.className = open ? 'fa fa-caret-down' : 'fa fa-caret-right';
        }
    }

    document.addEventListener('click', function (e) {
        var target = e.target;
        while (target && target !== document) {
            if (target.classList && target.classList.contains('tree-toggle')) {
                setOpen(target, target.getAttribute('aria-expanded') !== 'true');
                return;
            }
            if (target.classList && (target.classList.contains('tree-expand-all') || target.classList.contains('tree-collapse-all'))) {
                var open = target.classList.contains('tree-expand-all');
                var buttons = document.querySelectorAll('.tree-toggle');
                for (var i = 0; i < buttons.length; i++) {
                    setOpen(buttons[i], open);
                }
                return;
            }
            target = target.parentNode;
        }
    });

    // On the new group form, suggest a path from the name until the user edits the path.
    var path = document.querySelector('input[data-autopath]');
    if (path) {
        var name = document.getElementById(path.getAttribute('data-autopath'));
        var edited = path.value.length > 0;
        path.addEventListener('input', function () { edited = path.value.length > 0; });
        if (name) {
            name.addEventListener('input', function () {
                if (!edited) {
                    path.value = name.value.trim()
                        .replace(/[^A-Za-z0-9_.\-]+/g, '-')
                        .replace(/^[.\-]+/, '')
                        .replace(/[.\-]+$/, '')
                        .toLowerCase();
                }
            });
        }
    }
})();
